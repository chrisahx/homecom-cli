using System.Net;
using System.Text.Json;
using HomeCom.Core;

namespace HomeCom.Tests;

internal sealed class FakeHttp(
    Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send
) : HttpMessageHandler
{
    internal int Calls { get; private set; }

    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken ct
    )
    {
        Calls++;
        return send(request, ct);
    }

    internal static HttpResponseMessage Json(
        string json,
        HttpStatusCode status = HttpStatusCode.OK
    ) =>
        new(status)
        {
            Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json"),
        };
}

internal sealed class TestTokens : IHomeComTokenProvider
{
    internal int Renewals { get; private set; }

    public ValueTask<string> GetAccessTokenAsync(CancellationToken cancellationToken = default) =>
        ValueTask.FromResult("test-access");

    public ValueTask<string> RenewAccessTokenAsync(
        string rejectedAccessToken,
        CancellationToken cancellationToken = default
    )
    {
        Assert.Equal("test-access", rejectedAccessToken);
        Renewals++;
        return ValueTask.FromResult("rotated-access");
    }
}

internal sealed class TestClock(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;

    public override DateTimeOffset GetUtcNow() => Now;
}

internal static class Fixtures
{
    internal static string Read(string name) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", name + ".json"));

    internal static JsonElement Json(string name) =>
        JsonSerializer.Deserialize<JsonElement>(Read(name));
}
