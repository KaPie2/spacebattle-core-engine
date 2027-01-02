using System.Collections.Concurrent;
using System.Text.Json;
using SpaceBattle.Lib;
using SpaceBattle.Lib.Server;

namespace SpaceBattle.Server;

public sealed record GameModeViewDto(string Name, string Opponent, bool ProgramRunning);

public sealed record SetGameModeRequestDto(string Mode, string Opponent = "manual");

public sealed record StartGameRequestDto(
    string Mode = "realtime",
    string Opponent = "bot",
    GameRulesSnapshotDto? Rules = null,
    string? RulesDsl = null);

public sealed record ValidateRulesDslRequestDto(string? Dsl);

public sealed record ProgramStepRequestDto(string Command, JsonElement Arguments);

public sealed record GameProgramRequestDto(
    long Generation,
    IReadOnlyList<ProgramStepRequestDto> Steps,
    string? ResultChannelId = null);

public sealed record GameProgramResponseDto(
    bool Accepted,
    string? Reason = null,
    IReadOnlyList<string>? CommandIds = null);

public interface IGameModeState
{
    string Name { get; }
    string Opponent { get; }
    bool ProgramRunning { get; }
    void Enter(GameModeContext context);
    void Exit(GameModeContext context);
    CommandAcceptedResponseDto SubmitCommand(CommandRequestDto request, CommandSubmissionService submissions);
    GameProgramResponseDto StartProgram(GameModeContext context, GameProgramRequestDto request);
}

public sealed class GameModeContext(
    string gameId,
    GameServerOptions options,
    ConfiguredGameFactory factory,
    CommandSubmissionService submissions)
{
    private CancellationTokenSource? _cts;

    internal Func<CancellationToken, Task> DelayStep { get; init; } = DefaultDelay;
    internal static Task DefaultDelay(CancellationToken token) => Task.Delay(TimeSpan.FromMilliseconds(450), token);

    public string GameId { get; } = gameId;
    public GameServerOptions Options { get; } = options;
    public ConfiguredGameFactory Factory { get; } = factory;
    public CommandSubmissionService Submissions { get; } = submissions;

    public CancellationToken ResetToken()
    {
        Cancel();
        _cts = new CancellationTokenSource();
        return _cts.Token;
    }

    public void Cancel()
    {
        if (_cts is null) return;
        _cts.Cancel();
        _cts.Dispose();
        _cts = null;
    }

    public long CurrentGeneration()
    {
        lock (Options.GameGate)
        {
            var game = Options.Games.SingleOrDefault(g => g.Id == GameId)
                ?? throw new InvalidOperationException(SubmissionReasons.UnknownGame);
            return game.Generation;
        }
    }
}

public sealed class RealtimeGameModeState : IGameModeState
{
    private static readonly IReadOnlyDictionary<string, Action<GameModeContext>> OpponentStarters =
        new Dictionary<string, Action<GameModeContext>>(StringComparer.OrdinalIgnoreCase)
        {
            ["manual"] = _ => { },
            ["bot"] = context =>
            {
                var token = context.ResetToken();
                _ = Task.Run(() => BotOpponentDriver.RunLoopAsync(context, token), CancellationToken.None);
            }
        };

    public RealtimeGameModeState(string opponent)
    {
        if (!OpponentStarters.ContainsKey(opponent))
            throw new ArgumentException($"Unknown opponent '{opponent}'. Expected 'bot' or 'manual'.");
        Opponent = opponent.ToLowerInvariant();
    }

    public string Name => "realtime";
    public string Opponent { get; }
    public bool ProgramRunning => false;

    public void Enter(GameModeContext context) => OpponentStarters[Opponent](context);

    public void Exit(GameModeContext context) => context.Cancel();

    public CommandAcceptedResponseDto SubmitCommand(CommandRequestDto request, CommandSubmissionService submissions) =>
        submissions.Submit(request);

    public GameProgramResponseDto StartProgram(GameModeContext context, GameProgramRequestDto request) =>
        new(false, "Переключитесь на режим запланированных ходов, чтобы запустить программу.", Array.Empty<string>());
}

public sealed class ProgrammedGameModeState : IGameModeState
{
    private AdmittedProgram? _active;

    public ProgrammedGameModeState(string opponent)
    {
        var normalized = opponent.ToLowerInvariant();
        if (normalized is not ("bot" or "manual"))
            throw new ArgumentException($"Unknown opponent '{opponent}'. Expected 'bot' or 'manual'.");
        Opponent = normalized;
    }

