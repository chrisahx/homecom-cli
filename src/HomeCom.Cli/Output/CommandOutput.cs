using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using HomeCom.Cli.Auth;
using HomeCom.Cli.Storage;
using HomeCom.Core;
using Spectre.Console;
using Spectre.Console.Cli;

namespace HomeCom.Cli.Output;

internal sealed record CliError(
    string Code,
    string Message,
    int? HttpStatus = null,
    double? RetryAfterSeconds = null
);

internal sealed class InvalidArgumentsException(string message) : Exception(message);

internal sealed class CommandOutput(
    bool json,
    bool interactive,
    TextWriter stdout,
    TextWriter stderr,
    IAnsiConsole console,
    TimeProvider? timeProvider = null
)
{
    private static readonly JsonSerializerOptions Wire = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };
    internal bool Interactive => !json && interactive;
    internal IAnsiConsole Console => console;
    internal bool Written { get; private set; }

    internal int Data<T>(T data)
    {
        Written = true;
        if (json)
            stdout.WriteLine(
                JsonSerializer.Serialize(
                    new
                    {
                        data,
                        meta = new
                        {
                            observedAt = (timeProvider ?? TimeProvider.System).GetUtcNow(),
                        },
                    },
                    Wire
                )
            );
        else
            HumanData(JsonSerializer.SerializeToElement(data, Wire));
        return 0;
    }

    internal int Aggregate<T>(
        T data,
        IReadOnlyList<ResourceReadResult> resources,
        bool usable,
        Action? human = null,
        bool executionFailed = false
    )
    {
        var code = AggregateExit(resources, usable);
        if (executionFailed && code != 3)
            code = 1;
        CliError? error =
            code == 0
                ? null
                : new(
                    code == 3 ? "authentication_or_permission_failure" : "read_incomplete",
                    "No usable data or the read could not complete; inspect retained resource outcomes."
                );
        Written = true;
        if (json)
            stdout.WriteLine(
                JsonSerializer.Serialize(
                    new
                    {
                        data,
                        meta = new
                        {
                            observedAt = (timeProvider ?? TimeProvider.System).GetUtcNow(),
                            resourcesComplete = !executionFailed
                                && resources.All(r => r.Outcome == "success"),
                        },
                        error,
                    },
                    Wire
                )
            );
        else
        {
            if (human is null)
                HumanData(JsonSerializer.SerializeToElement(data, Wire));
            else
                human();
            if (resources.Any(r => r.Outcome != "success"))
                stderr.WriteLine(
                    "Warning: partial resource availability; inspect per-resource outcomes."
                );
            if (error is not null)
                stderr.WriteLine(error.Message);
        }
        return code;
    }

    private static int AggregateExit(IReadOnlyList<ResourceReadResult> resources, bool usable)
    {
        if (
            resources.Any(r =>
                r.Outcome == "authentication_required"
                || r.BatchFailure && r.Outcome == "permission_denied"
            )
        )
            return 3;
        if (resources.Any(r => r.BatchFailure))
            return 1;
        if (!usable && resources.Count > 0 && resources.All(r => r.Outcome == "permission_denied"))
            return 3;
        var commandFailures = new[]
        {
            "cancelled",
            "transport_failure",
            "timeout",
            "upstream_failure",
            "cloud_failure",
            "rate_limited",
            "invalid_response",
            "malformed_response",
            "missing_response",
            "duplicate_response",
            "unexpected_response",
            "limit_exceeded",
        };
        return
            !usable
            || resources.Any(r => commandFailures.Contains(r.Outcome, StringComparer.Ordinal))
            ? 1
            : 0;
    }

    internal int Failure(int exitCode, CliError error)
    {
        Written = true;
        if (json)
            stdout.WriteLine(JsonSerializer.Serialize(new { error }, Wire));
        else
            stderr.WriteLine($"{error.Code}: {error.Message}");
        return exitCode;
    }

    internal int Failure(Exception ex) =>
        ex switch
        {
            InvalidArgumentsException error => Failure(2, new("invalid_arguments", error.Message)),
            ArgumentException or CommandParseException or CommandRuntimeException => Failure(
                2,
                new("invalid_arguments", "Invalid command or arguments. See homecom --help.")
            ),
            LoginRequiredException error => Failure(
                3,
                new("authentication_required", error.Message)
            ),
            HomeComApiException error => Failure(
                error.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden
                || error.Category
                    is "authentication_required"
                        or "login_expired"
                        or "state_mismatch"
                        or "authorization_rejected"
                        or "invalid_redirect"
                    ? 3
                    : 1,
                new(
                    error.Category,
                    error.Message,
                    (int?)error.StatusCode,
                    error.RetryAfter?.TotalSeconds
                )
            ),
            OperationCanceledException => Failure(
                1,
                new("cancelled", "The operation was cancelled.")
            ),
            LocalStorageException error => Failure(1, new("local_state_error", error.Guidance)),
            IOException or UnauthorizedAccessException => Failure(
                1,
                new(
                    "local_state_error",
                    "Could not access local state. Check permissions and other running HomeCom commands."
                )
            ),
            _ => Failure(
                1,
                new("unexpected_failure", "The command could not complete. Check local setup.")
            ),
        };

    private void HumanData(JsonElement data)
    {
        if (data.ValueKind != JsonValueKind.Object)
        {
            console.Write(new Text(Clean(data.ToString()) + Environment.NewLine));
            return;
        }
        var table = new Table().Border(TableBorder.Simple).AddColumn("Field").AddColumn("Value");
        foreach (var field in data.EnumerateObject())
            table.AddRow(new Text(Clean(field.Name)), new Text(Clean(field.Value.ToString())));
        console.Write(table);
    }

    private static string Clean(string value) =>
        string.Concat(value.Where(c => !char.IsControl(c)));
}
