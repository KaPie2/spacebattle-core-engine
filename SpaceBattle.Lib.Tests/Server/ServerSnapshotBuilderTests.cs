using System.Text.Json;
using App;
using Moq;
using SpaceBattle.Lib.Server;

namespace SpaceBattle.Lib.Tests;

public class ServerSnapshotBuilderTests : IDisposable
{
    public ServerSnapshotBuilderTests()
    {
        new App.Scopes.InitCommand().Execute();
        Ioc.Resolve<App.ICommand>("IoC.Scope.Current.Clear").Execute();
    }

    public void Dispose()
    {
        Ioc.Resolve<App.ICommand>("IoC.Scope.Current.Clear").Execute();
    }

    [Fact]
    public void LegacyAngleDefaultsTo360_RejectsInvalidOrMixedUnits()
    {
        var item = JsonSerializer.Deserialize<GameObjectSnapshotDto>(
            """{"id":"ship","position":[1],"velocity":[2],"direction":90,"angularVelocity":-1}""",
            new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        var values = item.ToProperties();
        Assert.Equal(360, Assert.IsType<Angle>(values["Angle"]).Denominator);
        Assert.Equal(360, Assert.IsType<Angle>(values["AngleVelocity"]).Denominator);
        values["AngleVelocity"] = new Angle([1, 8]);
        Assert.Throws<InvalidOperationException>(() => GameObjectSnapshotDto.Capture("ship", values));
        var validator = new ServerSnapshotValidatorBuilder();
        validator.BeginServer(1, 0);
        validator.BeginGame("game", 0, "worker-1");
        validator.AddObject(item with { AngleDenominator = 0 });
        validator.EndGame();
        validator.EndServer();
        Assert.False(validator.IsValid);
        Assert.Contains(validator.Errors, error => error.Contains("denominator"));
    }

    [Fact]
    public void SaveValidateRestoreAndContinueExecution_RoundTripsCleanly()
    {
        // 1. Поэтапно формируем JSON-снимок двух игр через DocumentBuilder
        var docBuilder = new ServerSnapshotDocumentBuilder();
        docBuilder.BeginServer(ServerSnapshotReader.SupportedFormatVersion, generation: 5);

        docBuilder.BeginGame("game-1", generation: 3, workerId: "worker-1");
        docBuilder.AddObject(new("ship-1", [10, 20], [1, 2]));
        docBuilder.AddPendingCommand(new CommandRequestDto(
            "game-1",
            "Move",
            JsonSerializer.SerializeToElement(new { objectId = "ship-1" }),
            Generation: 3,
            CommandId: "pending-1"));
        docBuilder.EndGame();

        docBuilder.BeginGame("game-2", generation: 1, workerId: "worker-2");
        docBuilder.AddObject(new("ship-1", [100, 200], [5, -5]));
        docBuilder.EndGame();

        docBuilder.EndServer();

        var json = docBuilder.ToJson();
        Assert.Contains("game-1", json);
        Assert.Contains("pending-1", json);

        // 2. Однопроходное чтение в MacroSnapshotBuilder (валидация + восстановление)
        var scopeFactory = new GameScopeFactory(() =>
        {
            new RegisterAdapterCommand<IMovingObject>().Execute();
            new RegisterIoCDependencyMoveCommand().Execute();
            Ioc.Resolve<App.ICommand>("IoC.Register", "IMovingObject.Position.Get",
                (Func<object[], object>)(args => ((IDictionary<string, object>)args[0])["Position"])).Execute();
            Ioc.Resolve<App.ICommand>("IoC.Register", "IMovingObject.Velocity.Get",
                (Func<object[], object>)(args => ((IDictionary<string, object>)args[0])["Velocity"])).Execute();
            Ioc.Resolve<App.ICommand>("IoC.Register", "IMovingObject.Position.Set",
                (Func<object[], object>)(args => new ActionCommand(() =>
                    ((IDictionary<string, object>)args[0])["Position"] = (NVector)args[1]))).Execute();
        });

        var commandFactory = new Mock<IGameCommandFactory>();
        commandFactory.Setup(f => f.Create(It.Is<CommandRequestDto>(r => r.Command == "Move")))
            .Returns((CommandRequestDto req) => new ActionCommand(() =>
            {
                var objectId = req.Arguments.GetProperty("objectId").GetString()!;
                var obj = Ioc.Resolve<IDictionary<string, object>>("Game.Object", objectId);
                Ioc.Resolve<ICommand>("Commands.MoveCommand", obj).Execute();
            }));

        var validator = new ServerSnapshotValidatorBuilder();
        var restoreBuilder = new RestoredServerBuilder(
            scopeFactory,
            commandFactory.Object,
            TimeSpan.FromSeconds(1),
            (_, _) => new EmptyCommand());

        ServerSnapshotReader.Read(json, new MacroSnapshotBuilder(validator, restoreBuilder));

        Assert.True(validator.IsValid);
        Assert.Empty(validator.Errors);

        var restored = restoreBuilder.Build();
        Assert.Equal(1, restored.FormatVersion);
        Assert.Equal(5, restored.Generation);
        Assert.Equal("worker-1", restored.Routes["game-1"]);
        Assert.Equal("worker-2", restored.Routes["game-2"]);
        Assert.NotSame(restored.Games["game-1"].Scope, restored.Games["game-2"].Scope);

        // 3. Выполняем восстановленную отложенную команду
        var game1 = restored.Games["game-1"];
        Assert.Equal("game-1", game1.GameId);
        Assert.Equal(3, game1.Generation);
        Assert.Equal("worker-1", game1.WorkerId);
        Assert.True(game1.ScheduledGame.HasWork);
        game1.ScheduledGame.Execute();
        Assert.Equal(new NVector(11, 22), game1.Objects["ship-1"]["Position"]);

        // 4. Следующая команда продолжает восстановленное состояние
        game1.ScheduledGame.Receive(commandFactory.Object.Create(new CommandRequestDto(
            "game-1",
            "Move",
            JsonSerializer.SerializeToElement(new { objectId = "ship-1" }),
            Generation: 3,
            CommandId: "next-2")));
        game1.ScheduledGame.Execute();
        Assert.Equal(new NVector(12, 24), game1.Objects["ship-1"]["Position"]);

        // Изоляция второй игры не нарушена
        Assert.Equal(new NVector(100, 200), restored.Games["game-2"].Objects["ship-1"]["Position"]);
    }

    [Fact]
    public void ValidatorAndRestore_RejectInvalidSnapshots_WithoutCreatingScopes()
    {
        var scopeFactory = new Mock<IGameScopeFactory>(MockBehavior.Strict);
        var commandFactory = new Mock<IGameCommandFactory>();

        var invalidState = JsonSerializer.SerializeToElement(new GameStateSnapshotDto(
            [
                new GameObjectSnapshotDto("", [1], [1, 2]),
                new GameObjectSnapshotDto("ship-1", [1, 2], [3, 4]),
                new GameObjectSnapshotDto("ship-1", [1, 2], [3, 4])
            ],
            [
                new CommandRequestDto("other-game", "Move", JsonSerializer.SerializeToElement(new { }), 99),
                new CommandRequestDto("", "", JsonSerializer.SerializeToElement<object?>(null), -1)
            ]));

        var badSnapshot = new ServerSnapshotDto(
            FormatVersion: 99,
            Generation: -1,
            Games:
            [
                new GameSnapshotDto("game-1", -2, invalidState),
                new GameSnapshotDto("game-1", 0, invalidState),
                new GameSnapshotDto("", 0, invalidState)
            ],
            Routes: new Dictionary<string, string>());

        var validator = new ServerSnapshotValidatorBuilder();
        var restore = new RestoredServerBuilder(
            scopeFactory.Object,
            commandFactory.Object,
            TimeSpan.FromMilliseconds(10),
            (_, _) => new EmptyCommand());

        ServerSnapshotReader.Read(badSnapshot, new MacroSnapshotBuilder(validator, restore));

        Assert.False(validator.IsValid);
        Assert.Contains(validator.Errors, e => e.Contains("FormatVersion"));
        Assert.Contains(validator.Errors, e => e.Contains("Duplicate GameId"));
        Assert.Contains(validator.Errors, e => e.Contains("workerId"));
        Assert.Contains(validator.Errors, e => e.Contains("Position/Velocity"));
        Assert.Contains(validator.Errors, e => e.Contains("exceeds game generation"));

        Assert.Throws<InvalidOperationException>(() => restore.Build());
        scopeFactory.Verify(s => s.Create(), Times.Never);
    }

    [Fact]
    public void Reader_RejectsMissingShipFieldsBeforeCreatingScopes()
    {
        var state = JsonSerializer.SerializeToElement(new { objects = new[] { new { fuelLevel = 5 } } });
        var snapshot = new ServerSnapshotDto(1, 0, [new GameSnapshotDto("g", 0, state)],
            new Dictionary<string, string> { ["g"] = "worker-1" });
        var validator = new ServerSnapshotValidatorBuilder();
        ServerSnapshotReader.Read(snapshot, validator);
        Assert.False(validator.IsValid);
        Assert.Contains(validator.Errors, error => error.Contains("Object Id"));
        Assert.Contains(validator.Errors, error => error.Contains("Position/Velocity"));
    }

    [Fact]
    public void ValidatorAndReader_ValidateEdgeCasesAndBuilderLifecycle()
    {
        var validator = new ServerSnapshotValidatorBuilder();
        Assert.False(validator.IsValid);

        // Ошибки порядка вызовов и пустого снимка
        validator.AddObject(new("ship", [1], [1]));
        validator.BeginServer(1, 0);
        validator.BeginGame("g1", 0, "w1");
        validator.BeginGame("g2", 0, "w2");
        validator.AddPendingCommand(null!);
        validator.EndServer();
        Assert.False(validator.IsValid);

        // Пустой список игр и null-коллекции в DTO
        var emptyValidator = new ServerSnapshotValidatorBuilder();
        ServerSnapshotReader.Read(
            new ServerSnapshotDto(1, 0, Array.Empty<GameSnapshotDto>(), new Dictionary<string, string>()),
            emptyValidator);
        Assert.False(emptyValidator.IsValid);
        Assert.Contains(emptyValidator.Errors, e => e.Contains("at least one game"));

        var nullFieldsValidator = new ServerSnapshotValidatorBuilder();
        ServerSnapshotReader.Read(
            new ServerSnapshotDto(1, 0, null!, null!),
            nullFieldsValidator);
        Assert.False(nullFieldsValidator.IsValid);

        var partialObjectState = JsonSerializer.SerializeToElement(new { });
        var nullObjFieldsValidator = new ServerSnapshotValidatorBuilder();
        ServerSnapshotReader.Read(
            new ServerSnapshotDto(1, 0, [new GameSnapshotDto(null!, 0, partialObjectState)], null!),
            nullObjFieldsValidator);
        Assert.False(nullObjFieldsValidator.IsValid);

        // Проверки DocumentBuilder и Reader на некорректные аргументы
        var doc = new ServerSnapshotDocumentBuilder();
        Assert.Throws<InvalidOperationException>(() => doc.AddObject(new("s", [1], [1])));
        Assert.Throws<InvalidOperationException>(() => doc.AddPendingCommand(new CommandRequestDto("g", "c", JsonSerializer.SerializeToElement(new { }), 0)));
        Assert.Throws<InvalidOperationException>(() => doc.EndGame());
        Assert.Throws<ArgumentException>(() => doc.BeginGame(" ", 0, "w1"));
        doc.BeginGame("g1", 0, "w1");
        Assert.Throws<InvalidOperationException>(() => doc.EndServer());
        doc.EndGame();
        Assert.Throws<InvalidOperationException>(() => doc.Build());
        doc.EndServer();
        Assert.NotNull(doc.Build());

        // Проверки Reader на null/невалидный JSON State
        Assert.Throws<ArgumentException>(() => ServerSnapshotReader.Read((string)null!, doc));
        Assert.Throws<ArgumentNullException>(() => ServerSnapshotReader.Read("{}", null!));
        Assert.Throws<ArgumentNullException>(() => ServerSnapshotReader.Read((ServerSnapshotDto)null!, doc));
        Assert.Throws<ArgumentException>(() => ServerSnapshotReader.Read(
            new ServerSnapshotDto(1, 0, [null!], new Dictionary<string, string>()), doc));
        Assert.Throws<ArgumentException>(() => ServerSnapshotReader.Read(
            new ServerSnapshotDto(1, 0, [new GameSnapshotDto("g", 0, JsonSerializer.SerializeToElement(123))], new Dictionary<string, string>()), doc));
        Assert.Throws<ArgumentException>(() => ServerSnapshotReader.Read(
            new ServerSnapshotDto(1, 0, [new GameSnapshotDto("g", 0, JsonSerializer.SerializeToElement(new { objects = new GameObjectSnapshotDto?[] { null } }))], new Dictionary<string, string>()), doc));
        Assert.Throws<ArgumentException>(() => ServerSnapshotReader.Read(
            new ServerSnapshotDto(1, 0, [new GameSnapshotDto("g", 0, JsonSerializer.SerializeToElement(new { objects = Array.Empty<GameObjectSnapshotDto>(), pendingCommands = new CommandRequestDto?[] { null } }))], new Dictionary<string, string>()), doc));

        // Проверки конструктора RestoredServerBuilder и неполного Build()
        var scopeFactory = new Mock<IGameScopeFactory>().Object;
        var cmdFactory = new Mock<IGameCommandFactory>().Object;
        Assert.Throws<ArgumentOutOfRangeException>(() => new RestoredServerBuilder(scopeFactory, cmdFactory, TimeSpan.Zero, (_, _) => new EmptyCommand()));
        Assert.Throws<ArgumentNullException>(() => new RestoredServerBuilder(null!, cmdFactory, TimeSpan.FromMilliseconds(10), (_, _) => new EmptyCommand()));
        Assert.Throws<ArgumentNullException>(() => new RestoredServerBuilder(scopeFactory, null!, TimeSpan.FromMilliseconds(10), (_, _) => new EmptyCommand()));
        Assert.Throws<ArgumentNullException>(() => new RestoredServerBuilder(scopeFactory, cmdFactory, TimeSpan.FromMilliseconds(10), null!));

        var incomplete = new RestoredServerBuilder(scopeFactory, cmdFactory, TimeSpan.FromMilliseconds(10), (_, _) => new EmptyCommand());
        Assert.Throws<InvalidOperationException>(() => incomplete.Build());
    }
}
