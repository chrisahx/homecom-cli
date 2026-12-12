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
                // CI enrichers can re-enable ANSI after the explicit setting above.
                // JSON output must stay plain regardless of the host environment.
                Enrichment = new ProfileEnrichment { UseDefaultEnrichers = !json },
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
            config.SetHelpProvider(new HomeComHelpProvider(config.Settings));
            config.AddExample("devices", "list");
            config.AddExample("status", "--device", "<gateway-id>");
            config.PropagateExceptions();
            config.UseStrictParsing();
            config.AddBranch("auth", auth =>
            {
                auth.SetDescription("Manage browser sign-in and local credentials.");
                auth.AddCommand<Login>("login")
                    .WithDescription(
                        "Sign in through a browser; never supply a password to this CLI."
                    )
                    .WithExample("auth", "login")
                    .WithExample("auth", "login", "--start", "--json")
                    .WithExample("auth", "login", "--complete", "--json");
                auth.AddCommand<Commands.Status>("status")
                    .WithDescription(
                        "Show local authentication status without network requests or exposing tokens."
                    )
                    .WithExample("auth", "status", "--json");
                auth.AddCommand<Logout>("logout")
                    .WithDescription(
                        "Clear local credentials and pending login; does not revoke remote tokens."
                    )
                    .WithExample("auth", "logout");
            });
            config.AddBranch("devices", devices =>
            {
                devices.SetDescription("Find account gateways and inspect their details.");
                devices
                    .AddCommand<DeviceList>("list")
                    .WithDescription(
                        "List account gateways and their IDs for use with --device or 'devices get'."
                    )
                    .WithExample("devices", "list");
                devices
                    .AddCommand<DeviceGet>("get")
                    .WithDescription("Show details for one gateway selected by its gateway ID.")
                    .WithExample("devices", "get", "<gateway-id>");
            });
            config
                .AddCommand<EnergyCommand>("energy")
                .WithDescription("Read recorded energy for one gateway and a selected period.")
                .WithExample(
                    "energy",
                    "--date",
                    "yesterday",
                    "--timezone",
                    "Europe/Stockholm",
                    "--device",
                    "<gateway-id>"
                )
                .WithExample("energy", "--month", "2026-12", "--device", "<gateway-id>")
                .WithExample("energy", "--year", "2026", "--device", "<gateway-id>")
                .WithExample("energy", "--lifetime", "--device", "<gateway-id>");
            config
                .AddCommand<SettingsCommand>("settings")
                .WithDescription(
                    "Read partial configuration without changing settings; schedules excluded by default."
                )
                .WithExample("settings", "--device", "<gateway-id>")
                .WithExample(
                    "settings",
                    "--section",
                    "heating",
                    "--include-schedules",
                    "--details",
                    "--device",
                    "<gateway-id>"
                );
            config
                .AddCommand<CircuitsCommand>("circuits")
                .WithDescription(
                    "Discover heating and domestic hot-water circuits for one gateway."
                )
                .WithExample("circuits", "--device", "<gateway-id>");
            config
                .AddCommand<SnapshotCommand>("status")
                .WithDescription(
                    "Read current system and discovered circuit readings, including partial availability."
                )
                .WithExample("status", "--device", "<gateway-id>");
            config
                .AddCommand<InfoCommand>("info")
                .WithDescription(
                    "Read installation information; output may contain installation identifiers."
                )
                .WithExample("info", "--device", "<gateway-id>");
            config
                .AddCommand<ResourcesCommand>("resources")
                .WithDescription(
                    "Show an offline resource catalogue; use --probe for bounded live reads."
                )
                .WithExample("resources", "--device", "<gateway-id>")
                .WithExample("resources", "--probe", "--device", "<gateway-id>");
            config
                .AddCommand<ResourceGet>("get")
                .WithDescription(
                    "Read one diagnostic resource on an explicitly selected gateway using GET only."
                )
                .WithExample("get", "/system/info", "--device", "<gateway-id>");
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
