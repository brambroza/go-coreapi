using System.Net;
using System.Text;
using System.Text.Json;
using goalongapi.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace goalongapi.Tests;

/// <summary>Zabbix Map Studio — config, การตรวจ input, การอ่านผล และ header ที่ส่งไป Zabbix</summary>
public class NisZabbixClientTests
{
    private sealed class FakeHandler(Func<HttpRequestMessage, string, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<(HttpRequestMessage Request, string Body)> Calls { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            Calls.Add((request, body));
            return respond(request, body);
        }
    }

    private sealed class FakeFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private static NisZabbixOptions Options(string? url = "https://zbx.example.com", string? token = "secret-token", bool allowHttp = false) =>
        new(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["NisZabbix:Url"] = url,
            ["NisZabbix:ApiToken"] = token,
            ["NisZabbix:AllowHttp"] = allowHttp ? "true" : "false",
        }).Build());

    private static HttpResponseMessage Json(string json) => new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static (NisZabbixClient Client, FakeHandler Handler) Client(Func<string, string> answer, NisZabbixOptions? options = null)
    {
        var handler = new FakeHandler((_, body) => Json(answer(JsonDocument.Parse(body).RootElement.GetProperty("method").GetString()!)));
        return (new NisZabbixClient(new FakeFactory(handler), options ?? Options(), NullLogger<NisZabbixClient>.Instance), handler);
    }

    private static JsonElement Parse(string json) => JsonDocument.Parse(json).RootElement.Clone();

    // ── config ──

    [Theory]
    [InlineData("https://zbx.example.com", "https://zbx.example.com/api_jsonrpc.php")]
    [InlineData("https://zbx.example.com/zabbix/", "https://zbx.example.com/zabbix/api_jsonrpc.php")]
    [InlineData("https://zbx.example.com/api_jsonrpc.php?x=1#y", "https://zbx.example.com/api_jsonrpc.php")]
    [InlineData("https://zbx.example.com:8443", "https://zbx.example.com:8443/api_jsonrpc.php")]
    public void NormalizeApiUrl_AppendsEndpoint(string raw, string expected) =>
        Assert.Equal(expected, NisZabbixOptions.NormalizeApiUrl(raw, allowHttp: false));

    [Theory]
    [InlineData("")]
    [InlineData("not a url")]
    [InlineData("http://zbx.example.com")]
    [InlineData("ftp://zbx.example.com")]
    [InlineData("https://user:pass@zbx.example.com")]
    public void NormalizeApiUrl_RejectsUnsafe(string raw) => Assert.Equal("", NisZabbixOptions.NormalizeApiUrl(raw, allowHttp: false));

    [Fact]
    public void NormalizeApiUrl_HttpOnlyWhenAllowed() =>
        Assert.Equal("http://10.0.0.5/api_jsonrpc.php", NisZabbixOptions.NormalizeApiUrl("http://10.0.0.5", allowHttp: true));

    [Fact]
    public void Options_NotConfiguredWithoutToken()
    {
        Assert.False(Options(token: "").Configured);
        Assert.False(Options(url: "http://zbx.example.com").Configured);
        Assert.True(Options().Configured);
        Assert.Equal("zbx.example.com", Options().ServerName);
    }

    // ── input ──

    [Theory]
    [InlineData("12", true)]
    [InlineData("", false)]
    [InlineData("12a", false)]
    [InlineData("1;drop", false)]
    [InlineData(null, false)]
    public void IsValidGroupId(string? value, bool expected) => Assert.Equal(expected, NisZabbixClient.IsValidGroupId(value));

    [Theory]
    [InlineData("net.if.in[ifHCInOctets.", true)]
    [InlineData("net.if.in[", true)]
    [InlineData("key\"inject", false)]
    [InlineData("", false)]
    public void IsValidKeyPrefix(string value, bool expected) => Assert.Equal(expected, NisZabbixClient.IsValidKeyPrefix(value));

    [Fact]
    public void CleanHostNames_TrimsAndDeduplicates() =>
        Assert.Equal(["SW1", "FW"], NisZabbixClient.CleanHostNames([" SW1 ", "", null, "SW1", "FW"])!);

    [Fact]
    public void CleanHostNames_RejectsTooLongOrTooMany()
    {
        Assert.Null(NisZabbixClient.CleanHostNames([new string('a', 129)]));
        Assert.Null(NisZabbixClient.CleanHostNames(["bad\nname"]));
        Assert.Null(NisZabbixClient.CleanHostNames(Enumerable.Range(0, 301).Select(i => "h" + i)));
        Assert.Empty(NisZabbixClient.CleanHostNames(null)!);
    }

    // ── parse ──

    [Fact]
    public void ParseHosts_PicksMainInterfaceIpAndTemplates()
    {
        var hosts = NisZabbixClient.ParseHosts(Parse("""
            [{"hostid":"10","host":"SW1","name":"Core switch","status":"0",
              "interfaces":[{"ip":"","main":"0"},{"ip":"10.0.0.9","main":"0"},{"ip":"10.0.0.1","main":"1"}],
              "parentTemplates":[{"name":"Cisco IOS by SNMP"}]},
             {"hostid":"11","host":"NoName","interfaces":[]},
             {"hostid":"12","host":""}]
            """));
        Assert.Equal(2, hosts.Count);
        Assert.Equal("10.0.0.1", hosts[0].Ip);
        Assert.Equal("Core switch", hosts[0].Name);
        Assert.Equal(["Cisco IOS by SNMP"], hosts[0].Templates);
        Assert.Equal("NoName", hosts[1].Name);
        Assert.Equal("", hosts[1].Ip);
    }

    [Fact]
    public void ParsePortItems_KeepsOnlyRequestedHosts()
    {
        var items = NisZabbixClient.ParsePortItems(Parse("""
            [{"hostid":"10","key_":"net.if.in[ifHCInOctets.50]","name":"Interface gi50(uplink): Bits received"},
             {"hostid":"99","key_":"net.if.in[ifHCInOctets.1]","name":"x"}]
            """), new Dictionary<string, string> { ["10"] = "SW1" });
        var item = Assert.Single(items);
        Assert.Equal("SW1", item.Host);
        Assert.Equal("net.if.in[ifHCInOctets.50]", item.Key);
    }

    [Fact]
    public void ParseVmHypervisors_ReadsHostAndLastValue()
    {
        var rows = NisZabbixClient.ParseVmHypervisors(Parse("""
            [{"hostid":"1","lastvalue":"esxi1.alphadeal54.local","hosts":[{"host":"564d11ad","name":"APD-DC1"}]},
             {"hostid":"2","lastvalue":"","hosts":[{"host":"564d2","name":"x"}]},
             {"hostid":"3","lastvalue":"hv","hosts":[]},
             {"hostid":"4","lastvalue":" 172.19.1.2 ","hosts":[{"host":"vm4"}]}]
            """));
        Assert.Equal(2, rows.Count);
        Assert.Equal(new goalongapi.Dtos.Nis.NisZabbixVmHypervisorDto("564d11ad", "APD-DC1", "esxi1.alphadeal54.local"), rows[0]);
        Assert.Equal(new goalongapi.Dtos.Nis.NisZabbixVmHypervisorDto("vm4", "vm4", "172.19.1.2"), rows[1]);
    }

    [Fact]
    public async Task VmHypervisors_SearchesHypervisorKeyInGroup()
    {
        var (client, handler) = Client(_ => """{"jsonrpc":"2.0","result":[],"id":1}""");
        Assert.Empty(await client.VmHypervisorsAsync("73", CancellationToken.None));
        var (_, body) = Assert.Single(handler.Calls);
        var p = JsonDocument.Parse(body).RootElement.GetProperty("params");
        Assert.Equal("item.get", JsonDocument.Parse(body).RootElement.GetProperty("method").GetString());
        Assert.Equal("73", p.GetProperty("groupids")[0].GetString());
        Assert.Equal("vmware.vm.hv.name[", p.GetProperty("search").GetProperty("key_").GetString());
    }

    [Fact]
    public async Task VmHypervisors_RejectsBadGroupId() =>
        Assert.Equal(400, (await Assert.ThrowsAsync<NisZabbixException>(() =>
            Client(_ => "{}").Client.VmHypervisorsAsync("1 OR 1", CancellationToken.None))).Status);

    [Fact]
    public void ParseHostGroups_SkipsRowsWithoutId() =>
        Assert.Single(NisZabbixClient.ParseHostGroups(Parse("""[{"groupid":"4","name":"APD"},{"name":"x"}]""")));

    // ── JSON-RPC ──

    [Fact]
    public async Task Version_SendsNoAuthorizationHeader()
    {
        var (client, handler) = Client(_ => """{"jsonrpc":"2.0","result":"8.0.0","id":1}""");
        Assert.Equal("8.0.0", await client.VersionAsync(CancellationToken.None));
        var (request, body) = Assert.Single(handler.Calls);
        Assert.Null(request.Headers.Authorization);
        Assert.Equal("https://zbx.example.com/api_jsonrpc.php", request.RequestUri!.ToString());
        Assert.Equal("application/json-rpc", request.Content!.Headers.ContentType!.MediaType);
        Assert.Equal("apiinfo.version", JsonDocument.Parse(body).RootElement.GetProperty("method").GetString());
    }

    [Fact]
    public async Task HostGroups_SendsBearerToken()
    {
        var (client, handler) = Client(_ => """{"jsonrpc":"2.0","result":[{"groupid":"4","name":"APD"}],"id":1}""");
        var groups = await client.HostGroupsAsync(CancellationToken.None);
        Assert.Equal("APD", Assert.Single(groups).Name);
        Assert.Equal("Bearer", handler.Calls[0].Request.Headers.Authorization!.Scheme);
        Assert.Equal("secret-token", handler.Calls[0].Request.Headers.Authorization!.Parameter);
    }

    [Fact]
    public async Task Ports_LooksUpHostIdsThenItems()
    {
        var (client, handler) = Client(method => method == "host.get"
            ? """{"result":[{"hostid":"10","host":"SW1"}]}"""
            : """{"result":[{"hostid":"10","key_":"net.if.in[ifHCInOctets.3]","name":"Interface port1(): Bits received"}]}""");
        var items = await client.PortsAsync(["SW1"], NisZabbixClient.DefaultKeyPrefix, CancellationToken.None);
        Assert.Equal("SW1", Assert.Single(items).Host);
        Assert.Equal(2, handler.Calls.Count);
        var itemParams = JsonDocument.Parse(handler.Calls[1].Body).RootElement.GetProperty("params");
        Assert.Equal("10", itemParams.GetProperty("hostids")[0].GetString());
        Assert.Equal(NisZabbixClient.DefaultKeyPrefix, itemParams.GetProperty("search").GetProperty("key_").GetString());
        Assert.True(itemParams.GetProperty("startSearch").GetBoolean());
    }

    [Fact]
    public async Task Ports_NoMatchingHost_SkipsItemCall()
    {
        var (client, handler) = Client(_ => """{"result":[]}""");
        Assert.Empty(await client.PortsAsync(["missing"], NisZabbixClient.DefaultKeyPrefix, CancellationToken.None));
        Assert.Single(handler.Calls);
    }

    [Fact]
    public async Task ApiError_BecomesReadable502()
    {
        var (client, _) = Client(_ => """{"jsonrpc":"2.0","error":{"code":-32602,"message":"Invalid params.","data":"Session terminated, re-login, please."},"id":1}""");
        var ex = await Assert.ThrowsAsync<NisZabbixException>(() => client.HostGroupsAsync(CancellationToken.None));
        Assert.Equal(502, ex.Status);
        Assert.Equal("zabbix_error", ex.Code);
        Assert.Contains("Session terminated", ex.Message);
    }

    [Fact]
    public async Task NotConfigured_Returns503WithoutCalling()
    {
        var (client, handler) = Client(_ => "{}", Options(token: ""));
        var ex = await Assert.ThrowsAsync<NisZabbixException>(() => client.VersionAsync(CancellationToken.None));
        Assert.Equal(503, ex.Status);
        Assert.Empty(handler.Calls);
    }

    [Fact]
    public async Task Hosts_RejectsBadGroupIdBeforeCalling()
    {
        var (client, handler) = Client(_ => "{}");
        var ex = await Assert.ThrowsAsync<NisZabbixException>(() => client.HostsAsync("1 OR 1", CancellationToken.None));
        Assert.Equal(400, ex.Status);
        Assert.Empty(handler.Calls);
    }

    [Fact]
    public void ReadResult_HttpErrorAndGarbage()
    {
        var client = new NisZabbixClient(new FakeFactory(new FakeHandler((_, _) => Json("{}"))), Options(), NullLogger<NisZabbixClient>.Instance);
        Assert.Equal(502, Assert.Throws<NisZabbixException>(() => client.ReadResult("m", 500, "")).Status);
        Assert.Equal("zabbix_bad_response", Assert.Throws<NisZabbixException>(() => client.ReadResult("m", 200, "<html>")).Code);
        Assert.Equal("zabbix_bad_response", Assert.Throws<NisZabbixException>(() => client.ReadResult("m", 200, "{}")).Code);
    }
}
