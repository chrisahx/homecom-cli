using System.Net;

namespace HomeCom.Core;

/// <summary>Secret-safe error. No upstream body, request URL or inner transport error is retained.</summary>
public sealed class HomeComApiException(
    string category,
    HttpStatusCode? statusCode = null,
    TimeSpan? retryAfter = null,
    string? requestId = null
) : Exception($"HomeCom request failed ({category}).")
{
    public string Category { get; } = category;
    public HttpStatusCode? StatusCode { get; } = statusCode;
    public TimeSpan? RetryAfter { get; } = retryAfter;
    public string? RequestId { get; } = requestId;
}
