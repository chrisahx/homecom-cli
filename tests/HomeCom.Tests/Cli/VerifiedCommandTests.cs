using System.Text.Json;
using HomeCom.Cli;
using HomeCom.Tests.Core;

namespace HomeCom.Tests.Cli;

public sealed class VerifiedCommandTests
{
    [Theory]
    [InlineData("energy --date yesterday --device synthetic", 2)]
    [InlineData("energy --date 2025-02-29 --device synthetic", 2)]
    [InlineData("energy --month 2026-12 --resolution hourly --device synthetic", 2)]
    [InlineData("energy --date 2026-12-09 --month 2026-12 --device synthetic", 2)]
    [InlineData("energy --lifetime --timezone Europe/Stockholm --device synthetic", 2)]
    [InlineData("energy --date 2026-12-09 --domain pool --device synthetic", 2)]
    [InlineData("status", 2)]
    [InlineData("info", 2)]
    [InlineData("circuits", 2)]
    [InlineData("resources", 2)]
    public async Task InvalidArgumentsNeverAccessNetwork(string args, int expected)
    {
        var result = await Run(args, (_, _) => throw new Exception("No network allowed"));
        Assert.Equal(expected, result.Code);
        Assert.Equal(
            "invalid_arguments",
            result.Json.GetProperty("error").GetProperty("code").GetString()
        );
    }

    [Fact]
    public async Task CatalogueWithoutProbeIsOfflineAndDoesNotClaimAvailability()
    {
        var result = await Run("resources --device synthetic", (_, _) =>
            throw new Exception("No network allowed")
        );
        Assert.Equal(0, result.Code);
        Assert.Contains(
            "no live requests",
            result.Json.GetProperty("data").GetProperty("warning").GetString()
        );
    }

    [Theory]
    [InlineData("success", 0)]
    [InlineData("partial", 0)]
    [InlineData("empty", 1)]
    [InlineData("forbidden", 3)]
    [InlineData("malformed", 1)]
    public async Task EnergyReturnsOneDocumentWithStableExits(string mode, int expected)
    {
        var result = await Run(
            "energy --date 2026-12-09 --resolution hourly --device synthetic",
            (r, _) =>
                mode == "malformed"
                    ? Task.FromResult(FakeHttp.Json("not json"))
                    : VerifiedReadTests.Bulk(
                        r,
                        p =>
                            VerifiedReadTests.Recording(p, _ => new
                            {
                                c = mode == "empty" ? 0 : 1,
                                y = 0.125m,
                            }),
                        p =>
                            mode == "forbidden"
                            || mode == "partial" && p.Contains("eheater", StringComparison.Ordinal)
                                ? 403
                                : 200
                    )
        );
        Assert.Equal(expected, result.Code);
        Assert.True(result.Json.TryGetProperty("data", out _));
        Assert.Equal(
            mode is "success" or "empty",
            result.Json.GetProperty("meta").GetProperty("resourcesComplete").GetBoolean()
        );
        Assert.Equal(expected != 0, result.Json.TryGetProperty("error", out _));
    }

    [Fact]
    public async Task MissingBucketsEmitExplicitNullAndPreserveRawPlaceholder()
    {
        var result = await Run(
            "energy --date 2026-12-09 --resolution hourly --device synthetic",
            (r, _) => VerifiedReadTests.Bulk(r, _ => Fixtures.Json("recording-hourly"))
        );
        var bucket = result
            .Json.GetProperty("data")
            .GetProperty("series")[0]
            .GetProperty("buckets")[1];
        Assert.Equal(JsonValueKind.Null, bucket.GetProperty("value").ValueKind);
        Assert.Equal(1, bucket.GetProperty("raw").GetProperty("y").GetInt32());
        Assert.Equal(0, bucket.GetProperty("rawSampleCount").GetInt32());
    }

    [Theory]
    [InlineData("", "environment")]
    [InlineData(" --timezone America/New_York", "option")]
    public async Task RelativeTimezoneUsesExplicitOptionBeforeEnvironment(
        string option,
        string source
    )
    {
        var result = await Run(
            "energy --date today --resolution hourly --device synthetic" + option,
            (r, _) => VerifiedReadTests.Bulk(r, p => VerifiedReadTests.Recording(p)),
            "Europe/Stockholm"
        );
        Assert.Equal(0, result.Code);
        var period = result.Json.GetProperty("data").GetProperty("period");
        Assert.Equal(source, period.GetProperty("timezoneSource").GetString());
        Assert.Equal("2026-12-10", period.GetProperty("interval").GetString());
        Assert.Equal(
            source == "option" ? "America/New_York" : "Europe/Stockholm",
            period.GetProperty("timezone").GetString()
        );
    }

    [Fact]
    public async Task EmptyCircuitCollectionsAreSuccessfulDiscovery()
    {
        var result = await Run("circuits --device synthetic", (r, _) =>
            VerifiedReadTests.Bulk(r, _ => new { references = Array.Empty<object>() })
        );
        Assert.Equal(0, result.Code);
        Assert.Equal(0, result.Json.GetProperty("data").GetProperty("circuits").GetArrayLength());
    }

    [Fact]
    public async Task HumanDetailsDoNotChangeRequestsAndMarkupIsLiteral()
    {
        var paths = new List<string>();
        var handler = new FakeHttp(
            async (request, _) =>
            {
                paths.Add(await request.Content!.ReadAsStringAsync());
                return await VerifiedReadTests.Bulk(request, p => VerifiedReadTests.Recording(p));
            }
        );
        using var http = new HttpClient(handler);
        using var stdout = new StringWriter();
        var code = await CliApplication.RunAsync(
            [
                "energy",
                "--date",
                "2026-12-09",
                "--resolution",
                "hourly",
                "--details",
                "--device",
                "[red]synthetic[/]",
            ],
            http,
            "unused",
            n => n == "HOMECOM_ACCESS_TOKEN" ? "synthetic-token" : null,
            TextReader.Null,
            stdout,
            TextWriter.Null,
            false,
            new TestClock(DateTimeOffset.Parse("2026-12-10T12:00:00Z")),
            default
        );
        Assert.Equal(0, code);
        Assert.Single(paths);
        Assert.Contains("Bucket", stdout.ToString());
        Assert.Contains("not guaranteed complete", stdout.ToString());
    }

    private static async Task<(int Code, JsonElement Json)> Run(
        string args,
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send,
        string? configuredZone = null
    )
    {
        using var http = new HttpClient(new FakeHttp(send));
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var code = await CliApplication.RunAsync(
            args.Split(' ').Append("--json").ToArray(),
            http,
            "unused",
            n =>
                n switch
                {
                    "HOMECOM_ACCESS_TOKEN" => "synthetic-token",
                    "HOMECOM_TIME_ZONE" => configuredZone,
                    _ => null,
                },
            TextReader.Null,
            stdout,
            stderr,
            false,
            new TestClock(DateTimeOffset.Parse("2026-12-10T12:00:00Z")),
            default
        );
        Assert.DoesNotContain('\u001b', stdout.ToString());
        using var document = JsonDocument.Parse(stdout.ToString());
        return (code, document.RootElement.Clone());
    }
}
