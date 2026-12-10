using System.Net;
using System.Security.Cryptography;
using System.Text;
using HomeCom.Core;

namespace HomeCom.Tests.Core;

public sealed class AuthTests
{
    [Fact]
    public void FreshPkceStateNonceAndCorrectChallenge()
    {
        using var http = new HttpClient();
        var auth = new HomeComAuthClient(http);
        var first = auth.CreateAuthorization();
        var second = auth.CreateAuthorization();
        Assert.NotEqual(first.Verifier, second.Verifier);
        Assert.NotEqual(first.State, second.State);
        Assert.NotEqual(first.Nonce, second.Nonce);
        var expected = Convert
            .ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes(first.Verifier)))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
        Assert.Contains("code_challenge=" + expected, first.AuthorizationUrl.Query);
        Assert.Contains(
            Uri.EscapeDataString(HomeComAuthClient.RedirectUri),
            first.AuthorizationUrl.Query
        );
        Assert.DoesNotContain(first.Verifier, first.AuthorizationUrl.Query);
        Assert.DoesNotContain(first.State, first.ToString());
    }

    [Theory]
    [InlineData("https://app/login?code=secret&state={state}")]
    [InlineData("com.bosch.tt.dashtt.pointt://app/other?code=secret&state={state}")]
    [InlineData("com.bosch.tt.dashtt.pointt://other/login?code=secret&state={state}")]
    [InlineData("com.bosch.tt.dashtt.pointt://app/login?code=secret&state=wrong")]
    [InlineData("com.bosch.tt.dashtt.pointt://app/login?state={state}")]
    [InlineData("com.bosch.tt.dashtt.pointt://app/login?error=secret&state={state}")]
    [InlineData("com.bosch.tt.dashtt.pointt://app/login?code=secret&state={state}&state={state}")]
    [InlineData("com.bosch.tt.dashtt.pointt://app/login?code=secret&state={state}#secret")]
    public async Task InvalidRedirectsNeverExchangeOrLeak(string redirect)
    {
        var handler = new FakeHttp((_, _) => throw new Exception("No request expected"));
        using var http = new HttpClient(handler);
        var auth = new HomeComAuthClient(http);
        var session = auth.CreateAuthorization();
        var error = await Assert.ThrowsAsync<HomeComApiException>(() =>
            auth.CompleteAuthorizationAsync(session, redirect.Replace("{state}", session.State))
        );
        Assert.DoesNotContain("secret", error.ToString());
        Assert.Equal(0, handler.Calls);
    }

    [Fact]
    public async Task ExpiredSessionNeverExchanges()
    {
        var clock = new TestClock(DateTimeOffset.UtcNow);
        using var http = new HttpClient(new FakeHttp((_, _) => throw new Exception()));
        var auth = new HomeComAuthClient(http, clock);
        var pending = auth.CreateAuthorization();
        clock.Now = pending.ExpiresAt;
        var error = await Assert.ThrowsAsync<HomeComApiException>(() =>
            auth.CompleteAuthorizationAsync(
                pending,
                HomeComAuthClient.RedirectUri + "?code=x&state=" + pending.State
            )
        );
        Assert.Equal("login_expired", error.Category);
    }

    [Fact]
    public async Task ExchangeAndRefreshUseFormsAndServerExpiry()
    {
        string? body = null;
        var clock = new TestClock(DateTimeOffset.UtcNow);
        var handler = new FakeHttp(
            async (request, ct) =>
            {
                Assert.Equal(HttpMethod.Post, request.Method);
                Assert.Equal(
                    "https://singlekey-id.com/auth/connect/token",
                    request.RequestUri!.AbsoluteUri
                );
                Assert.Equal(
                    "application/x-www-form-urlencoded",
                    request.Content!.Headers.ContentType!.MediaType
                );
                Assert.Null(request.Headers.Authorization);
                body = await request.Content.ReadAsStringAsync(ct);
                return FakeHttp.Json(Fixtures.Read("tokens"));
            }
        );
        using var http = new HttpClient(handler);
        var auth = new HomeComAuthClient(http, clock);
        var pending = auth.CreateAuthorization();
        var tokens = await auth.CompleteAuthorizationAsync(
            pending,
            HomeComAuthClient.RedirectUri + "?code=a%26b%2Bc&state=" + pending.State
        );
        Assert.Contains("code=a%26b%2Bc", body);
        Assert.Contains("code_verifier=" + pending.Verifier, body);
        Assert.Equal(clock.Now.AddHours(1), tokens.AccessExpiresAt);
        Assert.DoesNotContain(tokens.AccessToken, tokens.ToString());
        await auth.RefreshTokenAsync("refresh&+");
        Assert.Contains("refresh_token=refresh%26%2B", body);
        Assert.DoesNotContain("code_verifier", body);
        Assert.DoesNotContain("client_secret", body);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("{\"access_token\":\"secret\",\"token_type\":9,\"expires_in\":10}")]
    [InlineData("{\"access_token\":\"secret\",\"token_type\":\"Bearer\",\"expires_in\":\"10\"}")]
    [InlineData("{\"access_token\":\"secret\",\"token_type\":\"Bearer\",\"expires_in\":0}")]
    [InlineData("{\"access_token\":\"secret\",\"token_type\":\"Bearer\",\"expires_in\":-1}")]
    public async Task MalformedTokenResponsesHaveSafeErrors(string payload)
    {
        using var http = new HttpClient(
            new FakeHttp((_, _) => Task.FromResult(FakeHttp.Json(payload)))
        );
        var error = await Assert.ThrowsAsync<HomeComApiException>(() =>
            new HomeComAuthClient(http).RefreshTokenAsync("secret")
        );
        Assert.Equal("invalid_token_response", error.Category);
        Assert.DoesNotContain("secret", error.ToString());
    }

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.BadRequest)]
    public async Task TokenRequestsNeverRetry(HttpStatusCode status)
    {
        var handler = new FakeHttp(
            (_, _) => Task.FromResult(FakeHttp.Json("secret upstream", status))
        );
        using var http = new HttpClient(handler);
        var error = await Assert.ThrowsAsync<HomeComApiException>(() =>
            new HomeComAuthClient(http).RefreshTokenAsync("secret")
        );
        Assert.Equal(1, handler.Calls);
        Assert.DoesNotContain("secret", error.ToString());
    }
}
