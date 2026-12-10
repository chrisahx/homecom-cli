using System.Text.Json;
using HomeCom.Core;

namespace HomeCom.Tests.Core;

public sealed class ReadBoundaryTests
{
    public static IEnumerable<object[]> EnergyCombinations() =>
        from domain in new[] { "all", "total", "heating", "hot-water" }
        from selector in new[] { "auto", "hourly", "daily", "month", "year", "lifetime" }
        select new object[] { domain, selector };

    [Theory]
    [MemberData(nameof(EnergyCombinations))]
    public async Task EveryPeriodDomainAndResolutionIsBounded(string domain, string selector)
    {
        var requested = new List<string>();
        var handler = new FakeHttp((r, _) => VerifiedReadTests.Bulk(r, p =>
                {
                    requested.Add(p);
                    return selector == "lifetime"
                        ? new
                        {
                            unit = "kWh",
                            values = new
                            {
                                compressor = 10.25m,
                                eheater = 0m,
                                outputProduced = 40m,
                            },
                        }
                        : VerifiedReadTests.Recording(p);
                }));
        using var http = new HttpClient(handler);
        var period = selector switch
        {
            "month" => EnergyPeriod.Create(month: "2024-02"),
            "year" => EnergyPeriod.Create(year: "2025"),
            "lifetime" => EnergyPeriod.Create(lifetime: true),
            _ => EnergyPeriod.Create(date: "2024-02-29", resolution: selector),
        };
        var result = await new HomeComClient(http, new TestTokens()).ReadEnergyAsync(
            "synthetic",
            period,
            domain
        );
        Assert.True(result.HasUsableData);
        Assert.Equal(1, handler.Calls);
        Assert.Equal(
            domain == "all"
                ? selector == "lifetime"
                    ? 3
                    : 9
                : selector == "lifetime"
                    ? 1
                    : 3,
            requested.Count
        );
        Assert.Equal(domain == "all" ? 9 : 3, result.Summaries.Count);
        if (selector == "daily")
            Assert.All(requested, p => Assert.EndsWith("?interval=2024-02", p));
        if (selector == "lifetime")
        {
            Assert.Empty(result.Series);
            Assert.All(result.Summaries, s =>
                Assert.Contains("reset history unknown", s.SourceResolution)
            );
        }
    }

    [Fact]
    public async Task SyntheticPartialFixturePreservesOwnedUnknownFields()
    {
        using var http = new HttpClient(
            new FakeHttp((_, _) => Task.FromResult(FakeHttp.Json(Fixtures.Read("bulk-partial"))))
        );
        var result = await new HomeComClient(http, new TestTokens()).ReadBulkAsync(
            "synthetic",
            ["/heatingCircuits", "/heatSources/systemPressure", "/system/info"]
        );
        Assert.Equal("not_found", result.Resources[1].Outcome);
        Assert.True(result.Resources[2].Payload!.Value.GetProperty("syntheticExtra").GetBoolean());
        Assert.Equal("refEnum", result.Resources[0].Payload!.Value.GetProperty("type").GetString());
    }

    [Theory]
    [InlineData("wrong-gateway", "/a")]
    [InlineData("synthetic", "/unexpected")]
    public async Task UnexpectedGatewayOrPathCannotBeConsumed(string gateway, string path)
    {
        var response = JsonSerializer.Serialize(
            new[]
            {
                new
                {
                    gatewayId = gateway,
                    resourcePaths = new[]
                    {
                        new
                        {
                            resourcePath = path,
                            serverStatus = 200,
                            gatewayResponse = new { status = 200, payload = new { value = 99 } },
                        },
                    },
                },
            }
        );
        using var http = new HttpClient(
            new FakeHttp((_, _) => Task.FromResult(FakeHttp.Json(response)))
        );
        var result = await new HomeComClient(http, new TestTokens()).ReadBulkAsync(
            "synthetic",
            ["/a"]
        );
        Assert.Equal("unexpected_response", result.Resources[0].Outcome);
        Assert.Null(result.Resources[0].Payload);
    }

    [Fact]
    public async Task LifetimeArrayCountersUseMetricKeysNotArrayOrder()
    {
        using var http = new HttpClient(
            new FakeHttp((r, _) => VerifiedReadTests.Bulk(r, _ => Fixtures.Json("lifetime")))
        );
        var result = await new HomeComClient(http, new TestTokens()).ReadEnergyAsync(
            "synthetic",
            EnergyPeriod.Create(lifetime: true),
            "total"
        );
        Assert.Equal(
            10.25m,
            result.Summaries.Single(s => s.Metric == "compressor").ObservedSubtotal
        );
        Assert.Equal(0m, result.Summaries.Single(s => s.Metric == "eheater").ObservedSubtotal);
        Assert.Empty(result.RecordedInput);
    }

