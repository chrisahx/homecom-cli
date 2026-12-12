using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using HomeCom.Cli;
using HomeCom.Cli.Auth;

namespace HomeCom.Tests.Cli;

public sealed class HelpTests
{
    public static IEnumerable<object[]> HelpCases()
    {
        var cases = new (string Command, string[] Expected)[]
        {
            (
                "",
                [
                    "read-only Bosch",
                    "No physical controls",
                    "auth",
                    "devices",
                    "energy",
                    "settings",
                    "circuits",
                    "status",
                    "info",
                    "resources",
                    "get",
                ]
            ),
            ("auth", ["Manage browser sign-in", "login", "status", "logout"]),
            ("devices", ["Find account gateways", "list", "get"]),
            (
                "auth login",
                [
                    "Sign in through a browser",
                    "Preserve log",
                    "hidden prompt",
                    "--start",
                    "--complete",
                    "redirected stdin",
                    "never put it in arguments",
                    "JSON/noninteractive login requires",
                    "start again rather than replaying",
                ]
            ),
            (
                "auth status",
                [
                    "without network requests or exposing tokens",
                    "For system readings",
                    "homecom status",
                ]
            ),
            (
                "auth logout",
                [
                    "does not revoke remote tokens",
                    "do not unset HOMECOM_ACCESS_TOKEN",
                    "externally managed keys",
                    "shared native key",
                ]
            ),
            ("devices list", ["List account gateways and their IDs", "--device"]),
            (
                "devices get",
                [
                    "details for one gateway",
                    "gateway-id",
                    "homecom devices list",
                    "no gateway is selected automatically",
                ]
            ),
            (
                "energy",
                [
                    "Require exactly one of --date, --month, --year or --lifetime",
                    "YYYY-MM-DD",
                    "YYYY-MM",
                    "YYYY",
                    "today",
                    "yesterday",
                    "Europe/Stockholm",
                    "overrides HOMECOM_TIME_ZONE",
                    "Not a verified device timezone",
                    "auto (default)",
                    "hourly",
                    "daily",
                    "bounded daily fallback",
                    "not permission/rate failures",
                    "all (default), total, heating or hot-water",
                    "unknown reset history",
                    "Cannot combine with --timezone or --resolution",
                    "Does not change requests or JSON output",
                    "missing readings are not zero",
                    "not whole-installation consumption",
                ]
            ),
            (
                "settings",
                [
                    "partial configuration",
                    "all (default), heating, hot-water or heat-source",
                    "excluded by default",
                    "Not valid for hot-water or heat-source",
                    "household routines",
                    "does not fetch schedules or change JSON",
                    "not a complete installer export",
                ]
            ),
            ("circuits", ["heating and domestic hot-water circuits", "per-resource outcomes"]),
            (
                "status",
                [
                    "current system",
                    "partial availability",
                    "targets, not measured temperatures",
                    "homecom auth status",
                ]
            ),
            ("info", ["installation identifiers", "sanitize before sharing"]),
            (
                "resources",
                [
                    "offline resource catalogue",
                    "--probe",
                    "bounded live reads",
                    "current UTC-month",
                    "does not establish current availability",
                    "no network requests",
                ]
            ),
            (
                "get",
                [
                    "GET only",
                    "resource-path",
                    "/system/info",
                    "omit /resource",
                    "no URLs, traversal, percent escapes, query or fragment",
                    "no method override",
                ]
            ),
        };
        foreach (var (command, expected) in cases)
        foreach (var json in new[] { false, true })
            yield return [command, expected, json];
    }

