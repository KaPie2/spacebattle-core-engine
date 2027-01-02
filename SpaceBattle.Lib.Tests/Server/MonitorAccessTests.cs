using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using SpaceBattle.Server;

namespace SpaceBattle.Lib.Tests.Server;

public sealed partial class HttpServerTests
{
    [Fact]
    public async Task RoleIsCheckedPerRequestBeforeCommandsReachTheGame()
    {
        const string player = "local-player-test-code";
        const string admin = "local-admin-test-code";
        await using var server = await RunningServer.Start(Options(), configure: app =>
        {
            app.Configuration["Access:PlayerCode"] = player;
            app.Configuration["Access:AdminCode"] = admin;
            app.MapMonitorAccess();
        });
        var client = server.Client;
        foreach (var (code, role) in new[] { (player, "player"), ("incorrect", "observer"), (admin, "admin"), ("", "observer") })
        {
            client.DefaultRequestHeaders.Remove("X-Game-Code");
            if (code.Length > 0) client.DefaultRequestHeaders.Add("X-Game-Code", code);
            using var response = await client.GetAsync("/monitor/role");
            Assert.True(response.Headers.CacheControl?.NoStore);
            Assert.Equal(role, (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("role").GetString());
            using var move = await client.PostAsJsonAsync("/commands", Request("game-1", Guid.NewGuid().ToString()));
            Assert.Equal(role == "observer" ? HttpStatusCode.Forbidden : HttpStatusCode.Accepted, move.StatusCode);
        }
        await server.App.StopAsync();
        Assert.Equal(new NVector(2, 4), server.ReadPosition("game-1"));
    }

    [Theory]
    [InlineData(15, false)]
    [InlineData(16, true)]
    [InlineData(256, true)]
    [InlineData(257, false)]
    public async Task RoleCodeLengthLimitsAreInclusive(int length, bool valid)
    {
        await using var app = WebApplication.CreateBuilder().Build();
        app.Configuration["Access:PlayerCode"] = new string('~', length);
        app.Configuration["Access:AdminCode"] = new string('!', 16);
        if (valid) app.MapMonitorAccess();
        else Assert.Throws<ArgumentException>(() => app.MapMonitorAccess());
    }

    [Theory]
    [InlineData("non-ascii-code-Ж1234", typeof(ArgumentException))]
    [InlineData("short", typeof(ArgumentException))]
    [InlineData("invalid code with spaces", typeof(ArgumentException))]
    [InlineData("identical-test-code", typeof(InvalidOperationException))]
    public async Task InvalidRoleCodesRejectStartup(string player, Type error)
    {
        await using var app = WebApplication.CreateBuilder().Build();
        app.Configuration["Access:PlayerCode"] = player;
        app.Configuration["Access:AdminCode"] = "identical-test-code";
        Assert.Throws(error, () => app.MapMonitorAccess());
    }
}
