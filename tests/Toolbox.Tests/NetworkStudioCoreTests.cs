using System.Net;
using System.Net.Http;
using System.Text;
using Toolbox.Extension.NetworkStudio.Core;
using Xunit;

namespace Toolbox.Tests;

public sealed class NetworkStudioCoreTests
{
    [Fact]
    public void SubnetCalculator_HandlesAllPrefixesIncluding0_24_31_32_DottedMasksAndScopes()
    {
        // Standard /24 RFC 1918
        var lan = SubnetCalculator.Calculate("192.168.1.42/24");
        Assert.Equal("192.168.1.0", lan.NetworkAddress);
        Assert.Equal("192.168.1.255", lan.BroadcastAddress);
        Assert.Equal("192.168.1.1", lan.FirstUsableHost);
        Assert.Equal("192.168.1.254", lan.LastUsableHost);
        Assert.Equal("255.255.255.0", lan.SubnetMask);
        Assert.Equal("0.0.0.255", lan.WildcardMask);
        Assert.Equal(256UL, lan.TotalAddresses);
        Assert.Equal(254UL, lan.UsableHosts);
        Assert.True(lan.IsPrivateRfc1918);

        // RFC 3021 /31 point-to-point
        var p2p = SubnetCalculator.Calculate("198.51.100.2/31");
        Assert.Equal("198.51.100.2", p2p.NetworkAddress);
        Assert.Equal("198.51.100.3", p2p.BroadcastAddress);
        Assert.Equal(2UL, p2p.UsableHosts);
        Assert.Equal("198.51.100.2", p2p.FirstUsableHost);
        Assert.Equal("198.51.100.3", p2p.LastUsableHost);

        // /32 host route
        var host = SubnetCalculator.Calculate("127.0.0.1/32");
        Assert.Equal(1UL, host.TotalAddresses);
        Assert.Equal(1UL, host.UsableHosts);
        Assert.Equal("127.0.0.1", host.FirstUsableHost);
        Assert.Equal("127.0.0.1", host.LastUsableHost);
        Assert.Contains("Loopback", host.AddressScope);

        // /0 default route (guard C# uint shift-by-32 bug)
        var def = SubnetCalculator.Calculate("0.0.0.0/0");
        Assert.Equal("0.0.0.0", def.SubnetMask);
        Assert.Equal("255.255.255.255", def.WildcardMask);
        Assert.Equal(4294967296UL, def.TotalAddresses);

        // Dotted mask input
        var dotted = SubnetCalculator.Calculate("10.1.2.3 255.255.0.0");
        Assert.Equal(16, dotted.PrefixLength);
        Assert.Equal("10.1.0.0", dotted.NetworkAddress);
        Assert.True(dotted.IsPrivateRfc1918);

        // Invalid input returns false cleanly
        Assert.False(SubnetCalculator.TryCalculate("999.1.1.1/24", out _, out var err));
        Assert.NotNull(err);
        Assert.False(SubnetCalculator.TryCalculate("10.0.0.1/33", out _, out _));
    }

    [Fact]
    public async Task LocalMockServerService_ServesStarterAndParamRoutes_CapturesTraffic_AndReleasesPortOnDispose()
    {
        int boundPort;
        using (var server = new LocalMockServerService())
        {
            server.AddOrUpdateRoute(new MockRouteDefinition
            {
                Id = "route-user-param",
                Name = "Get User By Id",
                Method = "GET",
                Path = "/api/users/:id",
                StatusCode = 200,
                ContentType = "application/json; charset=utf-8",
                ResponseBody = """{"requestedId":"{{id}}"}""",
                Enabled = true
            });

            var start = server.Start(port: 0, allowFallback: true);
            Assert.True(start.Success, start.Error);
            Assert.True(server.IsRunning);
            boundPort = start.BoundPort;

            using var http = new HttpClient { BaseAddress = new Uri(start.BaseUrl) };

            // Starter GET /api/health
            var healthResp = await http.GetAsync("/api/health");
            Assert.Equal(HttpStatusCode.OK, healthResp.StatusCode);
            Assert.True(healthResp.Headers.Contains("X-Mock-Service"));
            var healthBody = await healthResp.Content.ReadAsStringAsync();
            Assert.Contains("winui-toolbox-mock-server", healthBody);

            // Parameterized GET /api/users/:id
            var paramResp = await http.GetAsync("/api/users/usr_42");
            Assert.Equal(HttpStatusCode.OK, paramResp.StatusCode);
            var paramBody = await paramResp.Content.ReadAsStringAsync();
            Assert.Contains("\"requestedId\":\"usr_42\"", paramBody);

            // POST /api/users -> 201 Created
            var postResp = await http.PostAsync("/api/users", new StringContent("""{"name":"Ada"}""", Encoding.UTF8, "application/json"));
            Assert.Equal(HttpStatusCode.Created, postResp.StatusCode);

            // Simulated 503 Outage
            var errResp = await http.GetAsync("/api/error-demo");
            Assert.Equal(HttpStatusCode.ServiceUnavailable, errResp.StatusCode);

            // Unmatched route -> 404
            var notFound = await http.GetAsync("/api/does-not-exist");
            Assert.Equal(HttpStatusCode.NotFound, notFound.StatusCode);

            // Traffic captured
            Assert.True(server.TotalHits >= 5);
            Assert.True(server.GetTrafficHistory().Count >= 5);

            // TCP port prober sees the live mock server port as OPEN
            var probeService = new NetworkProbeService();
            var openProbe = await probeService.ProbePortAsync("127.0.0.1", boundPort, timeoutMs: 1500);
            Assert.True(openProbe.IsOpen);

            server.Stop();
            Assert.False(server.IsRunning);
        }

        // Verify socket was cleanly released: a new mock server can immediately rebind the exact same port!
        using var rebound = new LocalMockServerService();
        var rebindResult = rebound.Start(port: boundPort, allowFallback: false);
        Assert.True(rebindResult.Success, $"Port {boundPort} was not released cleanly: {rebindResult.Error}");
        Assert.Equal(boundPort, rebindResult.BoundPort);
        rebound.Stop();
    }
}