    [Theory]
    [InlineData("unitOfMeasure", "W")]
    [InlineData("interval", "2026-12-08")]
    [InlineData("sampleRate", "P1D")]
    public async Task IncompatibleRecordingHeadersCannotBeSummarized(string field, string bad)
    {
        var payload = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(
            Fixtures.Read("recording-hourly")
        )!;
        payload[field] = JsonSerializer.SerializeToElement(bad);
        using var http = new HttpClient(
            new FakeHttp((r, _) => VerifiedReadTests.Bulk(r, _ => payload))
        );
        var result = await new HomeComClient(http, new TestTokens()).ReadEnergyAsync(
            "synthetic",
            EnergyPeriod.Create(date: "2026-12-09", resolution: "hourly")
        );
        Assert.False(result.HasUsableData);
        Assert.All(result.Series, s => Assert.Equal("invalid_recording", s.Outcome));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"c\":\"1\",\"y\":0}")]
    [InlineData("{\"c\":1.5,\"y\":0}")]
    [InlineData("{\"c\":1,\"y\":\"0\"}")]
    [InlineData("{\"c\":-1,\"y\":1}")]
    [InlineData("{\"c\":null,\"y\":1}")]
    public async Task InvalidBucketsAreUnavailable(string raw)
    {
        using var doc = JsonDocument.Parse(raw);
        using var http = new HttpClient(
            new FakeHttp(
                (r, _) =>
                    VerifiedReadTests.Bulk(r, p =>
                        VerifiedReadTests.Recording(p, _ => doc.RootElement)
                    )
            )
        );
        var result = await new HomeComClient(http, new TestTokens()).ReadEnergyAsync(
            "synthetic",
            EnergyPeriod.Create(date: "2026-12-09", resolution: "hourly"),
            "total"
        );
        Assert.False(result.HasUsableData);
        Assert.All(result.Series, s =>
        {
            Assert.Equal(24, s.InvalidSlots);
            Assert.Null(s.ObservedSubtotal);
        });
    }

    [Fact]
    public async Task StatusUsesAllDiscoveredIdsAndSplitsBatches()
    {
        var requested = new List<string>();
        var handler = new FakeHttp((r, _) => VerifiedReadTests.Bulk(r, p =>
                {
                    requested.Add(p);
                    if (p == "/heatingCircuits")
                        return new { references = Array.Empty<object>() };
                    if (p == "/dhwCircuits")
                        return new
                        {
                            references = Enumerable
                                .Range(0, 16)
                                .Select(i => new { id = $"/dhwCircuits/tank{i}" })
                                .ToArray(),
                        };
                    return new { value = 5, unitOfMeasure = "C" };
                }));
        using var http = new HttpClient(handler);
        var result = await new HomeComClient(http, new TestTokens()).ReadStatusAsync("synthetic");
        Assert.Equal(16, result.Discovery.Circuits.Count);
        Assert.Equal(74, result.Snapshot.Resources.Count);
        Assert.Equal(4, handler.Calls);
        Assert.Contains("/dhwCircuits/tank15/actualTemp", requested);
        Assert.DoesNotContain(requested, p =>
            p.Contains("hc1", StringComparison.Ordinal)
            || p.Contains("dhw1", StringComparison.Ordinal)
        );
    }

    [Fact]
    public async Task CircuitLimitStopsBeforeReadingSnapshot()
    {
        var handler = new FakeHttp(
            (r, _) =>
                VerifiedReadTests.Bulk(r, p => new
                {
                    references = Enumerable
                        .Range(0, 17)
                        .Select(i => new { id = $"{p}/c{i}" })
                        .ToArray(),
                })
        );
        using var http = new HttpClient(handler);
        var result = await new HomeComClient(http, new TestTokens()).ReadStatusAsync("synthetic");
        Assert.Equal(1, handler.Calls);
        Assert.Empty(result.Snapshot.Resources);
        Assert.All(result.Discovery.Resources, r => Assert.Equal("limit_exceeded", r.Outcome));
    }

    [Fact]
    public async Task BulkLimitAndStrictQueryBoundaryAreValidatedBeforeNetwork()
    {
        var handler = new FakeHttp((_, _) => throw new Exception("No network allowed"));
        using var http = new HttpClient(handler);
        var client = new HomeComClient(http, new TestTokens());
        await Assert.ThrowsAsync<ArgumentException>(() =>
            client.ReadBulkAsync("synthetic", Enumerable.Range(0, 129).Select(i => $"/r{i}"))
        );
        await Assert.ThrowsAsync<ArgumentException>(async () =>
            await client.ReadBulkAsync("synthetic", ["/a?interval=2026"])
        );
        await Assert.ThrowsAsync<ArgumentException>(() =>
            client.ReadBulkAsync("synthetic", ["/a", "/a"])
        );
        Assert.Equal(0, handler.Calls);
    }

    [Fact]
    public async Task CancellationMarksEveryUncompletedPathAndRetainsEarlierResults()
    {
        using var cancel = new CancellationTokenSource();
        var calls = 0;
        var handler = new FakeHttp(
            (r, ct) =>
            {
                if (++calls == 1)
                    return VerifiedReadTests.Bulk(r, _ => new { value = 1 });
                cancel.Cancel();
                ct.ThrowIfCancellationRequested();
                throw new Exception();
            }
        );
        using var http = new HttpClient(handler);
        var result = await new HomeComClient(http, new TestTokens()).ReadBulkAsync(
            "synthetic",
            Enumerable.Range(0, 65).Select(i => $"/r{i}"),
            cancel.Token
        );
        Assert.Equal(65, result.Resources.Count);
        Assert.All(result.Resources.Take(30), r => Assert.Equal("success", r.Outcome));
        Assert.All(result.Resources.Skip(30), r => Assert.Equal("cancelled", r.Outcome));
        Assert.Equal(2, handler.Calls);
    }

    [Theory]
    [InlineData("Europe/Stockholm")]
    [InlineData("America/New_York")]
    [InlineData("Etc/UTC")]
    public void IanaZonesResolveUsingPlatformMapping(string zone)
    {
        var period = EnergyPeriod.Create(
            date: "today",
            timezone: zone,
            timeProvider: new TestClock(DateTimeOffset.Parse("2026-03-29T23:30:00Z"))
        );
        Assert.Equal(zone, period.Timezone);
        Assert.Equal("option", period.TimezoneSource);
    }
}
