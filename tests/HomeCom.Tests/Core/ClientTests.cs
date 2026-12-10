using System.Net;
using System.Net.Http.Headers;
using HomeCom.Core;

namespace HomeCom.Tests.Core;

public sealed class ClientTests
{
    [Fact]
    public async Task GatewayEscapingResourcePathAndOwnedPayload()
    {
        var handler = new FakeHttp(
            (request, _) =>
            {
                Assert.Equal(
                    "/pointt-api/api/v1/gateways/id%2Fwith%20space/resource/system/info",
                    request.RequestUri!.AbsolutePath
                );
                Assert.Equal("test-access", request.Headers.Authorization?.Parameter);
                return Task.FromResult(FakeHttp.Json(Fixtures.Read("resource")));
            }
        );
        using var http = new HttpClient(handler);
        var data = await new HomeComClient(http, new TestTokens()).ReadResourceAsync(
            "id/with space",
            "/system/info"
        );
        Assert.Equal(7.5, data.GetProperty("value").GetDouble());
        Assert.True(data.GetProperty("syntheticExtra").GetBoolean());
        Assert.Null(http.DefaultRequestHeaders.Authorization);
    }

    [Theory]
    [InlineData("https://evil/path")]
    [InlineData("//evil/path")]
    [InlineData("/a/../b")]
    [InlineData("/a/%2e%2e/b")]
    [InlineData("/a/%252e/b")]
    [InlineData("/a?x=1")]
    [InlineData("/a#x")]
    [InlineData("/a\\b")]
    [InlineData("/resource/system/info")]
    [InlineData("/a//b")]
    [InlineData("/")]
    public void RejectUnsafeResourcePaths(string path) =>
        Assert.Throws<ArgumentException>(() => HomeComClient.ValidateResourcePath(path));

    [Fact]
    public async Task UnauthorizedRenewsAndReplaysOnceOnly()
    {
        var handler = new FakeHttp(
            (_, _) => Task.FromResult(FakeHttp.Json("{}", HttpStatusCode.Unauthorized))
        );
        using var http = new HttpClient(handler);
        var provider = new TestTokens();
        await Assert.ThrowsAsync<HomeComApiException>(() =>
            new HomeComClient(http, provider).ListGatewaysAsync()
        );
        Assert.Equal(2, handler.Calls);
        Assert.Equal(1, provider.Renewals);
    }

    [Fact]
    public async Task RenewedBearerIsUsedForSuccessfulReplay()
    {
        var provider = new TestTokens();
        var handler = new FakeHttp(
            (request, _) =>
                Task.FromResult(
                    request.Headers.Authorization!.Parameter == "test-access"
                        ? FakeHttp.Json("{}", HttpStatusCode.Unauthorized)
                        : FakeHttp.Json(Fixtures.Read("gateways"))
                )
        );
        using var http = new HttpClient(handler);
        var result = await new HomeComClient(http, provider).ListGatewaysAsync();
        Assert.Equal("synthetic-gateway", result[0].GetProperty("deviceId").GetString());
        Assert.Equal(1, provider.Renewals);
    }

    [Fact]
    public async Task ForbiddenDoesNotRenew()
    {
        var provider = new TestTokens();
        using var http = new HttpClient(
            new FakeHttp((_, _) => Task.FromResult(FakeHttp.Json("{}", HttpStatusCode.Forbidden)))
        );
        await Assert.ThrowsAsync<HomeComApiException>(() =>
            new HomeComClient(http, provider).ListGatewaysAsync()
        );
        Assert.Equal(0, provider.Renewals);
    }

    [Fact]
    public async Task LongRetryAfterIsExposedNotSlept()
    {
        var handler = new FakeHttp(
            (_, _) =>
            {
                var response = FakeHttp.Json("{}", HttpStatusCode.TooManyRequests);
                response.Headers.RetryAfter = new RetryConditionHeaderValue(
                    TimeSpan.FromMinutes(2)
                );
                return Task.FromResult(response);
            }
        );
        using var http = new HttpClient(handler);
        var error = await Assert.ThrowsAsync<HomeComApiException>(() =>
            new HomeComClient(http, new TestTokens()).ListGatewaysAsync()
        );
        Assert.Equal(TimeSpan.FromMinutes(2), error.RetryAfter);
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task TransientReadRetriesAreBounded()
    {
        var handler = new FakeHttp(
            (_, _) =>
            {
                var response = FakeHttp.Json("{}", HttpStatusCode.ServiceUnavailable);
                response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.Zero);
                return Task.FromResult(response);
            }
        );
        using var http = new HttpClient(handler);
        await Assert.ThrowsAsync<HomeComApiException>(() =>
            new HomeComClient(http, new TestTokens()).ListGatewaysAsync()
        );
        Assert.Equal(3, handler.Calls);
    }

    [Fact]
    public async Task CancellationIsNotRetried()
    {
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        var handler = new FakeHttp(
            (_, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                throw new Exception();
            }
        );
        using var http = new HttpClient(handler);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new HomeComClient(http, new TestTokens()).ListGatewaysAsync(cancel.Token)
        );
        Assert.InRange(handler.Calls, 0, 1);
    }
}
