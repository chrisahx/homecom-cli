using HomeCom.Core;

namespace HomeCom.Cli.Auth;

/// <summary>Translate local login state into Core's safe read-failure contract so aggregates retain earlier batches.</summary>
internal sealed class ReadTokenProvider(LocalAuth auth) : IHomeComTokenProvider
{
    public ValueTask<string> GetAccessTokenAsync(CancellationToken cancellationToken = default) =>
        TranslateAsync(() => auth.GetAccessTokenAsync(cancellationToken));

    public ValueTask<string> RenewAccessTokenAsync(
        string rejectedAccessToken,
        CancellationToken cancellationToken = default
    ) => TranslateAsync(() => auth.RenewAccessTokenAsync(rejectedAccessToken, cancellationToken));

    private static async ValueTask<string> TranslateAsync(Func<ValueTask<string>> read)
    {
        try
        {
            return await read();
        }
        catch (LoginRequiredException)
        {
            throw new HomeComApiException("authentication_required");
        }
    }
}
