using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace HomeCom.Core;

/// <summary>Read-only gateway discovery and diagnostic resource reads. Payloads are owned JSON values.</summary>
public sealed partial class HomeComClient(
    HttpClient http,
    IHomeComTokenProvider tokens,
    TimeProvider? timeProvider = null
)
{
    private const string BaseUrl =
        "https://pointt-api.bosch-thermotechnology.com/pointt-api/api/v1/";
    private readonly TimeProvider _clock = timeProvider ?? TimeProvider.System;

    public Task<JsonElement> ListGatewaysAsync(CancellationToken cancellationToken = default) =>
        ReadAsync("gateways/", cancellationToken);

    public Task<JsonElement> GetGatewayAsync(
        string gatewayId,
        CancellationToken cancellationToken = default
    ) => ReadAsync("gateways/" + GatewaySegment(gatewayId), cancellationToken);

    public Task<JsonElement> ReadResourceAsync(
        string gatewayId,
        string resourcePath,
        CancellationToken cancellationToken = default
    ) =>
        ReadAsync(
            "gateways/"
                + GatewaySegment(gatewayId)
                + "/resource"
                + ValidateResourcePath(resourcePath),
            cancellationToken
        );

    /// <summary>Accepts a slash-prefixed resource suffix, never a URL, query, encoded path or /resource prefix.</summary>
    public static string ValidateResourcePath(string path)
    {
        if (
            string.IsNullOrWhiteSpace(path)
            || !path.StartsWith('/')
            || path.StartsWith("//", StringComparison.Ordinal)
            || path.Contains("/resource", StringComparison.OrdinalIgnoreCase)
            || path.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '/' or '_' or '-' or '.'))
            || path.Split('/').Skip(1).Any(p => p is "" or "." or "..")
        )
            throw new ArgumentException(
                "Use a resource-relative path such as /system/info.",
                nameof(path)
            );
        return path;
    }

    private static string GatewaySegment(string id)
    {
        if (string.IsNullOrWhiteSpace(id) || id is "." or ".." || id.Any(char.IsControl))
            throw new ArgumentException("A gateway ID is required.", nameof(id));
        return Uri.EscapeDataString(id);
    }

    private async Task<JsonElement> ReadAsync(
        string path,
        CancellationToken ct,
        string? body = null
    )
    {
        var token = await tokens.GetAccessTokenAsync(ct);
        var renewed = false;
        var retries = 0;
        var waited = TimeSpan.Zero;
        while (true)
        {
            using var request = new HttpRequestMessage(
                body is null ? HttpMethod.Get : HttpMethod.Post,
                BaseUrl + path
            );
            if (body is not null)
                request.Content = new StringContent(
                    body,
                    System.Text.Encoding.UTF8,
                    "application/json"
                );
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            HttpResponseMessage response;
            try
            {
                response = await Protocol.SendAsync(http, request, ct);
            }
            catch (HomeComApiException ex)
                when (ex.Category is "transport_failure" or "timeout" && retries < 2)
            {
                retries++;
                await Task.Delay(TimeSpan.FromMilliseconds(200 * retries), _clock, ct);
                continue;
            }
            using (response)
            {
                if (response.StatusCode == HttpStatusCode.Unauthorized && !renewed)
                {
                    renewed = true;
                    token = await tokens.RenewAccessTokenAsync(token, ct);
                    continue;
                }
                if (response.IsSuccessStatusCode)
                    return await Protocol.ReadJsonAsync(response, ct);
                var error = Protocol.Failure(response, _clock);
                var delay = error.RetryAfter ?? TimeSpan.FromMilliseconds(200 * (retries + 1));
                if (
                    !Transient(response.StatusCode)
                    || retries >= 2
                    || waited + delay > TimeSpan.FromSeconds(3)
                )
                    throw error;
                retries++;
                waited += delay;
                await Task.Delay(delay, _clock, ct);
            }
        }
    }

    private static bool Transient(HttpStatusCode status) =>
        status
            is HttpStatusCode.TooManyRequests
                or HttpStatusCode.RequestTimeout
                or HttpStatusCode.BadGateway
                or HttpStatusCode.ServiceUnavailable
                or HttpStatusCode.GatewayTimeout;
}
