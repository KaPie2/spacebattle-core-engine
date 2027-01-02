using System.Net.Http.Json;
using SpaceBattle.Lib;
using SpaceBattle.Lib.Server;

namespace SpaceBattle.Server;

public sealed class MigrationOptions
{
    public bool LocalMonitor { get; set; }
    public string? PeerFingerprint { get; set; }
    public string SharedKey { get; set; } = "";
    public Dictionary<string, string> Peers { get; set; } = new();
    public int TimeoutMilliseconds { get; set; } = 5000;
    public void Validate(string serverId)
    {
        Guard.Reject(string.IsNullOrWhiteSpace(serverId) || string.IsNullOrWhiteSpace(SharedKey) || SharedKey.Length < 32 || TimeoutMilliseconds <= 0,
            () => new ArgumentException("Migration requires ServerId, a shared key of at least 32 characters and a positive timeout."));
        foreach (var (id, address) in Peers)
            Guard.Reject(string.IsNullOrWhiteSpace(id) || id == serverId || !Uri.TryCreate(address, UriKind.Absolute, out var uri) ||
                (uri.Scheme != "https" && !(uri.Scheme == "http" && uri.IsLoopback)) || uri.UserInfo.Length != 0 ||
                uri.Query.Length != 0 || uri.Fragment.Length != 0,
                () => new ArgumentException("Migration peers must use HTTPS or loopback HTTP and distinct server IDs."));
    }
}

public sealed class HttpMigrationTransport : IRemoteMigrationTransport, IDisposable
{
    private readonly MigrationOptions _options;
    private readonly HttpClient _client;
    public HttpMigrationTransport(MigrationOptions options, string serverId)
    {
        options.Validate(serverId);
        _options = options;
        var handler = new HttpClientHandler { AllowAutoRedirect = false };
        Guard.When(options.PeerFingerprint is { Length: > 0 }, () =>
        {
            var fingerprint = options.PeerFingerprint!;
            Guard.Reject(options.Peers.Count != 1 || new Uri(options.Peers.Single().Value).Scheme != "https",
                () => new ArgumentException("Certificate pinning requires one HTTPS peer."));
            handler.UseProxy = false;
            handler.ServerCertificateCustomValidationCallback = (_, certificate, _, errors) =>
                certificate is not null &&
                (errors & ~System.Net.Security.SslPolicyErrors.RemoteCertificateChainErrors) == 0 &&
                DateTime.Now >= certificate.NotBefore && DateTime.Now <= certificate.NotAfter &&
                fingerprint.Equals(certificate.GetCertHashString(System.Security.Cryptography.HashAlgorithmName.SHA256),
                    StringComparison.OrdinalIgnoreCase);
        });
        _client = new HttpClient(handler)
        { Timeout = TimeSpan.FromMilliseconds(options.TimeoutMilliseconds) };
        _client.DefaultRequestHeaders.Add("X-Migration-Key", options.SharedKey);
    }
    public bool HasPeer(string peer) => _options.Peers.ContainsKey(peer);

    internal async Task<HttpResponseMessage> SendProxyAsync(string peer, string path, object? body, CancellationToken token)
    {
        using var request = new HttpRequestMessage(body is null ? HttpMethod.Get : HttpMethod.Post,
            Address(peer, "internal/transfers/play/" + path));
        Guard.When(body is not null, () => request.Content = JsonContent.Create(body));
        return await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
    }
    public async Task<RemoteOperationLookupStatus> ResolveAsync(string peer, string operationId, CancellationToken token)
    {
        var path = "internal/transfers/" + Uri.EscapeDataString(operationId) + "/resolve";
        using var response = await _client.PostAsync(Address(peer, path), null, token);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<RemoteOperationLookupStatus>(cancellationToken: token);
    }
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
            using var response = await _client.GetAsync(Address(peer, "internal/transfers/" + Uri.EscapeDataString(operationId)), token);
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadFromJsonAsync<RemoteOperationLookupStatus>(cancellationToken: token);
        }
        catch (HttpRequestException error) { throw new IOException("Migration status request failed.", error); }
    }
    public async Task<CommandAcceptedResponseDto> ForwardAsync(string peer, RemoteCommandEnvelope request, CancellationToken token)
    {
        try
        {
            using var response = await _client.PostAsJsonAsync(Address(peer, "internal/transfers/commands"), request, token);
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadFromJsonAsync<CommandAcceptedResponseDto>(cancellationToken: token)
                ?? new(false, SubmissionReasons.DeliveryUncertain, request.CommandId);
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException or IOException or System.Text.Json.JsonException)
        {
            // No automatic resend: the peer may have accepted the command before the response was lost.
            return new(false, SubmissionReasons.DeliveryUncertain, request.CommandId);
        }
    }
    public void Dispose() => _client.Dispose();
}
