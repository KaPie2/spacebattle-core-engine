using System.Net.Http.Json;
using SpaceBattle.Lib.Server;

namespace SpaceBattle.Server;

public sealed class MigrationOptions
{
    public string ServerId { get; set; } = "";
    public string SharedKey { get; set; } = "";
    public Dictionary<string, string> Peers { get; set; } = new();
    public int TimeoutMilliseconds { get; set; } = 5000;
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(ServerId) || SharedKey.Length < 32 || TimeoutMilliseconds <= 0)
            throw new ArgumentException("Migration requires ServerId, a shared key of at least 32 characters and a positive timeout.");
        foreach (var (id, address) in Peers)
            if (string.IsNullOrWhiteSpace(id) || id == ServerId || !Uri.TryCreate(address, UriKind.Absolute, out var uri) ||
                (uri.Scheme != "https" && !(uri.Scheme == "http" && uri.IsLoopback)) || uri.UserInfo.Length != 0)
                throw new ArgumentException("Migration peers must use HTTPS or loopback HTTP and distinct server IDs.");
    }
}

public sealed class HttpMigrationTransport : IRemoteMigrationTransport, IDisposable
{
    private readonly MigrationOptions _options;
    private readonly HttpClient _client;
    public HttpMigrationTransport(MigrationOptions options)
    {
        options.Validate();
        _options = options;
        _client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
        { Timeout = TimeSpan.FromMilliseconds(options.TimeoutMilliseconds) };
        _client.DefaultRequestHeaders.Add("X-Migration-Key", options.SharedKey);
    }
    public bool HasPeer(string peer) => _options.Peers.ContainsKey(peer);
    private Uri Address(string peer, string path) => new(new Uri(_options.Peers[peer].TrimEnd('/') + "/"), path);
    public async Task<RemoteMigrationAck> SendMigrationAsync(GameMigrationPackage package, CancellationToken token)
    {
        try
        {
            using var response = await _client.PostAsJsonAsync(Address(package.TargetServerId, "internal/transfers"), package, token);
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadFromJsonAsync<RemoteMigrationAck>(cancellationToken: token)
                ?? throw new IOException("Empty migration acknowledgement.");
        }
        catch (HttpRequestException error) { throw new IOException("Migration transport failed.", error); }
    }
    public async Task<RemoteOperationLookupStatus> QueryStatusAsync(string peer, string operationId, CancellationToken token)
    {
        try
        {
            using var response = await _client.PostAsync(Address(peer, "internal/transfers/" + Uri.EscapeDataString(operationId) + "/resolve"), null, token);
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadFromJsonAsync<RemoteOperationLookupStatus>(cancellationToken: token);
        }
        catch (HttpRequestException error) { throw new IOException("Migration status request failed.", error); }
    }
    public async Task<CommandAcceptedResponseDto> ForwardAsync(string peer, CommandRequestDto request)
    {
        try
        {
            using var response = await _client.PostAsJsonAsync(Address(peer, "internal/transfers/commands"), request);
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadFromJsonAsync<CommandAcceptedResponseDto>()
                ?? new(false, "Remote delivery is uncertain.", request.CommandId);
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException)
        {
            // No automatic resend: the peer may have accepted the command before the response was lost.
            return new(false, "Remote delivery is uncertain.", request.CommandId);
        }
    }
    public bool TryForwardCommand(string peer, RemoteCommandEnvelope envelope) =>
        ForwardAsync(peer, new(envelope.GameId, envelope.Command, envelope.Arguments, envelope.Generation, envelope.CommandId))
            .GetAwaiter().GetResult().Accepted;
    public void Dispose() => _client.Dispose();
}
