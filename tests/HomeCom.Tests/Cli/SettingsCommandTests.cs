using System.Net;
using System.Text.Json;
using HomeCom.Cli;
using HomeCom.Tests.Core;

namespace HomeCom.Tests.Cli;

public sealed class SettingsCommandTests
{
    [Theory]
    [InlineData("settings")]
    [InlineData("settings --section unknown --device synthetic")]
    [InlineData("settings --section hot-water --include-schedules --device synthetic")]
    [InlineData("settings --section heat-source --include-schedules --device synthetic")]
    [InlineData("settings --date 2026-01-02 --device synthetic")]
    [InlineData("settings --set-value 7 --device synthetic")]
    [InlineData("settings --device synthetic --section")]
    [InlineData("settings --device synthetic --section heating --section hot-water")]
    [InlineData("settings --device synthetic --section=heating --section=hot-water")]
    [InlineData("settings --device synthetic --device other")]
    public async Task InvalidArgumentsAreOffline(string command)
    {
        var result = await Run(
            command,
            (_, _) => throw new Exception("No network"),
            credentials: false
        );
        Assert.Equal(2, result.Code);
        using var doc = JsonDocument.Parse(result.Output);
        Assert.Equal(
            "invalid_arguments",
            doc.RootElement.GetProperty("error").GetProperty("code").GetString()
        );
    }

    [Theory]
    [InlineData("success", 0)]
    [InlineData("partial", 0)]
    [InlineData("empty", 0)]
    [InlineData("failed", 1)]
    [InlineData("malformed", 1)]
    [InlineData("limit", 1)]
    [InlineData("auth", 3)]
    public async Task OneDocumentRetainsDataAndExitSemantics(string mode, int expected)
    {
        var result = await Run("settings --section heating --device synthetic", (request, _) => mode
            == "auth"
                ? Task.FromResult(FakeHttp.Json("{}", HttpStatusCode.Forbidden))
                : VerifiedReadTests.Bulk(
                    request,
                    p =>
                        mode == "empty" ? new { references = Array.Empty<string>() }
                        : mode == "limit"
                        && p.EndsWith("/temperatureLevels", StringComparison.Ordinal)
                            ? new
                            {
                                references = Enumerable
                                    .Range(0, 9)
                                    .Select(i => p + "/p" + i)
                                    .ToArray(),
                            }
                        : mode == "malformed" && p == "/heatingCircuits"
                            ? new { references = new[] { "https://invalid.test" } }
                        : SettingsReadTests.Payload(p),
                    p =>
                        mode == "failed" && p != "/heatingCircuits"
                        || mode == "partial" && p.EndsWith("/maxFlowTemp", StringComparison.Ordinal)
                            ? 403
                            : 200
                ));
        Assert.Equal(expected, result.Code);
        using var doc = JsonDocument.Parse(result.Output);
        var data = doc.RootElement.GetProperty("data");
        Assert.Equal("synthetic", data.GetProperty("gatewayId").GetString());
        Assert.False(data.GetProperty("schedulesIncluded").GetBoolean());
        Assert.True(data.TryGetProperty("groups", out _));
        Assert.False(data.TryGetProperty("settings", out _));
        Assert.Equal(expected != 0, doc.RootElement.TryGetProperty("error", out _));
        Assert.True(doc.RootElement.TryGetProperty("meta", out _));
        Assert.All(data.GetProperty("selectedPrograms").EnumerateArray(), p =>
        {
            Assert.Equal("not_requested", p.GetProperty("outcome").GetString());
            Assert.Empty(p.GetProperty("switchPoints").EnumerateArray());
            Assert.False(p.TryGetProperty("resource", out _));
        });
        Assert.DoesNotContain("namecustom", result.Output);
    }

    [Fact]
    public async Task DetailsOnlyRenderWhileSchedulesChangeRequests()
    {
        async Task<(string[] Requests, string Output)> Capture(string flags)
        {
            var requests = new List<string>();
            var result = await Run(
                "settings --section heating --device synthetic " + flags,
                async (request, _) =>
                {
                    requests.Add(await request.Content!.ReadAsStringAsync());
                    return await VerifiedReadTests.Bulk(request, p =>
                        p.EndsWith("/controlType", StringComparison.Ordinal)
                            ? new { value = "[red]untrusted[/]\u001b\n" }
                            : SettingsReadTests.Payload(p)
                    );
                },
                json: false
            );
            Assert.Equal(0, result.Code);
            Assert.Contains("Partial readable configuration", result.Output);
            Assert.Contains("[red]untrusted[/]", result.Output);
            Assert.DoesNotContain('\u001b', result.Output);
            return (requests.ToArray(), result.Output);
        }
        var normal = await Capture("");
        var details = await Capture("--details");
        Assert.Equal(normal.Requests, details.Requests);
        Assert.DoesNotContain("06:15", details.Output);
        Assert.Contains("Provider constraints", details.Output);
        var schedules = await Capture("--details --include-schedules");
        Assert.NotEqual(details.Requests, schedules.Requests);
        Assert.Contains("06:15", schedules.Output);
        Assert.Contains("not proof of effective", schedules.Output);
    }

    [Fact]
    public async Task MidwayFailureHasOneErrorAndEarlierData()
    {
        var calls = 0;
        var result = await Run(
            "settings --section heating --include-schedules --device synthetic",
            (request, _) =>
                ++calls == 1
                    ? VerifiedReadTests.Bulk(request, SettingsReadTests.Payload)
                    : throw new HomeCom.Core.HomeComApiException("transport_failure")
        );
        Assert.Equal(1, result.Code);
        using var doc = JsonDocument.Parse(result.Output);
        Assert.Single(
            doc.RootElement.GetProperty("data")
                .GetProperty("discovery")
                .GetProperty("circuits")
                .EnumerateArray()
        );
        Assert.True(doc.RootElement.TryGetProperty("error", out _));
        Assert.Equal(4, calls); // Discovery plus the existing bounded three transport attempts; no final phase.
    }

    [Fact]
    public async Task HelpAndMissingCredentialsAreOffline()
    {
        var help = await Run(
            "settings --help",
            (_, _) => throw new Exception("No network"),
            credentials: false
        );
        Assert.Equal(0, help.Code);
        Assert.Contains("household routines", help.Output);
        var missing = await Run(
            "settings --section heat-source --device synthetic",
            (_, _) => throw new Exception("No network"),
            credentials: false
        );
        Assert.Equal(3, missing.Code);
    }

    private static async Task<(int Code, string Output)> Run(
        string args,
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send,
        bool json = true,
        bool credentials = true
    )
    {
        using var http = new HttpClient(new FakeHttp(send));
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var command = args.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (json)
            command = command.Append("--json").ToArray();
        var code = await CliApplication.RunAsync(
            command,
            http,
            "unused",
            n => credentials && n == "HOMECOM_ACCESS_TOKEN" ? "synthetic-token" : null,
            TextReader.Null,
            stdout,
            stderr,
            false,
            new TestClock(DateTimeOffset.Parse("2026-01-02T03:04:05Z")),
            default
        );
        return (code, stdout.ToString());
    }
}
