using System.Net;
using System.Text.Json;

namespace HomeCom.Core;

internal static class Protocol
{
    internal static async Task<HttpResponseMessage> SendAsync(
        HttpClient http,
        HttpRequestMessage request,
        CancellationToken ct
    )
    {
        try
        {
            return await http.SendAsync(request, ct);
        }
        catch (HttpRequestException)
        {
            throw new HomeComApiException("transport_failure");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new HomeComApiException("timeout");
        }
    }

    internal static async Task<JsonElement> ReadJsonAsync(
        HttpResponseMessage response,
        CancellationToken ct
    )
    {
        try
        {
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            return doc.RootElement.Clone();
        }
        catch (JsonException)
        {
            throw new HomeComApiException("invalid_response", response.StatusCode);
        }
    }

    internal static HomeComApiException Failure(HttpResponseMessage response, TimeProvider clock)
    {
        var category = response.StatusCode switch
        {
            HttpStatusCode.Unauthorized => "authentication_required",
            HttpStatusCode.Forbidden => "permission_denied",
            HttpStatusCode.NotFound => "not_found",
            HttpStatusCode.TooManyRequests => "rate_limited",
            _ => "upstream_failure",
        };
        // Do not reflect arbitrary response headers or bodies into diagnostics.
        return new(category, response.StatusCode, RetryAfter(response, clock));
    }

    internal static TimeSpan? RetryAfter(HttpResponseMessage response, TimeProvider clock)
    {
        var header = response.Headers.RetryAfter;
        var delay = header?.Delta ?? (header?.Date - clock.GetUtcNow());
        return delay is { } value ? (value < TimeSpan.Zero ? TimeSpan.Zero : value) : null;
    }
}
