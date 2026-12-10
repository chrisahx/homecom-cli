using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using HomeCom.Core;

namespace HomeCom.Tests.Core;

public sealed class VerifiedReadTests
{
    internal static async Task<HttpResponseMessage> Bulk(
        HttpRequestMessage request,
        Func<string, object?> payload,
        Func<string, int>? server = null,
        Func<string, int>? gateway = null
    )
    {
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.EndsWith("/api/v1/bulk", request.RequestUri!.AbsolutePath);
        using var doc = JsonDocument.Parse(await request.Content!.ReadAsStringAsync());
        var group = doc.RootElement[0];
        var paths = group
            .GetProperty("resourcePaths")
            .EnumerateArray()
            .Select(p => p.GetString()!)
            .ToArray();
        Assert.InRange(paths.Length, 1, 30);
        Assert.All(paths, p => Assert.False(p.StartsWith("/resource/", StringComparison.Ordinal)));
        return FakeHttp.Json(
            JsonSerializer.Serialize(
                new[]
                {
                    new
                    {
                        gatewayId = group.GetProperty("gatewayId").GetString(),
                        resourcePaths = paths
                            .Reverse()
                            .Select(p => new
                            {
                                resourcePath = p,
                                serverStatus = server?.Invoke(p) ?? 200,
                                gatewayResponse = new
                                {
                                    status = gateway?.Invoke(p) ?? 200,
                                    payload = payload(p),
                                },
                            }),
                    },
                }
            )
        );
    }

    internal static object Recording(string path, Func<int, object>? bucket = null, int hours = 24)
    {
        var interval = path.Split("?interval=")[1];
        var count =
            interval.Length == 4 ? 12
            : interval.Length == 7
                ? DateTime.DaysInMonth(int.Parse(interval[..4]), int.Parse(interval[5..]))
            : hours;
        return new
        {
            interval,
            unitOfMeasure = "kWh",
            sampleRate = interval.Length == 4 ? "P31D"
            : interval.Length == 7 ? "P1D"
            : "P1H",
            recordingType = "actual",
            recording = Enumerable
                .Range(0, count)
                .Select(i => bucket?.Invoke(i) ?? new { c = 1, y = 0.125m })
                .ToArray(),
        };
    }

    [Fact]
    public async Task SplitsBatchesAndRestoresRequestedOrder()
    {
        var handler = new FakeHttp((r, _) => Bulk(r, p => new { id = p, value = 2 }));
        using var http = new HttpClient(handler);
        var paths = Enumerable.Range(0, 65).Select(i => $"/test/r{i}").ToArray();
        var result = await new HomeComClient(http, new TestTokens()).ReadBulkAsync(
            "synthetic-gateway",
            paths
        );
        Assert.Equal(3, handler.Calls);
        Assert.Equal(paths, result.Resources.Select(r => r.ResourcePath));
        Assert.True(result.ResourcesComplete);
    }

    [Theory]
    [InlineData("duplicate_response")]
    [InlineData("missing_response")]
    [InlineData("malformed_response")]
    public async Task AnomaliesAreExplicit(string expected)
    {
        var entries =
            expected == "duplicate_response"
                ? """
                    {"resourcePath":"/a","serverStatus":200,"gatewayResponse":{"status":200,"payload":{}}},
                    {"resourcePath":"/a","serverStatus":200,"gatewayResponse":{"status":200,"payload":{}}}
                    """
            : expected == "malformed_response" ? "null"
            : "";
        using var http = new HttpClient(
            new FakeHttp(
                (_, _) =>
                    Task.FromResult(
                        FakeHttp.Json(
                            "[{\"gatewayId\":\"synthetic\",\"resourcePaths\":[" + entries + "]}]"
                        )
                    )
            )
        );
        var read = await new HomeComClient(http, new TestTokens()).ReadBulkAsync(
            "synthetic",
            ["/a"]
        );
        Assert.Equal(expected, read.Resources[0].Outcome);
    }

