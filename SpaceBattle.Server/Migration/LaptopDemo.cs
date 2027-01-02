using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using SpaceBattle.Lib;

namespace SpaceBattle.Server;

internal static class LaptopDemo
{
    public static X509Certificate2? Configure(WebApplicationBuilder builder, GameServerOptions games) =>
        Configure(builder, games, Console.In, Console.Out);

    internal static X509Certificate2? Configure(WebApplicationBuilder builder, GameServerOptions games,
        TextReader input, TextWriter output)
    {
        var role = builder.Configuration["DemoRole"];
        return role is null ? null : ConfigureDemoRole(role, builder, games, input, output);
    }

    private static X509Certificate2 ConfigureDemoRole(string role, WebApplicationBuilder builder, GameServerOptions games,
        TextReader input, TextWriter output)
    {
        Guard.Require(role is "A" or "B", () => new ArgumentException("Expected DemoRole A or B."));
        var local = ParseAddress(builder.Configuration["DemoIp"]);
        var other = role == "A" ? "B" : "A";
        var port = role == "A" ? 5191 : 5192;
        using var key = RSA.Create(2048);
        var request = new CertificateRequest($"CN=SpaceBattle-{role}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        names.AddIpAddress(local);
        request.CertificateExtensions.Add(names.Build());
        var now = DateTimeOffset.UtcNow;
        using var temporary = request.CreateSelfSigned(now.AddMinutes(-5), now.AddHours(8));
        var secret = role == "A" ? Convert.ToHexString(RandomNumberGenerator.GetBytes(32)) : "";
        var code = $"{role}|{local}|{temporary.GetCertHashString(HashAlgorithmName.SHA256)}";
        output.WriteLine(role == "A" ? $"{code}|{secret}" : code);
        output.WriteLine($"Вставьте строку с ноутбука {other} и нажмите Enter");
        var parts = ReadPeerCode(other, input, output);
        var peer = ParseAddress(parts[1]);
        Guard.When(role == "B", () =>
        {
            secret = parts[3];
            foreach (var game in games.Games) game.Id = $"B-{game.Id}";
        });
        games.ServerId = role;
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Migration:SharedKey"] = secret,
            ["Migration:LocalMonitor"] = "true",
            [$"Migration:Peers:{other}"] = $"https://{peer}:5443",
            ["Migration:PeerFingerprint"] = parts[2]
        });
        var certificate = new X509Certificate2(temporary.Export(X509ContentType.Pfx));
        builder.WebHost.ConfigureKestrel(server =>
        {
            server.Listen(IPAddress.Loopback, port);
            server.Listen(local, 5443, endpoint => endpoint.UseHttps(certificate));
        });
        output.WriteLine($"Монитор {role} — http://127.0.0.1:{port}/monitor.html");
        return certificate;
    }

    private static string[] ReadPeerCode(string other, TextReader input, TextWriter output)
    {
        string[]? matched = null;
        while (matched is null && input.ReadLine() is { } line)
        {
            var parts = line.Trim().Split('|');
            var valid = parts.Length == (other == "A" ? 4 : 3) && parts[0] == other &&
                IPAddress.TryParse(parts[1], out var address) && address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork &&
                !address.Equals(IPAddress.Any) && parts.Skip(2).All(value => value.Length == 64 && value.All(Uri.IsHexDigit));
            matched = valid ? parts : null;
            Guard.When(!valid, () => output.WriteLine($"Проверьте строку с ноутбука {other} и вставьте её целиком."));
        }
        return matched ?? throw new EndOfStreamException("Ввод закрыт.");
    }

    private static IPAddress ParseAddress(string? text)
    {
        IPAddress? address = null;
        var valid = IPAddress.TryParse(text, out address) &&
            address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && !address.Equals(IPAddress.Any);
        Guard.Require(valid, () => new ArgumentException("Укажите IPv4-адрес ноутбука."));
        return address!;
    }
}
