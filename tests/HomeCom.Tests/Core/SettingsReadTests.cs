using System.Net;
using System.Text.Json;
using HomeCom.Core;

namespace HomeCom.Tests.Core;

public sealed class SettingsReadTests
{
    private sealed class RejectTokens : IHomeComTokenProvider
    {
        public ValueTask<string> GetAccessTokenAsync(CancellationToken ct) =>
            throw new Exception("No token access");

        public ValueTask<string> RenewAccessTokenAsync(string token, CancellationToken ct) =>
            throw new Exception("No token access");
    }

    internal static object Payload(string path)
    {
        if (path is "/heatingCircuits" or "/dhwCircuits")
            return new
            {
                references = new[]
                {
                    new { id = path + (path == "/heatingCircuits" ? "/zone7" : "/water9") },
                },
            };
        if (path.EndsWith("/temperatureLevels", StringComparison.Ordinal))
            return new { references = new[] { path + "/custom", path + "/off", path + "/custom" } };
        if (path.EndsWith("/switchPrograms", StringComparison.Ordinal))
            return new
            {
                references = new[] { path + "/custom", path + "/inactive", path + "/namecustom" },
            };
        if (path.EndsWith("/switchPrograms/custom", StringComparison.Ordinal))
            return new
            {
                switchPoints = new[]
                {
                    new
                    {
                        dayOfWeek = "unknown-day",
                        time = "06:15",
                        setpoint = "unfamiliar-level",
                    },
                    new
                    {
                        dayOfWeek = "Mo",
                        time = "09:00",
                        setpoint = "off",
                    },
                },
                maxNbOfSwitchPoints = 42,
                raster = 15,
            };
        var key = path.Split('/')[^1];
        if (key == "activeSwitchProgram")
            return new { value = "custom", allowedValues = new[] { "custom", "inactive" } };
        if (
            key
            is "currentRoomSetpoint"
                or "manualRoomSetpoint"
                or "currentSetpoint"
                or "singleChargeSetpoint"
                or "maxFlowTemp"
                or "suWiThreshold"
                or "custom"
                or "off"
                or "chargeDuration"
        )
            return new
            {
                value = key == "off" ? 0m : 12.34567890123456789m,
                unitOfMeasure = key == "chargeDuration" ? "mins" : "C",
                minValue = 0,
                maxValue = 100,
                stepSize = 0.1m,
                state = "provider-state",
                writeable = 1,
                unknown = "preserved",
            };
        return new
        {
            value = key == "operationMode" ? "manual" : "wdcsimplified",
            allowedValues = new[] { "unfamiliar" },
        };
    }

    internal static async Task<(HomeComSettings Result, List<string> Paths)> Read(
        SettingsReadOptions? options = null,
        Func<string, object?>? payload = null,
        Func<string, int>? server = null
    )
    {
        var paths = new List<string>();
        using var http = new HttpClient(
            new FakeHttp(
                async (request, _) =>
                {
                    using var doc = JsonDocument.Parse(await request.Content!.ReadAsStringAsync());
                    paths.AddRange(
                        doc.RootElement[0]
                            .GetProperty("resourcePaths")
                            .EnumerateArray()
                            .Select(p => p.GetString()!)
                    );
                    return await VerifiedReadTests.Bulk(request, payload ?? Payload, server);
                }
            )
        );
        var now = DateTimeOffset.Parse("2026-01-02T03:04:05Z");
        var result = await new HomeComClient(
            http,
            new TestTokens(),
            new TestClock(now)
        ).ReadSettingsAsync("synthetic", options);
        Assert.Equal(now, result.ObservationStartedAt);
        Assert.Equal(now, result.ObservedAt);
        Assert.Equal(paths.Count, paths.Distinct().Count());
        return (result, paths);
    }

