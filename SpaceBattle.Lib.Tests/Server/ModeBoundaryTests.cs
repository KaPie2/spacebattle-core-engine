using System.Text.Json;
using Moq;
using SpaceBattle.Lib.Server;
using SpaceBattle.Server;

namespace SpaceBattle.Lib.Tests.Server;

[Collection(IoCTestCollection.Name)]
public class ModeBoundaryTests : IDisposable
{
    public void Dispose() => App.Ioc.Resolve<App.ICommand>("IoC.Scope.Current.Clear").Execute();

    private const string Id = "game";
    private static readonly ProgramStepRequestDto Move = new("Move", JsonSerializer.SerializeToElement(new { objectId = "ship-1" }));

    private static GameModeContext Create(Action<CommandRequestDto> observe, GameOptions game,
        GameRulesSnapshotDto? rules = null, string[]? commands = null)
    {
        var factory = new ConfiguredGameFactory(new GameScopeFactory(() => { }), _ => { });
        factory.Create(game, rules, commands?.ToDictionary(name => name, name => new CommandDefinitionDto(["Ship." + name])));
        var validator = new Mock<ICommandRequestValidator>();
        validator.Setup(v => v.Validate(It.IsAny<CommandRequestDto>())).Callback(observe).Returns(SubmissionReasons.QueueFull);
        var submissions = new CommandSubmissionService(validator.Object, factory.CreateCommandFactory(), Mock.Of<IGameReceiverRegistry>());
        return new(Id, new() { Games = [game] }, factory, submissions);
    }

    private static GameOptions Game() => new()
    {
        Id = Id,
        Objects = [new() { Id = "ship-1", Position = [0, 0], Velocity = [1, 0] }]
    };

    [Theory]
    [InlineData(18, 0, "Move Fire", "Fire")]
    [InlineData(19, 0, "Move Fire", "Move")]
    [InlineData(5, 5, "Move Fire", "Move")]
    [InlineData(0, 10, "TurnLeft TurnRight", "TurnLeft")]
    [InlineData(0, -10, "TurnLeft TurnRight", "TurnRight")]
    [InlineData(0, -10, "TurnLeft Rotate", "Rotate")]
    [InlineData(0, -10, "TurnRight Move", "Move")]
    [InlineData(1, 0, "Rotate", "Rotate")]
    [InlineData(20, 0, "Fire", null)]
    [InlineData(1, 0, "Refuel Fire", "Refuel", 0, 0, 0)]
    [InlineData(1, 0, "Refuel Fire", "Fire", 0, 0, 1)]
    [InlineData(1, 0, "Move", "Move", 0, 0, 0)]
    [InlineData(1, 0, "Move Rotate", "Rotate", -11)]
    [InlineData(1, 0, "Move Rotate", "Rotate", 11)]
    [InlineData(1, 0, "Move Rotate", "Rotate", 0, -11)]
    [InlineData(1, 0, "Move Rotate", "Rotate", 0, 11)]
    [InlineData(1, 0, "Move Rotate", "Move", 10, -10)]
    public void BotRespectsRangeHeadingFuelAndNextPosition(int x, int y, string available, string? expected,
        int vx = 0, int vy = 0, int fuel = 2)
    {
        var game = Game();
        game.Objects[0].Position = [x, y];
        game.Objects.Add(new() { Id = "ship-2", Position = [0, 0], Velocity = [vx, vy], FuelLevel = fuel, FuelConsumption = 1 });
        var requests = new List<CommandRequestDto>();
        var context = Create(requests.Add, game, new(FieldBounds: new(-10, 10, -10, 10)), available.Split(' '));
        BotOpponentDriver.TryExecuteBotTurn(context);
        if (expected is null) Assert.Empty(requests);
        else
        {
            var command = Assert.Single(requests);
            Assert.Equal(expected, command.Command);
            Assert.Equal("ship-2", command.Arguments.GetProperty("objectId").GetString());
        }
    }

