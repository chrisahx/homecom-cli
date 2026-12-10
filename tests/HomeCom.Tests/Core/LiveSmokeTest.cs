using HomeCom.Core;

namespace HomeCom.Tests.Core;

public sealed class LiveSmokeTest
{
    [LiveFact]
    [Trait("Category", "Live")]
    public async Task OptInReadOnlyGatewayAndResource()
    {
        var token = Environment.GetEnvironmentVariable("HOMECOM_ACCESS_TOKEN");
        var gateway = Environment.GetEnvironmentVariable("HOMECOM_LIVE_GATEWAY_ID");
        Assert.False(
            string.IsNullOrWhiteSpace(token),
            "Supply an access token through the environment."
        );
        Assert.False(
            string.IsNullOrWhiteSpace(gateway),
            "Supply an explicit gateway ID through the environment."
        );
        using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
        {
            Timeout = TimeSpan.FromSeconds(60),
        };
        using var cancel = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var client = new HomeComClient(http, new AccessOnly(token!));
        var gateways = await client.ListGatewaysAsync(cancel.Token);
        var resource = await client.ReadResourceAsync(gateway!, "/system/info", cancel.Token);
        Assert.NotEqual(System.Text.Json.JsonValueKind.Undefined, gateways.ValueKind);
        Assert.NotEqual(System.Text.Json.JsonValueKind.Undefined, resource.ValueKind);
    }

    private sealed class AccessOnly(string token) : IHomeComTokenProvider
    {
        public ValueTask<string> GetAccessTokenAsync(
            CancellationToken cancellationToken = default
        ) => ValueTask.FromResult(token);

        public ValueTask<string> RenewAccessTokenAsync(
            string rejectedAccessToken,
            CancellationToken cancellationToken = default
        ) =>
            throw new InvalidOperationException(
                "Live smoke never refreshes. Supply a current access token."
            );
    }
}

public sealed class LiveFactAttribute : FactAttribute
{
    public LiveFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("HOMECOM_LIVE_SMOKE") != "1")
            Skip =
                "Explicit HOMECOM_LIVE_SMOKE=1 and injected credentials required; makes real read-only cloud requests.";
    }
}