    public string Name => "programmed";
    public string Opponent { get; }
    public bool ProgramRunning => Volatile.Read(ref _active) is not null;

    public void Enter(GameModeContext context) => context.Cancel();

    public void Exit(GameModeContext context)
    {
        context.Cancel();
        Interlocked.Exchange(ref _active, null)?.Dispose();
    }

    public CommandAcceptedResponseDto SubmitCommand(CommandRequestDto request, CommandSubmissionService submissions) =>
        submissions.Submit(request);

    public GameProgramResponseDto StartProgram(GameModeContext context, GameProgramRequestDto request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var preconditionError = new (Func<bool> Failed, string Message)[]
        {
            (() => context.Factory.ReadOutcome(context.GameId) is not null, "Игра завершена. Начните новую игру."),
            (() => request.Steps is null || request.Steps.Count == 0, "Добавьте хотя бы одну команду в программу ходов."),
            (() => request.Steps!.Count > 50, "Программа не может содержать больше 50 шагов."),
            (() => request.Generation != context.CurrentGeneration(), SubmissionReasons.StaleGeneration),
            (() => ProgramRunning, "Программа ходов уже выполняется.")
        }.Where(rule => rule.Failed()).Select(rule => rule.Message).FirstOrDefault();

        if (preconditionError is not null)
            return new(false, preconditionError, Array.Empty<string>());

        var steps = new List<CommandRequestDto>(request.Steps!.Count);
        AdmittedProgram program;
        try
        {
            foreach (var step in request.Steps)
            {
                if (step is null || string.IsNullOrWhiteSpace(step.Command))
                    throw new InvalidOperationException(SubmissionReasons.UnknownCommand);
                context.Factory.ValidateCommandArguments(context.GameId, step.Command, step.Arguments);
                steps.Add(new(context.GameId, step.Command, step.Arguments, request.Generation,
                    Guid.NewGuid().ToString("N"), request.ResultChannelId));
            }
            program = context.Submissions.SubmitProgram(steps);
        }
        catch (InvalidOperationException error)
        {
            return new(false, error.Message, Array.Empty<string>());
        }

        // The registry holds the mode lock until the entire admission is published.
        var token = context.ResetToken();
        Volatile.Write(ref _active, program);
        _ = ContinueAsync(context, program, steps.Count, token);
        return new(true, null, steps.Select(step => step.CommandId!).ToArray());
    }

