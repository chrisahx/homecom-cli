namespace HomeCom.Core.Models;

/// <summary>Secret-bearing data. Hosts must encrypt it and must not log it.</summary>
public sealed class HomeComTokens
{
    public required string AccessToken { get; init; }
    public string? RefreshToken { get; init; }
    public required DateTimeOffset AccessExpiresAt { get; init; }
    public string? Scope { get; init; }

    public override string ToString() => "HomeComTokens [redacted]";
}

/// <summary>Transient secret-bearing PKCE session. Never log or put in command arguments.</summary>
public sealed class PendingAuthorization
{
    public required string Verifier { get; init; }
    public required string State { get; init; }
    public required string Nonce { get; init; }
    public required Uri AuthorizationUrl { get; init; }
    public required DateTimeOffset ExpiresAt { get; init; }

    public override string ToString() => "PendingAuthorization [redacted]";
}