    [Theory]
    [InlineData(0, 100, false)]
    [InlineData(100, 0, false)]
    [InlineData(100, 100, true)]
    public void OneDimensionalBotOnlyMovesWhileBothShipsAreAlive(int health, int opponentHealth, bool moves)
    {
        var game = Game();
        game.Objects[0].Health = health;
        game.Objects.Add(new() { Id = "bot", Position = [1], Velocity = [1], Health = opponentHealth });
        var requests = new List<CommandRequestDto>();
        var context = Create(requests.Add, game);
        BotOpponentDriver.TryExecuteBotTurn(context);
        if (moves) Assert.Equal("Move", Assert.Single(requests).Command);
        else Assert.Empty(requests);
        requests.Clear();
        context.Factory.SetExitedOutcome(Id);
        BotOpponentDriver.TryExecuteBotTurn(context);
        Assert.Empty(requests);
    }

    [Fact]
    public void InvalidModeAndOpponentLeaveCurrentModeIntact()
    {
        var context = Create(_ => { }, Game());
        var modes = new GameModeRegistry(context.Options, context.Factory, context.Submissions);
        var initial = modes.SetMode(Id, new("programmed", " "));
        Assert.Equal("manual", initial.Opponent);
        foreach (var (name, opponent) in new[] { ("realtime", "bad"), ("programmed", "bad"), ("unknown", "manual"), (null!, "manual") })
        {
            Assert.Throws<ArgumentException>(() => modes.SetMode(Id, new(name, opponent)));
            Assert.Throws<ArgumentException>(() => modes.StartGame(Id, new(name, opponent)));
            Assert.Equal(initial, modes.ReadMode(Id));
        }
        modes.ExitGame(Id);
        Assert.False(modes.StartProgram(Id, new(0, [Move])).Accepted);
        Assert.False(new ProgrammedGameModeState("bot").StartProgram(context, new(0, [Move])).Accepted);
        Assert.Equal(initial, modes.StartGame(Id, new("programmed", "")));
        Assert.Null(context.Factory.ReadOutcome(Id));
        context.Options.Games.Clear();
        Assert.Equal(SubmissionReasons.UnknownGame, Assert.Throws<InvalidOperationException>(() => context.CurrentGeneration()).Message);
    }

    [Fact]
    public void InvalidProgramsDoNotSubmitPrefixesOrLeaveRunningFlagSet()
    {
        var sent = new List<CommandRequestDto>();
        var context = Create(sent.Add, Game());
        var state = new ProgrammedGameModeState("manual");
        foreach (var request in new GameProgramRequestDto[]
        {
            new(0, null!), new(0, []), new(0, Enumerable.Repeat(Move, 51).ToArray()),
            new(1, [Move]), new(0, [Move, null!]), new(0, [Move, Move with { Command = " " }]),
            new(0, [Move, Move with { Command = "Missing" }]), new(0, [Move, Move with { Arguments = default }])
        })
        {
            var response = state.StartProgram(context, request);
            Assert.False(response.Accepted);
            Assert.Empty(response.CommandIds!);
            Assert.False(state.ProgramRunning);
        }
        Assert.Empty(sent);
    }

    [Fact]
    public void ActiveProgramBlocksSecondProgramAndExportUntilDeliveryRefused()
    {
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var timeout = TimeSpan.FromSeconds(10);
        var sent = new List<string>();
        var context = Create(request =>
        {
            sent.Add(request.CommandId!);
            entered.Set();
            release.Wait(timeout);
        }, Game());
        var modes = new GameModeRegistry(context.Options, context.Factory, context.Submissions);
        modes.SetMode(Id, new("programmed"));
        var program = new GameProgramRequestDto(0, Enumerable.Repeat(Move, 50).ToArray());
        var accepted = modes.StartProgram(Id, program);
        try
        {
            Assert.True(entered.Wait(timeout));
            Assert.True(accepted.Accepted);
            Assert.Equal(50, accepted.CommandIds!.Distinct().Count());
            Assert.False(modes.StartProgram(Id, program).Accepted);
            Assert.Throws<InvalidOperationException>(() => modes.PauseForExport(Id));
            Assert.True(modes.ReadMode(Id).ProgramRunning);
        }
        finally
        {
            release.Set();
            Assert.True(SpinWait.SpinUntil(() => !modes.ReadMode(Id).ProgramRunning, timeout));
        }
        Assert.Equal(accepted.CommandIds![0], Assert.Single(sent));
        var snapshot = modes.PauseForExport(Id);
        modes.Resume(Id);
        Assert.Equal("programmed", snapshot.Name);
        modes.Resume(Id, new RealtimeGameModeState("manual"));
        Assert.Equal("realtime", modes.ReadMode(Id).Name);
        modes.StopAll();
    }
}