    private async Task ContinueAsync(GameModeContext context, AdmittedProgram program, int count, CancellationToken token)
    {
        try
        {
            for (var index = 0; index < count; index++)
            {
                if (index > 0)
                {
                    await context.DelayStep(token).ConfigureAwait(false);
                    if (context.Factory.ReadOutcome(context.GameId) is not null || !program.SubmitNext()) break;
                }
                if (Opponent == "bot") BotOpponentDriver.TryExecuteBotTurn(context, token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            program.Dispose();
            Interlocked.CompareExchange(ref _active, null, program);
        }
    }
}

public sealed class FinishedGameModeState : IGameModeState
{
    public string Name => "finished";
    public string Opponent => "manual";
    public bool ProgramRunning => false;

    public void Enter(GameModeContext context) => context.Cancel();

    public void Exit(GameModeContext context) => context.Cancel();

    public CommandAcceptedResponseDto SubmitCommand(CommandRequestDto request, CommandSubmissionService submissions) =>
        new(false, "Игра завершена. Начните новую игру.", request.CommandId);

    public GameProgramResponseDto StartProgram(GameModeContext context, GameProgramRequestDto request) =>
        new(false, "Игра завершена. Начните новую игру.", Array.Empty<string>());
}

public static class BotOpponentDriver
{
    private sealed record BotDecisionContext(
        GameObjectSnapshotDto Bot,
        GameObjectSnapshotDto Player,
        GameRulesSnapshotDto Rules,
        IReadOnlyDictionary<string, CommandDefinitionDto> Allowed,
        JsonElement BotArgs,
        double Distance,
        double Diff,
        bool OutOfBounds);

    private static readonly IReadOnlyList<Func<BotDecisionContext, (string Command, JsonElement Arguments)?>> DecisionChain =
    [
        ctx => ctx.Rules.BurnFuel && ctx.Bot.FuelLevel < ctx.Bot.FuelConsumption && ctx.Allowed.ContainsKey("Refuel")
            ? ("Refuel", JsonSerializer.SerializeToElement(new { objectId = ctx.Bot.Id, amount = 10 }))
            : null,
        ctx => (ctx.Bot.Position.Length < 2 || ctx.Bot.Velocity.Length < 2 || ctx.Player.Position.Length < 2)
            ? (ctx.Allowed.ContainsKey("Move") ? ("Move", ctx.BotArgs) : null)
            : null,
        ctx => ctx.Allowed.ContainsKey("Fire") && ctx.Distance <= 18.0 && Math.Abs(ctx.Diff) <= 22.0
            ? ("Fire", JsonSerializer.SerializeToElement(new { objectId = ctx.Bot.Id, damage = 25, range = 18 }))
            : null,
        ctx => (ctx.OutOfBounds || Math.Abs(ctx.Diff) > 45.0) && ctx.Allowed.ContainsKey("TurnLeft") && ctx.Allowed.ContainsKey("TurnRight")
            ? (ctx.Diff >= 0 ? "TurnLeft" : "TurnRight", JsonSerializer.SerializeToElement(new { objectId = ctx.Bot.Id, degrees = 45 }))
            : null,
        ctx => (ctx.OutOfBounds || Math.Abs(ctx.Diff) > 45.0) && ctx.Allowed.ContainsKey("Rotate")
            ? ("Rotate", ctx.BotArgs)
            : null,
        ctx => ctx.Allowed.ContainsKey("Move") ? ("Move", ctx.BotArgs) : null,
        ctx => ctx.Allowed.ContainsKey("Rotate") ? ("Rotate", ctx.BotArgs) : null
    ];

    public static async Task RunLoopAsync(GameModeContext context, CancellationToken token)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(1800));
        try
        {
            while (await timer.WaitForNextTickAsync(token) && context.Factory.ReadOutcome(context.GameId) is null)
            {
                TryExecuteBotTurn(context, token);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    public static void TryExecuteBotTurn(GameModeContext context, CancellationToken token = default)
    {
        try
        {
            if (context.Factory.ReadOutcome(context.GameId) is not null)
                return;

            var shipsJson = context.Factory.ReadShips(context.GameId);
            var ships = shipsJson.Deserialize<GameObjectSnapshotDto[]>(new JsonSerializerOptions(JsonSerializerDefaults.Web));
            if (ships is null || ships.Length < 2) return;

            var bot = ships.FirstOrDefault(s => !string.Equals(s.Id, "ship-1", StringComparison.Ordinal)) ?? ships[1];
            var player = ships.FirstOrDefault(s => string.Equals(s.Id, "ship-1", StringComparison.Ordinal)) ?? ships[0];
            if ((bot.Health ?? Ship.DefaultHealth) <= 0 || (player.Health ?? Ship.DefaultHealth) <= 0)
                return;

            var rules = context.Factory.ReadRules(context.GameId);
            var allowed = context.Factory.ReadAllowedCommands(context.GameId);
            var chosen = ChooseCommand(bot, player, rules, allowed);
            if (chosen is null) return;

            lock (context.Options.GameGate)
            {
                var generation = context.CurrentGeneration();
                if (token.IsCancellationRequested) return;
                context.Submissions.Submit(new CommandRequestDto(
                    context.GameId,
                    chosen.Value.Command,
                    chosen.Value.Arguments,
                    generation,
                    "bot-" + Guid.NewGuid().ToString("N")[..8]));
            }
        }
        catch
        {
            // Ignore transient shutdown/migration state errors in bot tick.
        }
    }

    private static (string Command, JsonElement Arguments)? ChooseCommand(
        GameObjectSnapshotDto bot,
        GameObjectSnapshotDto player,
        GameRulesSnapshotDto rules,
        IReadOnlyDictionary<string, CommandDefinitionDto> allowed)
    {
        var botArgs = JsonSerializer.SerializeToElement(new { objectId = bot.Id });
        var has2D = bot.Position.Length >= 2 && bot.Velocity.Length >= 2 && player.Position.Length >= 2;
        var dx = has2D ? player.Position[0] - bot.Position[0] : 0;
        var dy = has2D ? player.Position[1] - bot.Position[1] : 0;
        var distance = Math.Sqrt((double)dx * dx + (double)dy * dy);
        var headingDeg = 360.0 * bot.Direction / Math.Max(bot.AngleDenominator, 1);
        var targetDeg = Math.Atan2(dy, dx) * 180.0 / Math.PI;
        var diff = NormalizeAngleDiff(targetDeg - headingDeg);
        var nextX = has2D ? bot.Position[0] + bot.Velocity[0] : 0;
        var nextY = has2D ? bot.Position[1] + bot.Velocity[1] : 0;
        var outOfBounds = has2D && rules.FieldBounds is { } bounds &&
            (nextX < bounds.MinX || nextX > bounds.MaxX || nextY < bounds.MinY || nextY > bounds.MaxY);

        var decisionContext = new BotDecisionContext(bot, player, rules, allowed, botArgs, distance, diff, outOfBounds);
        return DecisionChain.Select(step => step(decisionContext)).FirstOrDefault(choice => choice is not null);
    }

    private static double NormalizeAngleDiff(double angle) =>
        ((angle + 180.0) % 360.0 + 360.0) % 360.0 - 180.0;
}

public sealed class GameModeRegistry
{
    private static readonly IReadOnlyDictionary<string, Func<string, IGameModeState>> ModeFactories =
        new Dictionary<string, Func<string, IGameModeState>>(StringComparer.OrdinalIgnoreCase)
        {
            ["realtime"] = opponent => new RealtimeGameModeState(opponent),
            ["programmed"] = opponent => new ProgrammedGameModeState(opponent)
        };

    private sealed class GameSlotState(GameModeContext context, IGameModeState initial)
    {
        public object Gate { get; } = new();
        public GameModeContext Context { get; } = context;
        public IGameModeState State { get; set; } = initial;
    }

    private readonly ConcurrentDictionary<string, GameSlotState> _slots = new(StringComparer.Ordinal);
    private readonly GameServerOptions _options;
    internal Func<CancellationToken, Task> DelayStep { get; set; } = GameModeContext.DefaultDelay;
    internal object GameGate => _options.GameGate;
    private readonly ConfiguredGameFactory _factory;
    private readonly CommandSubmissionService _submissions;

    public GameModeRegistry(GameServerOptions options, ConfiguredGameFactory factory, CommandSubmissionService submissions)
    {
        _options = options;
        _factory = factory;
        _submissions = submissions;
        _factory.OnGameFinished = (gameId, _) => FinishGame(gameId);
    }

    private GameSlotState GetOrCreateSlot(string gameId) =>
        _slots.GetOrAdd(gameId, id => new GameSlotState(
            new GameModeContext(id, _options, _factory, _submissions) { DelayStep = DelayStep },
            new RealtimeGameModeState("manual")));

    public GameModeViewDto ReadMode(string gameId)
    {
        var slot = GetOrCreateSlot(gameId);
        lock (slot.Gate)
        {
            return new GameModeViewDto(slot.State.Name, slot.State.Opponent, slot.State.ProgramRunning);
        }
    }

    public GameModeViewDto SetMode(string gameId, SetGameModeRequestDto request) =>
        PrepareMode(gameId, request)();

    internal Func<GameModeViewDto> PrepareMode(string gameId, SetGameModeRequestDto request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var nextState = CreateMode(new(request.Mode, request.Opponent));
        return () => SetMode(gameId, nextState);
    }

    private GameModeViewDto SetMode(string gameId, IGameModeState nextState)
    {
        var slot = GetOrCreateSlot(gameId);
        lock (slot.Gate)
        {
            if (_factory.ReadOutcome(gameId) is not null)
                throw new InvalidOperationException("Игра завершена. Начните новую игру.");
            slot.State.Exit(slot.Context);
            _factory.ClearCollision(gameId);
            slot.State = nextState;
            slot.State.Enter(slot.Context);
            return new GameModeViewDto(slot.State.Name, slot.State.Opponent, slot.State.ProgramRunning);
        }
    }

    public DslValidationResultDto ValidateRulesDsl(string gameId, string? dsl) =>
        _factory.ValidateRulesDsl(gameId, dsl);

    public GameModeViewDto StartGame(string gameId, StartGameRequestDto request) =>
        PrepareStart(gameId, request)();

    internal Func<GameModeViewDto> PrepareStart(string gameId, StartGameRequestDto request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!ModeFactories.TryGetValue(request.Mode ?? string.Empty, out var createState))
            throw new ArgumentException("Unknown mode. Expected 'realtime' or 'programmed'.");

        var effectiveRules = request.Rules;
        if (request.RulesDsl is not null)
        {
            var dslResult = _factory.ValidateRulesDsl(gameId, request.RulesDsl);
            if (!dslResult.Valid || dslResult.Rules is null)
                throw new ArgumentException(string.Join(" ", dslResult.Errors.Select(e => $"Строка {e.Line}: {e.Message}")));
            effectiveRules = dslResult.Rules;
        }

        var nextState = createState(string.IsNullOrWhiteSpace(request.Opponent) ? "manual" : request.Opponent);
        effectiveRules ??= _factory.ReadDefaultRules();
        _factory.ValidateStartRules(gameId, effectiveRules);
        return () =>
        {
            var slot = GetOrCreateSlot(gameId);
            lock (slot.Gate)
            {
                _factory.ConfigureAndResetBeforeStart(gameId, effectiveRules);
                slot.State.Exit(slot.Context);
                slot.State = nextState;
                slot.State.Enter(slot.Context);
                return new GameModeViewDto(slot.State.Name, slot.State.Opponent, slot.State.ProgramRunning);
            }
        };
    }

    public GameOutcomeDto ExitGame(string gameId)
    {
        var slot = GetOrCreateSlot(gameId);
        lock (slot.Gate)
        {
            return _factory.ReadOutcome(gameId) ?? CompleteExit(gameId, slot);
        }
    }

    private GameOutcomeDto CompleteExit(string gameId, GameSlotState slot)
    {
        slot.State.Exit(slot.Context);
        slot.State = new FinishedGameModeState();
        slot.State.Enter(slot.Context);
        _factory.SetExitedOutcome(gameId);
        return _factory.ReadOutcome(gameId)!;
    }

    public void FinishGame(string gameId)
    {
        var slot = GetOrCreateSlot(gameId);
        lock (slot.Gate)
        {
            slot.State.Exit(slot.Context);
            slot.State = new FinishedGameModeState();
            slot.State.Enter(slot.Context);
        }
    }

    public GameProgramResponseDto StartProgram(string gameId, GameProgramRequestDto request)
    {
        var slot = GetOrCreateSlot(gameId);
        lock (_options.GameGate)
        {
            lock (slot.Gate) return slot.State.StartProgram(slot.Context, request);
        }
    }

    internal static IGameModeState CreateMode(GameModeSnapshotDto mode)
    {
        if (!ModeFactories.TryGetValue(mode.Name ?? string.Empty, out var createState))
            throw new ArgumentException("Unknown mode. Expected 'realtime' or 'programmed'.");
        return createState(string.IsNullOrWhiteSpace(mode.Opponent) ? "manual" : mode.Opponent);
    }

    internal void Restore(string gameId, GameModeSnapshotDto mode, IHostApplicationLifetime lifetime)
    {
        var slot = GetOrCreateSlot(gameId);
        IGameModeState restored = mode.Name == "finished" ? new FinishedGameModeState() : CreateMode(mode);
        slot.State = restored;
        // A restored bot must not submit moves before the runtime starts.
        lifetime.ApplicationStarted.Register(() =>
        {
            lock (slot.Gate)
            {
                if (ReferenceEquals(slot.State, restored) && !lifetime.ApplicationStopping.IsCancellationRequested)
                    restored.Enter(slot.Context);
            }
        });
    }

    internal GameModeSnapshotDto PauseForExport(string gameId)
    {
        var slot = GetOrCreateSlot(gameId);
        lock (slot.Gate)
        {
            if (slot.State.ProgramRunning)
                throw new InvalidOperationException("Wait for the current program to finish.");
            slot.State.Exit(slot.Context);
            return new(slot.State.Name, slot.State.Opponent);
        }
    }

    internal void Resume(string gameId, IGameModeState? imported = null)
    {
        var slot = GetOrCreateSlot(gameId);
        lock (slot.Gate)
        {
            slot.State = imported ?? slot.State;
            slot.State.Enter(slot.Context);
        }
    }

    internal void Detach(string gameId) => _slots.TryRemove(gameId, out _);

    public void StopAll()
    {
        foreach (var slot in _slots.Values)
        {
            lock (slot.Gate)
            {
                slot.State.Exit(slot.Context);
            }
        }
    }
}
