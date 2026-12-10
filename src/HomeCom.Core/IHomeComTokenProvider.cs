namespace HomeCom.Core;

/// <summary>Host-owned persistence and renewal coordination. Compare the rejected token after taking the host's lock.</summary>
public interface IHomeComTokenProvider
{
    ValueTask<string> GetAccessTokenAsync(CancellationToken cancellationToken = default);
    ValueTask<string> RenewAccessTokenAsync(
        string rejectedAccessToken,
        CancellationToken cancellationToken = default
    );
}
