using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using HomeCom.Cli.Auth;
using HomeCom.Cli.Storage;
using HomeCom.Core;

namespace HomeCom.Tests.Cli;

public sealed class ProcessConcurrencyTests
{
    [Fact]
    public Task SeparateCliHostsShareOneRefresh() => ShareOneRefresh(false);

    [LinuxFact]
    public Task SeparateFileBackedHostsShareOneRefreshWithoutNativeAccess() =>
        ShareOneRefresh(true);

    private async Task ShareOneRefresh(bool fileBacked)
    {
        var root = Path.Combine(TestDirectories.TemporaryRoot, "homecom-process-" + Guid.NewGuid());
        var directory = Path.Combine(root, "data");
        var key = Convert.ToBase64String(
            System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)
        );
        var clock = new TestClock(DateTimeOffset.UtcNow);
        string? Environment(string name) =>
            name switch
            {
                "HOMECOM_ENCRYPTION_KEY" => fileBacked ? null : key,
                "XDG_CONFIG_HOME" => Path.Combine(root, "config"),
                _ => null,
            };
        var native = new HeadlessAuthTests.FakeNative { FailRead = true };
        using var http = new HttpClient(
            new FakeHttp((_, _) => Task.FromResult(FakeHttp.Json(Fixtures.Read("tokens"))))
        );
        var store = new LocalStore(directory);
        var client = new HomeComAuthClient(http, clock);
        var local = new LocalAuth(client, store, clock, Environment, native);
        var login = new LocalLogin(client, local, store, clock, Environment, native);
        var started = await login.StartAsync(default);
        var state = started
            .AuthorizationUrl.Query.Split('&')
            .Single(p => p.StartsWith("state=", StringComparison.Ordinal))[6..];
        await login.CompleteAsync(
            HomeComAuthClient.RedirectUri + "?code=synthetic&state=" + state,
            default
        );
        var port = FreePort();
        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Start();
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var refreshes = 0;
        var server = Task.Run(
            async () =>
            {
                while (!cancel.IsCancellationRequested)
                {
                    var context = await listener.GetContextAsync().WaitAsync(cancel.Token);
                    Interlocked.Increment(ref refreshes);
                    using var reader = new StreamReader(context.Request.InputStream);
                    var body = await reader.ReadToEndAsync(cancel.Token);
                    Assert.Contains("refresh_token=synthetic-refresh", body);
                    var response = Encoding.UTF8.GetBytes(
                        Fixtures.Read("tokens").Replace("synthetic-access", "rotated-access")
                    );
                    context.Response.ContentType = "application/json";
                    context.Response.ContentLength64 = response.Length;
                    await context.Response.OutputStream.WriteAsync(response, cancel.Token);
                    context.Response.Close();
                }
            },
            cancel.Token
        );
        try
        {
            await Task.WhenAll(
                Worker(
                    directory,
                    fileBacked ? null : key,
                    clock.Now.AddHours(2),
                    port,
                    cancel.Token
                ),
                Worker(
                    directory,
                    fileBacked ? null : key,
                    clock.Now.AddHours(2),
                    port,
                    cancel.Token
                )
            );
            Assert.Equal(1, refreshes);
        }
        finally
        {
            await cancel.CancelAsync();
            listener.Stop();
            try
            {
                await server;
            }
            catch (Exception ex) when (ex is OperationCanceledException or HttpListenerException)
            { }
            Directory.Delete(root, true);
        }
    }

    // Invoked in isolated test-runner processes. No endpoint override exists in production code.
    [Fact]
    public async Task RefreshWorker()
    {
        var directory = System.Environment.GetEnvironmentVariable("HOMECOM_TEST_WORKER_DIR");
        if (directory is null)
            return;
        var port = int.Parse(
            System.Environment.GetEnvironmentVariable("HOMECOM_TEST_WORKER_PORT")!
        );
        var clock = new TestClock(
            DateTimeOffset.Parse(
                System.Environment.GetEnvironmentVariable("HOMECOM_TEST_WORKER_TIME")!
            )
        );
        using var handler = new LoopbackTokenHandler(new Uri($"http://127.0.0.1:{port}/"));
        using var http = new HttpClient(handler);
        var native = new HeadlessAuthTests.FakeNative { FailRead = true };
        var auth = new LocalAuth(
            new HomeComAuthClient(http, clock),
            new LocalStore(directory),
            clock,
            System.Environment.GetEnvironmentVariable,
            native
        );
        Assert.Equal("rotated-access", await auth.GetAccessTokenAsync());
        Assert.Equal(0, native.Reads);
    }

    private static async Task Worker(
        string directory,
        string? key,
        DateTimeOffset clock,
        int port,
        CancellationToken ct
    )
    {
        var start = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        start.ArgumentList.Add("vstest");
        start.ArgumentList.Add(typeof(ProcessConcurrencyTests).Assembly.Location);
        start.ArgumentList.Add(
            "/TestCaseFilter:FullyQualifiedName=HomeCom.Tests.Cli.ProcessConcurrencyTests.RefreshWorker"
        );
        start.Environment["HOMECOM_TEST_WORKER_DIR"] = directory;
        start.Environment["HOMECOM_TEST_WORKER_PORT"] = port.ToString();
        start.Environment["HOMECOM_TEST_WORKER_TIME"] = clock.ToString("O");
        if (key is null)
            start.Environment.Remove("HOMECOM_ENCRYPTION_KEY");
        else
            start.Environment["HOMECOM_ENCRYPTION_KEY"] = key;
        start.Environment["XDG_CONFIG_HOME"] = Path.Combine(
            Path.GetDirectoryName(directory)!,
            "config"
        );
        start.Environment.Remove("HOMECOM_ACCESS_TOKEN");
        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync(ct);
        var stderr = process.StandardError.ReadToEndAsync(ct);
        try
        {
            await process.WaitForExitAsync(ct);
        }
        catch
        {
            process.Kill(entireProcessTree: true);
            throw;
        }
        Assert.True(process.ExitCode == 0, await stdout + await stderr);
    }

    private static int FreePort()
    {
        using var socket = new TcpListener(IPAddress.Loopback, 0);
        socket.Start();
        return ((IPEndPoint)socket.LocalEndpoint).Port;
    }

    private sealed class LoopbackTokenHandler(Uri endpoint)
        : DelegatingHandler(new HttpClientHandler { AllowAutoRedirect = false })
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken ct
        )
        {
            Assert.Equal(
                "https://singlekey-id.com/auth/connect/token",
                request.RequestUri!.AbsoluteUri
            );
            request.RequestUri = endpoint;
            return base.SendAsync(request, ct);
        }
    }
}