    [Theory]
    [InlineData("all", false, 2)]
    [InlineData("all", true, 2)]
    [InlineData("heating", false, 1)]
    [InlineData("heating", true, 1)]
    [InlineData("hot-water", false, 1)]
    [InlineData("heat-source", false, 0)]
    public async Task ScopeAndExactDefaultPaths(string section, bool schedules, int circuits)
    {
        var (result, paths) = await Read(new(section, schedules));
        Assert.Equal(circuits, result.Discovery.Circuits.Count);
        Assert.True(result.HasUsableSettings);
        Assert.True(result.ResourcesComplete);
        Assert.True(result.InterpretationComplete);
        Assert.Equal(schedules, result.SchedulesIncluded);
        Assert.DoesNotContain(paths, p =>
            p.Contains("info", StringComparison.OrdinalIgnoreCase)
            || p.Contains("name", StringComparison.OrdinalIgnoreCase)
            || p.Contains("heatCurve", StringComparison.Ordinal)
            || p.Contains("actualTemp", StringComparison.Ordinal)
        );
        if (!schedules)
            Assert.DoesNotContain(paths, p =>
                p.Contains("switchPrograms", StringComparison.Ordinal)
            );
        if (section == "heat-source")
            Assert.Equal(
                new[] { "/heatSources/additionalHeater/operationMode", "/heatSources/standbyMode" },
                paths
            );
        if (section == "heating")
        {
            var suffixes = new[]
            {
                "controlType",
                "heatingType",
                "currentRoomSetpoint",
                "manualRoomSetpoint",
                "operationMode",
                "currentSuWiMode",
                "suWiSwitchMode",
                "suWiThreshold",
                "maxFlowTemp",
                "activeSwitchProgram",
                "switchProgramMode",
                "temperatureLevels",
                "temperatureLevels/custom",
                "temperatureLevels/off",
            };
            var expected = new[] { "/heatingCircuits" }.Concat(
                suffixes.Select(s => "/heatingCircuits/zone7/" + s)
            );
            if (schedules)
                expected = expected.Concat(
                    new[]
                    {
                        "/heatingCircuits/zone7/switchPrograms",
                        "/heatingCircuits/zone7/switchPrograms/custom",
                    }
                );
            Assert.Equal(expected.Order(), paths.Order());
        }
        Assert.All(result.Notices, n =>
        {
            Assert.False(n.ObservedNow);
            Assert.Contains("Not requested in this invocation", n.Message);
            Assert.Contains("prior survey", n.EvidenceSource);
        });
    }