    [Fact]
    public async Task ServerCheckedBeforeGatewayAndNullIsNotSuccess()
    {
        using var http = new HttpClient(
            new FakeHttp(
                (r, _) =>
                    Bulk(
                        r,
                        _ => null,
                        p => p == "/forbidden" ? 403 : 200,
                        p => p == "/absent" ? 404 : 200
                    )
            )
        );
        var read = await new HomeComClient(http, new TestTokens()).ReadBulkAsync(
            "synthetic",
            ["/forbidden", "/absent", "/null"]
        );
        Assert.Equal(
            new[] { "permission_denied", "not_found", "no_data" },
            read.Resources.Select(r => r.Outcome)
        );
        Assert.Null(read.Resources[0].GatewayStatus);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EarlierBatchSurvivesFailureOrCancellation(bool cancel)
    {
        var calls = 0;
        var handler = new FakeHttp(
            (r, _) =>
            {
                if (++calls == 1)
                    return Bulk(r, _ => new { value = 1 });
                if (cancel)
                    throw new OperationCanceledException();
                return Task.FromResult(FakeHttp.Json("not json"));
            }
        );
        using var http = new HttpClient(handler);
        var read = await new HomeComClient(http, new TestTokens()).ReadBulkAsync(
            "synthetic",
            Enumerable.Range(0, 62).Select(i => $"/r{i}")
        );
        Assert.Equal(62, read.Resources.Count);
        Assert.All(read.Resources.Take(30), r => Assert.Equal("success", r.Outcome));
        Assert.All(read.Resources.Skip(30), r => Assert.NotEqual("success", r.Outcome));
    }

    [Theory]
    [InlineData(401, 2, 1)]
    [InlineData(403, 1, 0)]
    [InlineData(503, 3, 0)]
    [InlineData(429, 1, 0)]
    public async Task BulkUsesBoundedReplayAndFreshContent(int status, int calls, int renewals)
    {
        var contents = new List<HttpContent>();
        var handler = new FakeHttp(
            (r, _) =>
            {
                Assert.DoesNotContain(r.Content!, contents);
                contents.Add(r.Content!);
                var response = FakeHttp.Json("{}", (HttpStatusCode)status);
                response.Headers.RetryAfter = new RetryConditionHeaderValue(
                    status == 429 ? TimeSpan.FromMinutes(1) : TimeSpan.Zero
                );
                return Task.FromResult(response);
            }
        );
        using var http = new HttpClient(handler);
        var tokens = new TestTokens();
        await new HomeComClient(http, tokens).ReadBulkAsync("synthetic", ["/a"]);
        Assert.Equal(calls, handler.Calls);
        Assert.Equal(renewals, tokens.Renewals);
    }

    [Fact]
    public async Task PlaceholderAndMalformedBucketsAreNeverZero()
    {
        using var http = new HttpClient(
            new FakeHttp((r, _) => Bulk(r, _ => Fixtures.Json("recording-hourly")))
        );
        var result = await new HomeComClient(http, new TestTokens()).ReadEnergyAsync(
            "synthetic",
            EnergyPeriod.Create(date: "2026-12-09", resolution: "hourly"),
            "total"
        );
        var series = result.Series[0];
        Assert.Equal(0.125m, series.ObservedSubtotal);
        Assert.Equal(2, series.PopulatedSlots);
        Assert.Equal(1, series.MissingSlots);
        Assert.Equal(1, series.InvalidSlots);
        Assert.Equal(0m, series.Buckets[2].Value);
        Assert.Null(series.Buckets[1].Value);
        Assert.Equal(0.25m, result.RecordedInput[0].ObservedSubtotal);
        Assert.Equal(3, result.Summaries.Count);
    }

    [Theory]
    [InlineData(23)]
    [InlineData(24)]
    [InlineData(25)]
    public async Task PreservesHourlyOrdinalsWithoutUtcInstants(int hours)
    {
        using var http = new HttpClient(
            new FakeHttp((r, _) => Bulk(r, p => Recording(p, hours: hours)))
        );
        var result = await new HomeComClient(http, new TestTokens()).ReadEnergyAsync(
            "synthetic",
            EnergyPeriod.Create(date: "2026-12-09", resolution: "hourly"),
            "heating"
        );
        Assert.Equal(hours, result.Series[0].Buckets.Count);
        Assert.Equal(Enumerable.Range(0, hours), result.Series[0].Buckets.Select(b => b.Index));
        Assert.Equal("unknown", result.Period.TemporalState);
    }

    [Theory]
    [InlineData("2024-02-29", 28)]
    [InlineData("2025-02-28", 27)]
    public async Task AutoFallbackSelectsOneDailyBucketWithoutDoubleCounting(string date, int index)
    {
        var handler = new FakeHttp(
            (r, _) =>
                Bulk(r, p =>
                    Recording(p, i =>
                        p.Split('=')[1].Length == 10 ? new { c = 0, y = 1 } : new { c = 1, y = i }
                    )
                )
        );
        using var http = new HttpClient(handler);
        var result = await new HomeComClient(http, new TestTokens()).ReadEnergyAsync(
            "synthetic",
            EnergyPeriod.Create(date: date)
        );
        Assert.Equal(2, handler.Calls);
        Assert.Equal(18, result.Series.Count);
        Assert.All(result.Summaries, s =>
        {
            Assert.Equal("daily", s.SourceResolution);
            Assert.Equal(index, s.ObservedSubtotal);
        });
        Assert.All(result.RecordedInput, s => Assert.Equal(index * 2, s.ObservedSubtotal));
    }

    [Theory]
    [InlineData(403)]
    [InlineData(429)]
    public async Task PermissionAndRateLimitNeverTriggerFallback(int status)
    {
        var handler = new FakeHttp((r, _) => Bulk(r, _ => null, _ => status));
        using var http = new HttpClient(handler);
        var result = await new HomeComClient(http, new TestTokens()).ReadEnergyAsync(
            "synthetic",
            EnergyPeriod.Create(date: "2026-12-09")
        );
        Assert.Equal(1, handler.Calls);
        Assert.False(result.HasUsableData);
    }

    [Fact]
    public async Task CurrentPartialDayDoesNotFallbackButEndedDayDoes()
    {
        var clock = new TestClock(DateTimeOffset.Parse("2026-12-10T12:00:00Z"));
        var handler = new FakeHttp(
            (r, _) => Bulk(r, p => Recording(p, i => new { c = i == 0 ? 1 : 0, y = 1 }))
        );
        using var http = new HttpClient(handler);
        var client = new HomeComClient(http, new TestTokens(), clock);
        await client.ReadEnergyAsync(
            "synthetic",
            EnergyPeriod.Create(date: "today", timezone: "Europe/Stockholm", timeProvider: clock)
        );
        Assert.Equal(1, handler.Calls);
        await client.ReadEnergyAsync(
            "synthetic",
            EnergyPeriod.Create(
                date: "yesterday",
                timezone: "Europe/Stockholm",
                timeProvider: clock
            )
        );
        Assert.Equal(3, handler.Calls);
    }

    [Theory]
    [InlineData("month", "2024-02", 29)]
    [InlineData("year", "2025", 12)]
    public async Task NativePeriodsPreserveResolution(string kind, string value, int count)
    {
        using var http = new HttpClient(new FakeHttp((r, _) => Bulk(r, p => Recording(p))));
        var period = EnergyPeriod.Create(
            month: kind == "month" ? value : null,
            year: kind == "year" ? value : null
        );
        var result = await new HomeComClient(http, new TestTokens()).ReadEnergyAsync(
            "synthetic",
            period
        );
        Assert.Equal(count, result.Series[0].Buckets.Count);
        Assert.Equal(kind == "month" ? "daily" : "monthly", result.Series[0].SourceResolution);
    }

    [Fact]
    public async Task MismatchedCoverageDisablesRecordedInput()
    {
        using var http = new HttpClient(
            new FakeHttp(
                (r, _) =>
                    Bulk(r, p =>
                        Recording(p, i => new
                        {
                            c = p.Contains("eheater", StringComparison.Ordinal) && i == 0 ? 0 : 1,
                            y = 1,
                        })
                    )
            )
        );
        var result = await new HomeComClient(http, new TestTokens()).ReadEnergyAsync(
            "synthetic",
            EnergyPeriod.Create(date: "2026-12-09", resolution: "hourly")
        );
        Assert.All(result.RecordedInput, r => Assert.Null(r.ObservedSubtotal));
    }

    [Theory]
    [InlineData("https://evil/heatingCircuits/a")]
    [InlineData("/heatingCircuits/../evil")]
    [InlineData("/heatingCircuits/a/b")]
    [InlineData("/dhwCircuits/wrong")]
    public async Task MaliciousCircuitReferencesAreNotFollowed(string reference)
    {
        using var http = new HttpClient(
            new FakeHttp(
                (r, _) =>
                    Bulk(r, p => new
                    {
                        references = p == "/heatingCircuits"
                            ? new[] { new { id = reference } }
                            : [],
                    })
            )
        );
        var discovery = await new HomeComClient(http, new TestTokens()).DiscoverCircuitsAsync(
            "synthetic"
        );
        Assert.Empty(discovery.Circuits);
        Assert.Equal("malformed_circuits", discovery.Resources[0].Outcome);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(16)]
    [InlineData(17)]
    public async Task CircuitDiscoveryDeduplicatesAndEnforcesLimits(int count)
    {
        var handler = new FakeHttp(
            (r, _) =>
                Bulk(r, p =>
                    p == "/heatingCircuits"
                        ? new
                        {
                            references = Enumerable
                                .Range(0, count)
                                .SelectMany(i =>
                                    new[]
                                    {
                                        new { id = $"/heatingCircuits/custom{i}" },
                                        new { id = $"/heatingCircuits/custom{i}" },
                                    }
                                )
                                .ToArray(),
                        }
                        : new { references = Array.Empty<object>() }
                )
        );
        using var http = new HttpClient(handler);
        var discovery = await new HomeComClient(http, new TestTokens()).DiscoverCircuitsAsync(
            "synthetic"
        );
        if (count > 16)
            Assert.All(discovery.Resources, r => Assert.Equal("limit_exceeded", r.Outcome));
        else
        {
            Assert.Equal(count, discovery.Circuits.Count);
            Assert.True(discovery.HasUsableData);
        }
    }

    [Fact]
    public void StrictPeriodValidationAndMidnightCalendarResolution()
    {
        Assert.Throws<ArgumentException>(() => EnergyPeriod.Create());
        Assert.Throws<ArgumentException>(() => EnergyPeriod.Create(date: "2025-02-29"));
        Assert.Throws<ArgumentException>(() => EnergyPeriod.Create(date: "2026-2-01"));
        Assert.Throws<ArgumentException>(() => EnergyPeriod.Create(date: "today"));
        Assert.Throws<ArgumentException>(() =>
            EnergyPeriod.Create(month: "2026-12", resolution: "auto")
        );
        Assert.Throws<ArgumentException>(() =>
            EnergyPeriod.Create(lifetime: true, timezone: "Europe/Stockholm")
        );
        Assert.Throws<ArgumentException>(() =>
            EnergyPeriod.Create(year: "2026", timezone: "unknown/zone")
        );
        Assert.Throws<ArgumentException>(() =>
            EnergyPeriod.Create(date: "2026-12-09", year: "2026")
        );
        var clock = new TestClock(DateTimeOffset.Parse("2026-12-09T23:30:00Z"));
        var period = EnergyPeriod.Create(
            date: "yesterday",
            timezone: "Europe/Stockholm",
            timeProvider: clock
        );
        Assert.Equal("2026-12-09", period.Interval);
        Assert.Equal("ended", period.TemporalState);
        Assert.False(period.DeviceTimezoneVerified);
    }
}
