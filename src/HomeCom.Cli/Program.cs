using HomeCom.Cli;

using var cancel = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cancel.Cancel();
};
using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
{
    Timeout = TimeSpan.FromSeconds(60),
};
var directory = Environment.GetEnvironmentVariable("HOMECOM_DATA_DIR")
    ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "homecom"
    );
return await CliApplication.RunAsync(
    args,
    http,
    directory,
    Environment.GetEnvironmentVariable,
    Console.In,
    Console.Out,
    Console.Error,
    !Console.IsInputRedirected && !Console.IsOutputRedirected,
    TimeProvider.System,
    cancel.Token
);
