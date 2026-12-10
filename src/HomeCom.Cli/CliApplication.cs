using System.Reflection;
using HomeCom.Cli.Auth;
using HomeCom.Cli.Commands;
using HomeCom.Cli.Output;
using HomeCom.Cli.Storage;
using HomeCom.Core;
using Microsoft.Extensions.DependencyInjection;
using Spectre.Console;
using Spectre.Console.Cli;

namespace HomeCom.Cli;

internal static class CliApplication
{
    internal static async Task<int> RunAsync(
        string[] args,
        HttpClient http,
        string storageDirectory,
        Func<string, string?> environment,
        TextReader stdin,
        TextWriter stdout,
        TextWriter stderr,
        bool interactive,
        TimeProvider clock,
        CancellationToken ct,
        INativeTokenKeyStore? native = null
    )
    {
        var (json, commandArgs) = ParseOutputOption(args);

        using var buffer = new StringWriter();
        var console = AnsiConsole.Create(
            new AnsiConsoleSettings
            {
                Ansi = json ? AnsiSupport.No : AnsiSupport.Detect,
                Interactive =
                    json || !interactive ? InteractionSupport.No : InteractionSupport.Detect,
                Out = new AnsiConsoleOutput(json ? buffer : stdout),
            }
        );
        var output = new CommandOutput(json, interactive, stdout, stderr, console, clock);
        var services = new ServiceCollection()
            .AddSingleton(http)
            .AddSingleton(environment)
            .AddSingleton(clock)
            .AddSingleton<INativeTokenKeyStore>(native ?? new NativeTokenKeyStore())
            .AddSingleton(new LocalStore(storageDirectory))
            .AddSingleton(output)
            .AddSingleton<HomeComAuthClient>()
            .AddSingleton<LocalAuth>()
            .AddSingleton<IHomeComTokenProvider, ReadTokenProvider>()
            .AddSingleton<HomeComClient>()
            .AddSingleton<LocalLogin>()
            .AddSingleton(stdin);
        var app = new CommandApp(new Registrar(services));
        Configure(app, console);
        return await ExecuteAsync(app, commandArgs, output, json ? buffer : null, ct);
    }

    private static (bool Json, string[] Args) ParseOutputOption(string[] args)
    {
        var optionEnd = Array.IndexOf(args, "--");
        if (optionEnd < 0)
            optionEnd = args.Length;
        var json = args.Take(optionEnd).Contains("--json", StringComparer.Ordinal);
        return (json, args.Where((arg, index) => arg != "--json" || index >= optionEnd).ToArray());
    }

    private static async Task<int> ExecuteAsync(
        CommandApp app,
        string[] args,
        CommandOutput output,
        StringWriter? help,
        CancellationToken ct
    )
    {
        try
        {
            ConfigurationSettings.ValidateInvocation(args);
            var code = await app.RunAsync(args, ct);
            if (code != 0 && !output.Written)
                return output.Failure(
                    2,
                    new("invalid_arguments", "Invalid command or arguments. See homecom --help.")
                );
            return help is not null && !output.Written
                ? output.Data(new { Text = help.ToString() })
                : code;
        }
        catch (Exception ex)
        {
            return output.Failure(ex);
        }
    }

    private static void Configure(CommandApp app, IAnsiConsole console)
    {
        app.Configure(config =>
        {
            config.SetApplicationName("homecom");
            config.SetApplicationVersion(
                typeof(CliApplication)
                    .Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!
                    .InformationalVersion.Split('+')[0]
            );
            config.ConfigureConsole(console);
            config.PropagateExceptions();
            config.UseStrictParsing();
            config.AddBranch("auth", auth =>
            {
                auth.AddCommand<Login>("login")
                    .WithDescription("Browser PKCE login; never supply a password to this CLI.");
                auth.AddCommand<Commands.Status>("status")
                    .WithDescription("Show local authentication status without network requests.");
                auth.AddCommand<Logout>("logout")
                    .WithDescription("Clear local credentials; does not revoke remote tokens.");
            });
            config.AddBranch("devices", devices =>
            {
                devices.AddCommand<DeviceList>("list").WithDescription("List account gateways.");
                devices
                    .AddCommand<DeviceGet>("get")
                    .WithDescription("Get an explicitly selected gateway.");
            });
            config
                .AddCommand<EnergyCommand>("energy")
                .WithDescription(
                    "Recorded energy: select --date, --month, --year or --lifetime; explicit --device required."
                );
            config
                .AddCommand<SettingsCommand>("settings")
                .WithDescription(
                    "Partial readable configuration; --include-schedules may reveal household routines in JSON/details."
                );
            config
                .AddCommand<CircuitsCommand>("circuits")
                .WithDescription("Discover heating and DHW circuits.");
            config
                .AddCommand<SnapshotCommand>("status")
                .WithDescription("Current system and discovered circuit readings.");
            config
                .AddCommand<InfoCommand>("info")
                .WithDescription(
                    "Explicit installation info; may contain installation identifiers."
                );
            config
                .AddCommand<ResourcesCommand>("resources")
                .WithDescription("Source-backed catalogue; --probe performs bounded live reads.");
            config
                .AddCommand<ResourceGet>("get")
                .WithDescription("Read a validated resource suffix on an explicit gateway.");
        });
    }

    private sealed class Registrar(IServiceCollection services) : ITypeRegistrar
    {
        public void Register(Type service, Type implementation) =>
            services.AddTransient(service, implementation);

        public void RegisterInstance(Type service, object implementation) =>
            services.AddSingleton(service, implementation);

        public void RegisterLazy(Type service, Func<object> factory) =>
            services.AddSingleton(service, _ => factory());

        public ITypeResolver Build() => new Resolver(services.BuildServiceProvider());
    }

    private sealed class Resolver(ServiceProvider provider) : ITypeResolver, IDisposable
    {
        public object? Resolve(Type? type) => type is null ? null : provider.GetService(type);

        public void Dispose() => provider.Dispose();
    }
}