    [Theory]
    [InlineData("unknown", false)]
    [InlineData("hot-water", true)]
    [InlineData("heat-source", true)]
    public async Task InvalidOptionsFailBeforeTokenAccess(string section, bool schedules)
    {
        using var http = new HttpClient(new FakeHttp((_, _) => throw new Exception("No requests")));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            new HomeComClient(http, new RejectTokens()).ReadSettingsAsync(
                "synthetic",
                new(section, schedules)
            )
        );
    }

    [Fact]
    public async Task ScalarsPreservePrecisionMetadataAndRoles()
    {
        var (result, _) = await Read();
        var target = Assert.Single(result.Settings, s => s.Key == "currentRoomSetpoint");
        Assert.Equal(12.34567890123456789m, target.Value!.Value.GetDecimal());
        Assert.Equal("target", target.Role);
        Assert.Equal(5, target.Constraints.Count);
        Assert.Equal(
            "preserved",
            target.Resource.Payload!.Value.GetProperty("unknown").GetString()
        );
        Assert.Equal("limit", Assert.Single(result.Settings, s => s.Key == "maxFlowTemp").Role);
        Assert.All(result.Settings.Where(s => s.Key == "temperatureLevels/off"), s =>
        {
            Assert.Equal("preset", s.Role);
            Assert.Equal(0, s.Value!.Value.GetDecimal());
        });
        Assert.Equal(
            "wdcsimplified",
            Assert.Single(result.Settings, s => s.Key == "controlType").Value!.Value.GetString()
        );
    }

    [Theory]
    [InlineData("null", "unavailable")]
    [InlineData("\"12\"", "invalid_value")]
    [InlineData("{}", "invalid_value")]
    [InlineData("0", "usable")]
    public async Task NullAndMalformedNeverBecomeZero(string value, string expected)
    {
        var (result, _) = await Read(new("heating"), p =>
            p.EndsWith("/manualRoomSetpoint", StringComparison.Ordinal)
                ? JsonSerializer.Deserialize<JsonElement>(
                    "{\"value\":" + value + ",\"unitOfMeasure\":\"C\"}"
                )
                : Payload(p)
        );
        var reading = Assert.Single(result.Settings, s => s.Key == "manualRoomSetpoint");
        Assert.Equal(expected, reading.Interpretation);
        Assert.Empty(reading.Constraints);
        Assert.Equal(expected == "usable", reading.Value.HasValue);
    }

    [Fact]
    public async Task WrongUnitsStayInspectableAndDhwTargetIsIndependent()
    {
        var (result, _) = await Read(payload: p =>
            p.EndsWith("/currentSetpoint", StringComparison.Ordinal)
                ? new { value = 44, unitOfMeasure = "C" }
            : p.EndsWith("/maxFlowTemp", StringComparison.Ordinal)
                ? new { value = 7, unitOfMeasure = "F" }
            : Payload(p)
        );
        Assert.Equal(
            "unexpected_unit",
            Assert.Single(result.Settings, s => s.Key == "maxFlowTemp").Interpretation
        );
        Assert.Equal(
            44,
            Assert.Single(result.Settings, s => s.Key == "currentSetpoint").Value!.Value.GetInt32()
        );
        Assert.False(result.InterpretationComplete);
        Assert.True(result.ResourcesComplete);
    }

    [Theory]
    [InlineData("https://example.test/x")]
    [InlineData("/heatingCircuits/zone7/temperatureLevels/%63ustom")]
    [InlineData("/heatingCircuits/zone7/temperatureLevels/../x")]
    [InlineData("/heatingCircuits/zone7/temperatureLevels/custom?q=1")]
    [InlineData("/dhwCircuits/water9/temperatureLevels/custom")]
    [InlineData("/heatingCircuits/other/temperatureLevels/custom")]
    [InlineData("/heatingCircuits/zone7/temperatureLevels/custom/nested")]
    [InlineData("/heatingCircuits/zone7/temperatureLevels/name")]
    public async Task MalformedPresetReferencesStopBeforeLeafPhase(string reference)
    {
        var (result, paths) = await Read(new("heating"), p =>
            p.EndsWith("/temperatureLevels", StringComparison.Ordinal)
                ? new { references = new[] { reference } }
                : Payload(p)
        );
        Assert.True(result.ExecutionFailed);
        Assert.DoesNotContain(paths, p =>
            p.Contains("/temperatureLevels/", StringComparison.Ordinal)
        );
        Assert.True(result.HasUsableSettings);
        Assert.Contains(result.Notices, n => n.Code == "invalid_references");
    }

    [Fact]
    public async Task OnlyAdvertisedSelectedProgramAndNoNamesAreFetched()
    {
        var (result, paths) = await Read(new("heating", true));
        var schedule = Assert.Single(result.SelectedPrograms);
        Assert.Equal("custom", schedule.ProgramId);
        Assert.Equal("manual", schedule.OperationMode!.Value.GetString());
        Assert.Equal("valid", schedule.Outcome);
        Assert.Equal(
            new[] { "06:15", "09:00" },
            schedule.SwitchPoints.Select(p => p.GetProperty("time").GetString())
        );
        Assert.Equal(15, schedule.Resource!.Payload!.Value.GetProperty("raster").GetInt32());
        Assert.DoesNotContain(paths, p =>
            p.EndsWith("/inactive", StringComparison.Ordinal)
            || p.Contains("name", StringComparison.Ordinal)
        );
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("invalid")]
    [InlineData("not-advertised")]
    [InlineData("names")]
    [InlineData("forbidden-collection")]
    public async Task SelectionProblemsNeverGuessAProgram(string mode)
    {
        var (result, paths) = await Read(
            new("heating", true),
            p =>
                p.EndsWith("/activeSwitchProgram", StringComparison.Ordinal)
                    ? mode == "missing"
                        ? new { missing = true }
                        : new
                        {
                            value = mode == "invalid" ? "../A"
                            : mode == "names" ? "namecustom"
                            : "not-advertised",
                        }
                    : Payload(p),
            p =>
                mode == "forbidden-collection"
                && p.EndsWith("/switchPrograms", StringComparison.Ordinal)
                    ? 403
                    : 200
        );
        Assert.DoesNotContain(paths, p => p.Contains("/switchPrograms/", StringComparison.Ordinal));
        Assert.NotEqual("valid", Assert.Single(result.SelectedPrograms).Outcome);
        Assert.True(result.HasUsableSettings);
    }

    [Theory]
    [InlineData(0, "valid")]
    [InlineData(256, "valid")]
    [InlineData(257, "limit_exceeded")]
    [InlineData(-1, "invalid_definition")]
    public async Task ScheduleBoundsAndMalformedDefinitions(int count, string outcome)
    {
        var (result, _) = await Read(new("heating", true), p => p.EndsWith(
                "/switchPrograms/custom",
                StringComparison.Ordinal
            )
                ? count < 0
                    ? new { switchPoints = new object[] { new { bad = true } } }
                    : new
                    {
                        switchPoints = Enumerable
                            .Range(0, count)
                            .Select(_ => new
                            {
                                dayOfWeek = "Mo",
                                time = "12:00",
                                setpoint = "unknown",
                            })
                            .ToArray(),
                    }
                : Payload(p));
        Assert.Equal(outcome, Assert.Single(result.SelectedPrograms).Outcome);
        Assert.Equal(count > 256, result.ExecutionFailed);
        if (count > 256)
        {
            Assert.Empty(result.SelectedPrograms[0].SwitchPoints);
            Assert.Equal(
                count,
                result
                    .SelectedPrograms[0]
                    .Resource!.Payload!.Value.GetProperty("switchPoints")
                    .GetArrayLength()
            );
        }
    }

    [Theory]
    [InlineData(8, false)]
    [InlineData(9, true)]
    public async Task PresetBoundAfterDeduplication(int count, bool failed)
    {
        var (result, paths) = await Read(new("heating"), p => p.EndsWith(
                "/temperatureLevels",
                StringComparison.Ordinal
            )
                ? new
                {
                    references = Enumerable
                        .Range(0, count)
                        .SelectMany(i => new[] { p + "/p" + i, p + "/p" + i })
                        .ToArray(),
                }
            : p.Contains("/temperatureLevels/", StringComparison.Ordinal)
                ? new { value = 0, unitOfMeasure = "C" }
            : Payload(p));
        Assert.Equal(failed, result.ExecutionFailed);
        Assert.Equal(
            failed ? 0 : count,
            paths.Count(p => p.Contains("/temperatureLevels/", StringComparison.Ordinal))
        );
    }

    [Theory]
    [InlineData(16, 0, false)]
    [InlineData(17, 0, true)]
    [InlineData(9, 0, false)]
    [InlineData(9, 3, false)]
    public async Task DiscoveryAndCrossPhaseBounds(int circuits, int presets, bool failure)
    {
        // DHW: 1 discovery + 9 fixed resources/circuit + actual final children.
        var (result, paths) = await Read(new("hot-water"), p => p == "/dhwCircuits"
                ? new
                {
                    references = Enumerable
                        .Range(0, circuits)
                        .Select(i => p + "/water" + i)
                        .ToArray(),
                }
            : p.EndsWith("/temperatureLevels", StringComparison.Ordinal)
                ? new
                {
                    references = Enumerable.Range(0, presets).Select(i => p + "/p" + i).ToArray(),
                }
            : Payload(p));
        // 16 fits discovery, but its fixed stage exceeds 128.
        Assert.Equal(failure || circuits == 16, result.ExecutionFailed);
        Assert.True(paths.Count <= 128);
        if (circuits >= 16)
            Assert.Single(paths);
        if (presets > 0)
        {
            // 1 + 81 + 27 = 109 actually fits: no theoretical reservation.
            Assert.Equal(109, paths.Count);
        }
    }

    [Theory]
    [InlineData(7, 128, false)]
    [InlineData(8, 121, true)]
    public async Task ExactInvocationBoundary(int presetCircuits, int requested, bool failed)
    {
        var (result, paths) = await Read(new("heating"), p => p == "/heatingCircuits"
                ? new
                {
                    references = Enumerable.Range(0, 10).Select(i => p + "/zone" + i).ToArray(),
                }
            : p.EndsWith("/temperatureLevels", StringComparison.Ordinal)
                ? new
                {
                    references = int.Parse(p.Split('/')[2][4..]) < presetCircuits
                        ? new[] { p + "/custom" }
                        : Array.Empty<string>(),
                }
            : Payload(p));
        Assert.Equal(failed, result.ExecutionFailed);
        Assert.Equal(requested, paths.Count);
        Assert.True(result.HasUsableSettings);
    }

    [Fact]
    public async Task PreCancelledInvocationDoesNotAccessTokensOrNetwork()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        using var http = new HttpClient(new FakeHttp((_, _) => throw new Exception("No network")));
        var result = await new HomeComClient(http, new RejectTokens()).ReadSettingsAsync(
            "synthetic",
            new("heat-source"),
            cts.Token
        );
        Assert.True(result.ExecutionFailed);
        Assert.False(result.ResourcesComplete);
        Assert.Contains(result.Notices, n => n.Code == "cancelled");
        Assert.Empty(result.Resources);
    }

    [Fact]
    public async Task ObservationWindowUsesInjectedClockAcrossStages()
    {
        var clock = new TestClock(DateTimeOffset.Parse("2026-01-02T03:04:05Z"));
        var start = clock.Now;
        using var http = new HttpClient(
            new FakeHttp(
                (request, _) =>
                {
                    clock.Now += TimeSpan.FromSeconds(1);
                    return VerifiedReadTests.Bulk(request, Payload);
                }
            )
        );
        var result = await new HomeComClient(http, new TestTokens(), clock).ReadSettingsAsync(
            "synthetic",
            new("heating")
        );
        Assert.Equal(start, result.ObservationStartedAt);
        Assert.Equal(start.AddSeconds(3), result.ObservedAt);
    }

    [Theory]
    [InlineData(403)]
    [InlineData(404)]
    public async Task UnreadablePresetCollectionsNeverGuessChildren(int status)
    {
        var (result, paths) = await Read(new("heating"), server: p =>
            p.EndsWith("/temperatureLevels", StringComparison.Ordinal) ? status : 200
        );
        Assert.True(result.HasUsableSettings);
        Assert.False(result.ResourcesComplete);
        Assert.DoesNotContain(paths, p =>
            p.Contains("/temperatureLevels/", StringComparison.Ordinal)
        );
        Assert.Contains(result.Notices, n => n.Code == "collection_unavailable");
    }

    [Fact]
    public async Task TotalLimitRetainsFixedObservationsAndDoesNotFetchFinalStage()
    {
        var (result, paths) = await Read(new("hot-water"), p => p == "/dhwCircuits"
                ? new
                {
                    references = Enumerable.Range(0, 10).Select(i => p + "/water" + i).ToArray(),
                }
            : p.EndsWith("/temperatureLevels", StringComparison.Ordinal)
                ? new { references = Enumerable.Range(0, 4).Select(i => p + "/p" + i).ToArray() }
            : Payload(p));
        Assert.True(result.ExecutionFailed);
        Assert.Equal(91, paths.Count);
        Assert.True(result.HasUsableSettings);
        Assert.Contains(result.Notices, n => n.Code == "limit_exceeded");
    }

    [Fact]
    public async Task EmptyCollectionsAndUnselectedFailures()
    {
        var (empty, _) = await Read(new("heating"), _ => new
        {
            references = Array.Empty<string>(),
        });
        Assert.True(empty.EmptySelectedSection);
        Assert.False(empty.HasUsableSettings);
        var (partial, paths) = await Read(server: p => p == "/dhwCircuits" ? 403 : 200);
        Assert.True(partial.HasUsableSettings);
        Assert.False(partial.ResourcesComplete);
        Assert.DoesNotContain(paths, p => p.StartsWith("/dhwCircuits/", StringComparison.Ordinal));
        var (selected, _) = await Read(new("heating"), server: p =>
            p == "/dhwCircuits" ? 403 : 200
        );
        Assert.True(selected.ResourcesComplete);
    }

    [Fact]
    public async Task CollectionsAloneAreNotUsableSettings()
    {
        var (result, _) = await Read(
            new("heating"),
            p =>
                p.EndsWith("/temperatureLevels", StringComparison.Ordinal)
                    ? new { references = Array.Empty<string>() }
                    : Payload(p),
            p =>
                p == "/heatingCircuits"
                || p.EndsWith("/temperatureLevels", StringComparison.Ordinal)
                    ? 200
                    : 403
        );
        Assert.False(result.HasUsableSettings);
        Assert.False(result.EmptySelectedSection);
        Assert.All(result.Settings, s => Assert.Null(s.Value));
    }

    [Theory]
    [InlineData("cancelled")]
    [InlineData("authentication_required")]
    [InlineData("upstream_failure")]
    public async Task ExecutionFailureStopsLaterPhasesAndRetainsDiscovery(string failure)
    {
        var calls = 0;
        using var cts = new CancellationTokenSource();
        using var http = new HttpClient(
            new FakeHttp(
                (request, _) =>
                {
                    calls++;
                    if (calls == 1)
                        return VerifiedReadTests.Bulk(request, Payload);
                    if (failure == "cancelled")
                    {
                        cts.Cancel();
                        throw new OperationCanceledException(cts.Token);
                    }
                    throw new HomeComApiException(
                        failure,
                        failure == "authentication_required"
                            ? HttpStatusCode.Unauthorized
                            : HttpStatusCode.BadGateway
                    );
                }
            )
        );
        var result = await new HomeComClient(http, new TestTokens()).ReadSettingsAsync(
            "synthetic",
            new("heating", true),
            cts.Token
        );
        Assert.True(result.ExecutionFailed);
        Assert.Equal(2, calls);
        Assert.Single(result.Discovery.Circuits);
        Assert.Contains(result.Resources, r => r.Outcome == failure);
        Assert.DoesNotContain(result.Resources, r =>
            r.ResourcePath.Contains("/switchPrograms/", StringComparison.Ordinal)
        );
    }
}