    [Theory]
    [MemberData(nameof(HelpCases))]
    public async Task HelpIsUsefulAndHasNoSideEffects(string command, string[] expected, bool json)
    {
        var arguments = command
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Append("--help")
            .ToList();
        if (json)
            arguments.Add("--json");
        var directory = Path.Combine(
            TestDirectories.TemporaryRoot,
            "homecom-help-" + Guid.NewGuid()
        );
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        using var handler = new FakeHttp(
            (_, _) => throw new InvalidOperationException("Help must not send HTTP requests.")
        );
        using var http = new HttpClient(handler);
        var native = new TrackingNativeStore();
        var environmentReads = 0;
        try
        {
            var code = await CliApplication.RunAsync(
                arguments.ToArray(),
                http,
                directory,
                _ =>
                {
                    environmentReads++;
                    return null;
                },
                new UnavailableInput(),
                stdout,
                stderr,
                false,
                TimeProvider.System,
                default,
                native
            );
            Assert.Equal(0, code);
            Assert.Equal("", stderr.ToString());
            var help = stdout.ToString();
            if (json)
            {
                // Parsing the entire stdout rejects additional documents or diagnostic text.
                using var document = JsonDocument.Parse(help);
                help = document.RootElement.GetProperty("data").GetProperty("text").GetString()!;
                // Check the literal character, avoiding string-search handling of control characters.
                Assert.DoesNotContain('\u001b', help);
            }
            else
            {
                // Human output may use terminal styling, depending on the test runner.
                help = Regex.Replace(help, @"\x1B\[[0-9;]*m", "");
            }
            var normalized = Regex.Replace(help, @"\s+", " ");
            foreach (var text in expected)
                Assert.Contains(text, normalized, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("EXAMPLES:", help);
            Assert.Contains("--json", help);
            Assert.Contains("one JSON document", normalized);
            Assert.Contains("no prompts or ANSI", normalized);
            if (
                command
                is "energy"
                    or "settings"
                    or "circuits"
                    or "status"
                    or "info"
                    or "resources"
                    or "get"
            )
            {
                Assert.Contains("Required gateway ID", normalized);
                Assert.Contains("No default gateway", normalized);
                Assert.Contains("homecom devices list", normalized);
            }
            Assert.Equal(0, handler.Calls);
            Assert.Equal(0, native.Calls);
            Assert.Equal(0, environmentReads);
            Assert.False(Directory.Exists(directory));
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, true);
        }
    }

    [Theory]
    [InlineData("--help")]
    [InlineData("energy --help")]
    [InlineData("auth login --help")]
    [InlineData("--version")]
    public async Task JsonHelpAndVersionStayPlainInGitHubActions(string arguments)
    {
        // Use a child process so CI detection is tested without changing the environment
        // of other concurrently running tests.
        var directory = Path.Combine(
            TestDirectories.TemporaryRoot,
            "homecom-ci-help-" + Guid.NewGuid()
        );
        var start = new ProcessStartInfo("dotnet")
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        start.ArgumentList.Add(typeof(CliApplication).Assembly.Location);
        foreach (var argument in arguments.Split(' '))
            start.ArgumentList.Add(argument);
        start.ArgumentList.Add("--json");
        start.Environment["GITHUB_ACTIONS"] = "true";
        start.Environment["HOMECOM_DATA_DIR"] = directory;
        start.Environment.Remove("NO_COLOR");
        try
        {
            using var process = Process.Start(start)!;
            process.StandardInput.Close();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var stdout = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var stderr = process.StandardError.ReadToEndAsync(timeout.Token);
            try
            {
                await process.WaitForExitAsync(timeout.Token);
            }
            finally
            {
                if (!process.HasExited)
                    process.Kill(entireProcessTree: true);
            }
            Assert.Equal(0, process.ExitCode);
            Assert.Equal("", await stderr);
            using var document = JsonDocument.Parse(await stdout);
            var text = document.RootElement.GetProperty("data").GetProperty("text").GetString()!;
            Assert.NotEmpty(text);
            Assert.DoesNotContain('\u001b', text);
            Assert.False(Directory.Exists(directory));
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, true);
        }
    }

    private sealed class UnavailableInput : TextReader
    {
        public override ValueTask<string?> ReadLineAsync(CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Help must not read stdin.");
    }

    private sealed class TrackingNativeStore : INativeTokenKeyStore
    {
        internal int Calls { get; private set; }

        public byte[]? Read()
        {
            Calls++;
            return null;
        }

        public void Write(byte[] key) => Calls++;

        public void Delete() => Calls++;
    }
}
