using HomeCom.Cli.Auth;
using HomeCom.Cli.Output;
using Spectre.Console;
using Spectre.Console.Cli;

namespace HomeCom.Cli.Commands;

internal sealed class Login(LocalLogin login, CommandOutput output, TextReader stdin)
    : AsyncCommand<LoginSettings>
{
    public override async Task<int> ExecuteAsync(
        CommandContext context,
        LoginSettings settings,
        CancellationToken ct
    )
    {
        ValidateMode(settings);
        if (settings.Complete)
            return await CompleteFromStdinAsync(ct);
        var started = await login.StartAsync(ct);
        if (settings.Start)
            return output.Data(started);
        return await CompleteInteractivelyAsync(started, ct);
    }

    private void ValidateMode(LoginSettings settings)
    {
        if (settings.Start && settings.Complete)
            throw new InvalidArgumentsException("Choose only one of --start and --complete.");
        if (!output.Interactive && !settings.Start && !settings.Complete)
            throw new InvalidArgumentsException(
                "Noninteractive/JSON login requires --start or --complete. Redirects are read from stdin, never arguments."
            );
    }

    private async Task<int> CompleteFromStdinAsync(CancellationToken ct)
    {
        if (ReferenceEquals(stdin, System.Console.In) && !System.Console.IsInputRedirected)
            throw new InvalidArgumentsException(
                "--complete requires redirected stdin so a terminal cannot echo the redirect."
            );
        var redirect = await stdin.ReadLineAsync(ct);
        if (string.IsNullOrWhiteSpace(redirect) || redirect.Length > 16384)
            throw new InvalidArgumentsException("Supply one redirect URL line through stdin.");
        return output.Data(await login.CompleteAsync(redirect, ct));
    }

    private async Task<int> CompleteInteractivelyAsync(LoginStart started, CancellationToken ct)
    {
        foreach (var warning in started.Warnings ?? Array.Empty<LoginWarning>())
            output.Console.WriteLine(warning.Message);
        output.Console.WriteLine("Open this URL in a browser (also works on another machine):");
        output.Console.Write(new Text(started.AuthorizationUrl.AbsoluteUri + Environment.NewLine));
        output.Console.WriteLine(
            "In browser developer tools, enable Preserve log in Network, sign in, and copy the failed custom-scheme redirect URL. Paste it below; input is hidden. Never save the redirect in logs or agent memory."
        );
        var response = await output.Console.PromptAsync(
            new TextPrompt<string>("Redirect URL:").Secret(null),
            ct
        );
        return output.Data(await login.CompleteAsync(response, ct));
    }
}

internal sealed class Status(LocalAuth auth, CommandOutput output) : AsyncCommand<Settings>
{
    public override async Task<int> ExecuteAsync(
        CommandContext context,
        Settings settings,
        CancellationToken ct
    ) => output.Data(await auth.StatusAsync(ct));
}

internal sealed class Logout(LocalAuth auth, CommandOutput output) : AsyncCommand<Settings>
{
    public override async Task<int> ExecuteAsync(
        CommandContext context,
        Settings settings,
        CancellationToken ct
    ) => output.Data(new { status = await auth.LogoutAsync(ct), remoteRevocation = false });
}
