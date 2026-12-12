using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using SpaceBattle.Lib.Server;
using SpaceBattle.Server;

namespace SpaceBattle.Lib.Tests.Server;

public sealed class RemoteTransferProcessTests
{
    private const string Key = "local-test-key-only-0123456789abcdef";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task TwoProcesses_TransferState_ForwardLateCommands_RejectDuplicatesAndLateActivation()
    {
        await using var target = await Node.Start("target", new Dictionary<string, string> { ["source"] = "http://127.0.0.1:1" }, false);
        await using var source = await Node.Start("source", new Dictionary<string, string> { ["target"] = target.Url }, true);
        Assert.NotEqual(source.ProcessId, target.ProcessId);
        using var unauthorized = await source.Client.PostAsJsonAsync("/internal/transfers/start", new TransferRequest("game-1", "target"));
        Assert.Equal(HttpStatusCode.Unauthorized, unauthorized.StatusCode);
        source.Client.DefaultRequestHeaders.Add("X-Migration-Key", Key);
        target.Client.DefaultRequestHeaders.Add("X-Migration-Key", Key);
        using var first = await source.Client.PostAsJsonAsync("/commands", Move("game-1", "before"));
        Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
        await source.WaitFor("commandId=before, position=[1,2]");
        using var transfer = await source.Client.PostAsJsonAsync("/internal/transfers/start", new TransferRequest("game-1", "target"));
        transfer.EnsureSuccessStatusCode();
        var result = await transfer.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Completed", result.GetProperty("status").GetString());
        var operation = result.GetProperty("operationId").GetString()!;

        using var late = await source.Client.PostAsJsonAsync("/commands", Move("game-1", "late"));
        Assert.Equal(HttpStatusCode.Accepted, late.StatusCode);
        await target.WaitFor("commandId=late, position=[2,4]");
        Assert.DoesNotContain(source.Logs, line => line.Contains("commandId=late,"));
        using var duplicate = await target.Client.PostAsJsonAsync("/internal/transfers", Package(operation));
        Assert.Equal(RemoteAckStatus.AlreadyAccepted, (await duplicate.Content.ReadFromJsonAsync<RemoteMigrationAck>())!.Status);
        using var altered = await target.Client.PostAsJsonAsync("/internal/transfers", Package(operation) with { GameId = "other-game" });
        Assert.Equal(RemoteAckStatus.Rejected, (await altered.Content.ReadFromJsonAsync<RemoteMigrationAck>())!.Status);
        using var direct = await target.Client.PostAsJsonAsync("/commands", Move("game-1", "direct"));
        Assert.Equal(HttpStatusCode.Accepted, direct.StatusCode);
        await target.WaitFor("commandId=direct, position=[3,6]");

        // The target already owns game-2: refusal must resume the source's game.
        using var refused = await source.Client.PostAsJsonAsync("/internal/transfers/start", new TransferRequest("game-2", "target"));
        Assert.Equal("Rejected", (await refused.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("status").GetString());
        using var resumed = await source.Client.PostAsJsonAsync("/commands", Move("game-2", "resumed"));
        Assert.Equal(HttpStatusCode.Accepted, resumed.StatusCode);
        await source.WaitFor("commandId=resumed, position=[12,11]");

        // A terminal negative answer excludes a delayed request creating a second owner.
        var missing = Guid.NewGuid().ToString("N");
        using var resolve = await target.Client.PostAsync($"/internal/transfers/{missing}/resolve", null);
        Assert.Equal(RemoteOperationLookupStatus.Rejected, await resolve.Content.ReadFromJsonAsync<RemoteOperationLookupStatus>());
        using var delayed = await target.Client.PostAsJsonAsync("/internal/transfers", Package(missing) with { GameId = "delayed" });
        Assert.Equal(RemoteAckStatus.Rejected, (await delayed.Content.ReadFromJsonAsync<RemoteMigrationAck>())!.Status);
    }

    [Fact]
    public async Task UnreachablePeer_LeavesGamePaused_WhileOtherGamesContinue()
    {
        await using var source = await Node.Start("source", new Dictionary<string, string> { ["target"] = "http://127.0.0.1:1" }, true);
        source.Client.DefaultRequestHeaders.Add("X-Migration-Key", Key);
        using var transfer = await source.Client.PostAsJsonAsync("/internal/transfers/start", new TransferRequest("game-1", "target"));
        var result = await transfer.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Indeterminate", result.GetProperty("status").GetString());
        using var paused = await source.Client.PostAsJsonAsync("/commands", Move("game-1", "paused"));
        Assert.Equal(HttpStatusCode.Conflict, paused.StatusCode);
        using var unaffected = await source.Client.PostAsJsonAsync("/commands", Move("game-2", "unaffected"));
        Assert.Equal(HttpStatusCode.Accepted, unaffected.StatusCode);
        await source.WaitFor("commandId=unaffected, position=[12,11]");
        var operation = result.GetProperty("operationId").GetString();
        using var reconcile = await source.Client.PostAsync($"/internal/transfers/{operation}/reconcile", null);
        Assert.Equal("Indeterminate", (await reconcile.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("status").GetString());
    }

    private static CommandRequestDto Move(string game, string id) =>
        new(game, "Move", JsonSerializer.SerializeToElement(new { objectId = "ship-1" }), 0, id);
    private static GameMigrationPackage Package(string operation) => new(operation, "game-1", "source", "target", 0,
        JsonSerializer.SerializeToElement(new GameStateSnapshotDto([new("ship-1", [1, 2], [1, 2])], []),
            new JsonSerializerOptions(JsonSerializerDefaults.Web)), []);

    private sealed class Node : IAsyncDisposable
    {
        private readonly Process _process;
        private readonly string _directory;
        private readonly TaskCompletionSource<string> _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ConcurrentQueue<string> Logs { get; } = new();
        public HttpClient Client { get; } = new() { Timeout = Timeout };
        public string Url { get; private set; } = "";
        public int ProcessId => _process.Id;
        private Node(string serverId, Dictionary<string, string> peers, bool source)
        {
            _directory = Path.Combine(Path.GetTempPath(), "spacebattle-peer-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_directory);
            var games = new List<GameOptions>();
            if (source) games.Add(new() { Id = "game-1", Objects = [new() { Id = "ship-1", Position = [0, 0], Velocity = [1, 2] }] });
            games.Add(new() { Id = "game-2", Objects = [new() { Id = "ship-1", Position = [10, 10], Velocity = [2, 1] }] });
            File.WriteAllText(Path.Combine(_directory, "appsettings.json"), JsonSerializer.Serialize(new
            {
                Urls = "http://127.0.0.1:0",
                GameServer = new GameServerOptions { WorkerCount = 2, Games = games },
                Migration = new MigrationOptions { ServerId = serverId, SharedKey = Key, Peers = peers, TimeoutMilliseconds = 5000 }
            }));
            var start = new ProcessStartInfo("dotnet")
            {
                WorkingDirectory = _directory,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            start.ArgumentList.Add(typeof(ServerApplication).Assembly.Location);
            _process = new Process { StartInfo = start, EnableRaisingEvents = true };
            _process.OutputDataReceived += (_, args) => Read(args.Data);
            _process.ErrorDataReceived += (_, args) => Read(args.Data);
            _process.Exited += (_, _) => _ready.TrySetException(new InvalidOperationException(string.Join("\n", Logs)));
        }
        private void Read(string? line)
        {
            if (line is null) return;
            Logs.Enqueue(line);
            const string prefix = "Now listening on: ";
            int index = line.IndexOf(prefix, StringComparison.Ordinal);
            if (index >= 0) _ready.TrySetResult(line[(index + prefix.Length)..].Trim());
        }
        public static async Task<Node> Start(string id, Dictionary<string, string> peers, bool source)
        {
            var node = new Node(id, peers, source);
            try
            {
                node._process.Start();
                node._process.BeginOutputReadLine();
                node._process.BeginErrorReadLine();
                node.Url = await node._ready.Task.WaitAsync(Timeout);
                node.Client.BaseAddress = new Uri(node.Url);
                return node;
            }
            catch { await node.DisposeAsync(); throw; }
        }
        public async Task WaitFor(string text)
        {
            using var timeout = new CancellationTokenSource(Timeout);
            while (!Logs.Any(line => line.Contains(text, StringComparison.Ordinal)))
            {
                if (_process.HasExited) throw new InvalidOperationException(string.Join("\n", Logs));
                await Task.Delay(20, timeout.Token);
            }
        }
        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            if (!_process.HasExited) _process.Kill(entireProcessTree: true);
            await _process.WaitForExitAsync().WaitAsync(Timeout);
            _process.Dispose();
            Directory.Delete(_directory, recursive: true);
        }
    }
}
