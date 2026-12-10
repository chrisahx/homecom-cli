using System.Globalization;

namespace HomeCom.Core;

/// <summary>A validated provider calendar period. A selected timezone is not a verified device timezone.</summary>
public sealed record EnergyPeriod
{
    public string Selector { get; private init; } = "";
    public string Interval { get; private init; } = "";
    public string Kind { get; private init; } = "";
    public string Resolution { get; private init; } = "";
    public string? Timezone { get; private init; }
    public string TimezoneSource { get; private init; } = "unknown";
    public bool DeviceTimezoneVerified => false;
    public string TemporalState { get; private init; } = "unknown";
    public DateOnly? Date { get; private init; }

    private EnergyPeriod() { }

    public static EnergyPeriod Create(
        string? date = null,
        string? month = null,
        string? year = null,
        bool lifetime = false,
        string? resolution = null,
        string? timezone = null,
        string timezoneSource = "option",
        TimeProvider? timeProvider = null
    )
    {
        ValidateSelectors([date, month, year], lifetime);
        ValidateOptions(date, lifetime, resolution, timezone);
        var today = CalendarToday(timezone, timeProvider ?? TimeProvider.System);
        var selector = date ?? month ?? year ?? "lifetime";
        var kind = SelectKind(date, month, year);
        var start = ResolveStart(selector, kind, today);
        var interval = start?.ToString(Format(kind), CultureInfo.InvariantCulture) ?? "lifetime";
        return new EnergyPeriod
        {
            Selector = selector,
            Interval = interval,
            Kind = kind,
            Resolution = resolution ?? "auto",
            Timezone = timezone,
            TimezoneSource = timezone is null ? "unknown" : timezoneSource,
            TemporalState = PeriodState(interval, kind, today),
            Date = start,
        };
    }

    private static void ValidateSelectors(string?[] selectors, bool lifetime)
    {
        if (selectors.Count(v => v is not null) + Convert.ToInt32(lifetime) != 1)
            throw new ArgumentException(
                "Require exactly one of --date, --month, --year, --lifetime."
            );
    }

    private static void ValidateOptions(
        string? date,
        bool lifetime,
        string? resolution,
        string? timezone
    )
    {
        if (date is null && resolution is not null)
            throw new ArgumentException("Resolution is valid only for --date.");
        if (lifetime && timezone is not null)
            throw new ArgumentException("Timezone is not valid for lifetime counters.");
        if (resolution is not (null or "auto" or "hourly" or "daily"))
            throw new ArgumentException("Invalid resolution.");
    }

    private static string SelectKind(string? date, string? month, string? year)
    {
        if (date is not null)
            return "day";
        if (month is not null)
            return "month";
        return year is not null ? "year" : "lifetime";
    }

    private static DateOnly? CalendarToday(string? timezone, TimeProvider clock)
    {
        if (timezone is null)
            return null;
        try
        {
            if (!TimeZoneInfo.TryConvertIanaIdToWindowsId(timezone, out _))
                throw new ArgumentException("Use an available IANA timezone.");
            var zone = TimeZoneInfo.FindSystemTimeZoneById(timezone);
            return DateOnly.FromDateTime(
                TimeZoneInfo.ConvertTime(clock.GetUtcNow(), zone).DateTime
            );
        }
        catch (TimeZoneNotFoundException)
        {
            throw new ArgumentException("Unknown or unavailable timezone.");
        }
        catch (InvalidTimeZoneException)
        {
            throw new ArgumentException("Unknown or unavailable timezone.");
        }
    }

    private static DateOnly? ResolveStart(string selector, string kind, DateOnly? today)
    {
        if (kind == "lifetime")
            return null;
        if (selector is not ("today" or "yesterday"))
            return ParseAbsolute(selector, kind);
        if (today is null)
            throw new ArgumentException("Relative dates require --timezone or HOMECOM_TIME_ZONE.");
        return selector == "today" ? today : today.Value.AddDays(-1);
    }

    private static DateOnly ParseAbsolute(string selector, string kind)
    {
        var suffix = kind switch
        {
            "month" => "-01",
            "year" => "-01-01",
            _ => "",
        };
        if (
            !DateOnly.TryParseExact(
                selector + suffix,
                "yyyy-MM-dd",
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out var parsed
            )
            || parsed.ToString(Format(kind), CultureInfo.InvariantCulture) != selector
        )
            throw new ArgumentException("Use a valid YYYY-MM-DD, YYYY-MM or YYYY selector.");
        return parsed;
    }

    private static string Format(string kind) =>
        kind switch
        {
            "day" => "yyyy-MM-dd",
            "month" => "yyyy-MM",
            _ => "yyyy",
        };

    private static string PeriodState(string interval, string kind, DateOnly? today)
    {
        if (kind == "lifetime" || today is null)
            return "unknown";
        var current = today.Value.ToString(Format(kind), CultureInfo.InvariantCulture);
        var order = string.CompareOrdinal(interval, current);
        if (order < 0)
            return "ended";
        return order == 0 ? "current" : "future";
    }
}
