using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using HomeCom.Core.Models;

namespace HomeCom.Core;

/// <summary>Unofficial mobile-app OAuth protocol. The host owns session and token storage.</summary>
public sealed class HomeComAuthClient(HttpClient http, TimeProvider? timeProvider = null)
{
    public const string ClientId = "762162C0-FA2D-4540-AE66-6489F189FADC";
    public const string RedirectUri = "com.bosch.tt.dashtt.pointt://app/login";
    public const string Scopes =
        "openid email profile offline_access pointt.gateway.claiming pointt.gateway.removal pointt.gateway.list pointt.gateway.users pointt.gateway.resource.dashapp pointt.castt.flow.token-exchange bacon hcc.tariff.read";
    private readonly TimeProvider _clock = timeProvider ?? TimeProvider.System;

    public PendingAuthorization CreateAuthorization()
    {
        var verifier = RandomValue();
        var state = RandomValue();
        var nonce = RandomValue();
        var parameters = new Dictionary<string, string>
        {
            ["client_id"] = ClientId,
            ["redirect_uri"] = RedirectUri,
            ["response_type"] = "code",
            ["scope"] = Scopes,
            ["prompt"] = "login",
            ["style_id"] = "tt_bsch",
            ["code_challenge_method"] = "S256",
            ["code_challenge"] = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))),
            ["state"] = state,
            ["nonce"] = nonce,
        };
        return new PendingAuthorization
        {
            Verifier = verifier,
            State = state,
            Nonce = nonce,
            AuthorizationUrl = new Uri(
                "https://singlekey-id.com/auth/connect/authorize?"
                    + string.Join(
                        "&",
                        parameters.Select(p =>
                            $"{Uri.EscapeDataString(p.Key)}={Uri.EscapeDataString(p.Value)}"
                        )
                    )
            ),
            ExpiresAt = _clock.GetUtcNow().AddMinutes(10),
        };
    }

    public Task<HomeComTokens> CompleteAuthorizationAsync(
        PendingAuthorization session,
        string redirect,
        CancellationToken cancellationToken = default
    )
    {
        var code = ValidateRedirect(session, redirect);
        return RequestTokensAsync(
            new()
            {
                ["grant_type"] = "authorization_code",
                ["client_id"] = ClientId,
                ["redirect_uri"] = RedirectUri,
                ["code"] = code,
                ["code_verifier"] = session.Verifier,
            },
            cancellationToken
        );
    }

    public Task<HomeComTokens> RefreshTokenAsync(
        string refreshToken,
        CancellationToken cancellationToken = default
    )
    {
        if (string.IsNullOrWhiteSpace(refreshToken))
            throw new HomeComApiException("authentication_required");
        return RequestTokensAsync(
            new()
            {
                ["grant_type"] = "refresh_token",
                ["client_id"] = ClientId,
                ["refresh_token"] = refreshToken,
            },
            cancellationToken
        );
    }

    private string ValidateRedirect(PendingAuthorization session, string redirect)
    {
        if (session.ExpiresAt <= _clock.GetUtcNow())
            throw new HomeComApiException("login_expired");
        var query = ParseQuery(ValidatedRedirect(redirect).Query);
        if (!query.TryGetValue("state", out var state) || state != session.State)
            throw new HomeComApiException("state_mismatch");
        if (query.ContainsKey("error"))
            throw new HomeComApiException("authorization_rejected");
        return query.TryGetValue("code", out var code) && !string.IsNullOrWhiteSpace(code)
            ? code
            : throw new HomeComApiException("invalid_redirect");
    }

    private static Uri ValidatedRedirect(string redirect)
    {
        if (!Uri.TryCreate(redirect, UriKind.Absolute, out var uri))
            throw new HomeComApiException("invalid_redirect");
        if (
            uri.GetLeftPart(UriPartial.Path) != RedirectUri
            || uri.UserInfo.Length != 0
            || !uri.IsDefaultPort
            || uri.Fragment.Length != 0
        )
            throw new HomeComApiException("invalid_redirect");
        return uri;
    }

    private static Dictionary<string, string> ParseQuery(string query)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var part in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var pair = part.Split('=', 2);
            var name = Uri.UnescapeDataString(pair[0].Replace('+', ' '));
            var value = pair.Length == 2 ? Uri.UnescapeDataString(pair[1].Replace('+', ' ')) : "";
            if (!result.TryAdd(name, value))
                throw new HomeComApiException("invalid_redirect");
        }
        return result;
    }

    private async Task<HomeComTokens> RequestTokensAsync(
        Dictionary<string, string> form,
        CancellationToken ct
    )
    {
        // Deliberately no retry: both grant types may consume single-use credentials.
        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            "https://singlekey-id.com/auth/connect/token"
        )
        {
            Content = new FormUrlEncodedContent(form),
        };
        using var response = await Protocol.SendAsync(http, request, ct);
        if (response.StatusCode == System.Net.HttpStatusCode.BadRequest)
            throw new HomeComApiException("authentication_required", response.StatusCode);
        if (!response.IsSuccessStatusCode)
            throw Protocol.Failure(response, _clock);
        var payload = await Protocol.ReadJsonAsync(response, ct);
        return ParseTokens(payload);
    }

    private HomeComTokens ParseTokens(JsonElement payload)
    {
        if (payload.ValueKind != JsonValueKind.Object)
            throw new HomeComApiException("invalid_token_response");
        var access = OptionalString(payload, "access_token");
        if (
            string.IsNullOrWhiteSpace(access)
            || !string.Equals(
                OptionalString(payload, "token_type"),
                "Bearer",
                StringComparison.OrdinalIgnoreCase
            )
        )
            throw new HomeComApiException("invalid_token_response");
        return new HomeComTokens
        {
            AccessToken = access,
            AccessExpiresAt = _clock.GetUtcNow().AddSeconds(ExpirySeconds(payload)),
            RefreshToken = OptionalString(payload, "refresh_token"),
            Scope = OptionalString(payload, "scope"),
        };
    }

    private static long ExpirySeconds(JsonElement payload)
    {
        if (
            !payload.TryGetProperty("expires_in", out var expiry)
            || expiry.ValueKind != JsonValueKind.Number
            || !expiry.TryGetInt64(out var seconds)
        )
            throw new HomeComApiException("invalid_token_response");
        if (seconds <= 0 || seconds > 31536000)
            throw new HomeComApiException("invalid_token_response");
        return seconds;
    }

    private static string? OptionalString(JsonElement value, string name) =>
        value.TryGetProperty(name, out var field) && field.ValueKind == JsonValueKind.String
            ? field.GetString()
            : null;

    private static string RandomValue() => Base64Url(RandomNumberGenerator.GetBytes(32));

    private static string Base64Url(byte[] value) =>
        Convert.ToBase64String(value).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
