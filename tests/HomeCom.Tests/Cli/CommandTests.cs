using System.Text.Json;
using HomeCom.Cli;

namespace HomeCom.Tests.Cli;

public sealed class CommandTests
{
    [Theory]
    [InlineData("get /system/info --json", 2, "invalid_arguments")]
    [InlineData("auth login --json", 2, "invalid_arguments")]
    [InlineData("auth login --start --complete --json", 2, "invalid_arguments")]
    [InlineData("no-such-command --json", 2, "invalid_arguments")]
    [InlineData("devices list --unexpected --json", 2, "invalid_arguments")]
    [InlineData("get /system/info --device gateway --json", 3, "authentication_required")]
    public async Task ErrorsAreOneSafeJsonDocument(string arguments, int code, string category)
    {
        var result = await Run(arguments.Split(' '));
        Assert.Equal(code, result.Code);
        Assert.Equal(category, result.Json.GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public async Task StatelessListUsesTokenWithoutTouchingDisk()
    {
        var result = await Run(["devices", "list", "--json"], true);
        Assert.Equal(0, result.Code);
        Assert.Equal(
            "synthetic-gateway",
            result.Json.GetProperty("data")[0].GetProperty("deviceId").GetString()
        );
        Assert.False(result.DirectoryCreated);
    }

    [Fact]
    public async Task StatusIsLocalAndNeverExposesStatelessToken()
    {
        var result = await Run(["auth", "status", "--json"], true);
        Assert.Equal(
            "environment",
            result.Json.GetProperty("data").GetProperty("state").GetString()
        );
        Assert.DoesNotContain("synthetic-secret", result.Json.GetRawText());
        Assert.False(result.DirectoryCreated);
    }

    [Theory]
    [InlineData("--help")]
    [InlineData("--version")]
    public async Task JsonHelpAndVersionAreAlsoEnveloped(string option)
    {
        var result = await Run([option, "--json"]);
        Assert.Equal(0, result.Code);
        Assert.True(result.Json.TryGetProperty("data", out _));
    }

    [Fact]
    public async Task SplitStartAndCompletionOnlyUseInjectedStdin()
    {
        var directory = Path.Combine(
            TestDirectories.TemporaryRoot,
            "homecom-cli-" + Guid.NewGuid()
        );
        var key = Convert.ToBase64String(
            System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)
        );
        string? Environment(string name) => name == "HOMECOM_ENCRYPTION_KEY" ? key : null;
        using var http = new HttpClient(
            new FakeHttp((_, _) => Task.FromResult(FakeHttp.Json(Fixtures.Read("tokens"))))
        );
        try
        {
            using var startOutput = new StringWriter();
            Assert.Equal(
                0,
                await CliApplication.RunAsync(
                    ["auth", "login", "--start", "--json"],
                    http,
                    directory,
                    Environment,
                    new StringReader(""),
                    startOutput,
                    TextWriter.Null,
                    false,
                    TimeProvider.System,
                    default
                )
            );
            using var started = JsonDocument.Parse(startOutput.ToString());
            var url = new Uri(
                started.RootElement.GetProperty("data").GetProperty("authorizationUrl").GetString()!
            );
            var state = url
                .Query.Split('&')
                .Single(p => p.StartsWith("state=", StringComparison.Ordinal))[6..];
            using var completed = new StringWriter();
            Assert.Equal(
                0,
                await CliApplication.RunAsync(
                    ["auth", "login", "--complete", "--json"],
                    http,
                    directory,
                    Environment,
                    new StringReader(
                        HomeCom.Core.HomeComAuthClient.RedirectUri
                            + "?code=synthetic-code&state="
                            + state
                            + "\n"
                    ),
                    completed,
                    TextWriter.Null,
                    false,
                    TimeProvider.System,
                    default
                )
            );
            using var result = JsonDocument.Parse(completed.ToString());
            Assert.Equal(
                "local",
                result.RootElement.GetProperty("data").GetProperty("state").GetString()
            );
            Assert.DoesNotContain("synthetic", completed.ToString());
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, true);
        }
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 0)]
    public async Task InvalidDataDirectoryIsEnvelopedAndStatelessModeBypassesIt(
        bool stateless,
        int expected
    )
    {
        var result = await Run(["auth", "status", "--json"], stateless, "\0");
        Assert.Equal(expected, result.Code);
        if (!stateless)
            Assert.Equal(
                "local_state_error",
                result.Json.GetProperty("error").GetProperty("code").GetString()
            );
    }

    private static async Task<(int Code, JsonElement Json, bool DirectoryCreated)> Run(
        string[] args,
        bool stateless = false,
        string? directoryOverride = null
    )
    {
        var directory = directoryOverride
            ?? Path.Combine(TestDirectories.TemporaryRoot, "homecom-cli-" + Guid.NewGuid());
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        using var http = new HttpClient(
            new FakeHttp(
                (request, _) =>
                {
                    Assert.Equal("synthetic-secret", request.Headers.Authorization?.Parameter);
                    return Task.FromResult(FakeHttp.Json(Fixtures.Read("gateways")));
                }
            )
        );
        try
        {
            var code = await CliApplication.RunAsync(
                args,
                http,
                directory,
                name => stateless && name == "HOMECOM_ACCESS_TOKEN" ? "synthetic-secret" : null,
                new StringReader(""),
                stdout,
                stderr,
                false,
                TimeProvider.System,
                default
            );
            Assert.Equal("", stderr.ToString());
            Assert.DoesNotContain('\u001b', stdout.ToString());
            using var doc = JsonDocument.Parse(stdout.ToString());
            return (code, doc.RootElement.Clone(), Directory.Exists(directory));
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, true);
        }
    }
}
