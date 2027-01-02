using System.Globalization;

namespace GeoBasic.Core;

internal static class DateTimeLibrary
{
    private const string DateTimeType = "DateTime";
    private const string DurationType = "Duration";
    private const string IntegerType = "Integer";
    private const string DoubleType = "Double";
    private const string StringType = "String";
    private const string NumberType = "Number";

    private static readonly CultureInfo Culture = CultureInfo.InvariantCulture;
    private static readonly string[] DateFormats = CreateDateFormats();

    private sealed record Signature(string Result, params string[] Parameters);

    private static readonly Dictionary<string, Signature> Signatures = new(StringComparer.OrdinalIgnoreCase)
    {
        ["UtcNow"] = new(DateTimeType),
        ["UtcToday"] = new(DateTimeType),
        ["MakeDate"] = new(DateTimeType, IntegerType, IntegerType, IntegerType),
        ["MakeDateTime"] = new(DateTimeType, IntegerType, IntegerType, IntegerType,
            IntegerType, IntegerType, IntegerType),
        ["ParseDateTime"] = new(DateTimeType, StringType),
        ["FormatDateTime"] = new(StringType, DateTimeType, StringType),
        ["Year"] = new(IntegerType, DateTimeType),
        ["Month"] = new(IntegerType, DateTimeType),
        ["Day"] = new(IntegerType, DateTimeType),
        ["Hour"] = new(IntegerType, DateTimeType),
        ["Minute"] = new(IntegerType, DateTimeType),
        ["Second"] = new(IntegerType, DateTimeType),
        ["DayOfWeek"] = new(IntegerType, DateTimeType),
        ["AddMonths"] = new(DateTimeType, DateTimeType, IntegerType),
        ["AddYears"] = new(DateTimeType, DateTimeType, IntegerType),
        ["Days"] = new(DurationType, NumberType),
        ["Hours"] = new(DurationType, NumberType),
        ["Minutes"] = new(DurationType, NumberType),
        ["Seconds"] = new(DurationType, NumberType),
        ["TotalDays"] = new(DoubleType, DurationType),
        ["TotalHours"] = new(DoubleType, DurationType),
        ["TotalMinutes"] = new(DoubleType, DurationType),
        ["TotalSeconds"] = new(DoubleType, DurationType),
        ["ToTimeZone"] = new(DateTimeType, DateTimeType, StringType),
        ["FromTimeZone"] = new(DateTimeType, DateTimeType, StringType),
        ["LocalTimeZone"] = new(StringType),
        ["ParseDuration"] = new(DurationType, StringType),
        ["FormatDuration"] = new(StringType, DurationType, StringType)
    };

    internal static bool IsBuiltIn(string name) => Signatures.ContainsKey(name);

    internal static string CheckCall(string name, IReadOnlyList<string> argumentTypes, SourceSpan span)
    {
        var signature = Signatures[name];
        if (argumentTypes.Count != signature.Parameters.Length)
            throw new BasicException(span, $"'{name}' expects {signature.Parameters.Length} arguments, but received {argumentTypes.Count}.");

        for (int i = 0; i < signature.Parameters.Length; i++)
        {
            string expected = signature.Parameters[i];
            string actual = argumentTypes[i];
            bool matches = expected == NumberType
                ? actual is IntegerType or DoubleType
                : expected == actual;
            if (!matches)
                throw new BasicException(span, $"'{name}' expects {expected} for argument {i + 1}, but received {actual}." + OptionalValues.Advice(expected, actual));
        }

        return signature.Result;
    }

    internal static object? Invoke(string name, IReadOnlyList<object?> args, SourceSpan span)
    {
        try
        {
            return name.ToUpperInvariant() switch
            {
                "UTCNOW" => DateTimeOffset.UtcNow,
                "UTCTODAY" => new DateTimeOffset(DateTime.UtcNow.Date, TimeSpan.Zero),
                "MAKEDATE" => MakeDate(args, includeTime: false),
                "MAKEDATETIME" => MakeDate(args, includeTime: true),
                "PARSEDATETIME" => ParseDateTime((string)args[0]!, span),
                "FORMATDATETIME" => Date(args[0]).ToString((string)args[1]!, Culture),
                "YEAR" => (long)Date(args[0]).Year,
                "MONTH" => (long)Date(args[0]).Month,
                "DAY" => (long)Date(args[0]).Day,
                "HOUR" => (long)Date(args[0]).Hour,
                "MINUTE" => (long)Date(args[0]).Minute,
                "SECOND" => (long)Date(args[0]).Second,
                "DAYOFWEEK" => IsoDayOfWeek(Date(args[0])),
                "ADDMONTHS" => Date(args[0]).AddMonths(Int32(args[1])),
                "ADDYEARS" => Date(args[0]).AddYears(Int32(args[1])),
                "DAYS" => TimeSpan.FromDays(FiniteNumber(name, args[0], span)),
                "HOURS" => TimeSpan.FromHours(FiniteNumber(name, args[0], span)),
                "MINUTES" => TimeSpan.FromMinutes(FiniteNumber(name, args[0], span)),
                "SECONDS" => TimeSpan.FromSeconds(FiniteNumber(name, args[0], span)),
                "TOTALDAYS" => Duration(args[0]).TotalDays,
                "TOTALHOURS" => Duration(args[0]).TotalHours,
                "TOTALMINUTES" => Duration(args[0]).TotalMinutes,
                "TOTALSECONDS" => Duration(args[0]).TotalSeconds,
                "TOTIMEZONE" => ToTimeZone(Date(args[0]), FindTimeZone(name, (string)args[1]!, span)),
                "FROMTIMEZONE" => FromTimeZone(Date(args[0]), FindTimeZone(name, (string)args[1]!, span), (string)args[1]!, span),
                "LOCALTIMEZONE" => LocalTimeZone(),
                "PARSEDURATION" => ParseDuration((string)args[0]!, span),
                "FORMATDURATION" => Duration(args[0]).ToString((string)args[1]!, Culture),
                _ => throw new InvalidOperationException($"Unknown date/time routine '{name}'.")
            };
        }
        catch (Exception error) when (error is ArgumentException or FormatException or OverflowException)
        {
            throw new BasicException(span, $"'{name}' failed: {error.Message}");
        }
    }

    private static int Int32(object? value) => checked((int)(long)value!);

    private static DateTimeOffset Date(object? value) => ((DateTimeOffset)value!).ToUniversalTime();

    private static TimeSpan Duration(object? value) => (TimeSpan)value!;

    private static DateTimeOffset MakeDate(IReadOnlyList<object?> args, bool includeTime)
    {
        int hour = includeTime ? Int32(args[3]) : 0;
        int minute = includeTime ? Int32(args[4]) : 0;
        int second = includeTime ? Int32(args[5]) : 0;
        return new DateTimeOffset(Int32(args[0]), Int32(args[1]), Int32(args[2]),
            hour, minute, second, TimeSpan.Zero);
    }

    // A DateTime has no time zone of its own. After ToTimeZone it holds the date and time a clock there shows.
    private static DateTimeOffset ToTimeZone(DateTimeOffset moment, TimeZoneInfo zone) =>
        moment + zone.GetUtcOffset(moment);

    private static DateTimeOffset FromTimeZone(DateTimeOffset reading, TimeZoneInfo zone, string name, SourceSpan span)
    {
        var clock = DateTime.SpecifyKind(reading.DateTime, DateTimeKind.Unspecified);
        if (zone.IsInvalidTime(clock))
            throw new BasicException(span, $"FromTimeZone found that {clock.ToString("yyyy-MM-dd HH:mm:ss", Culture)} does not occur in {name}, because the clocks go forward.");
        // When the clocks go back, a time happens twice. The larger offset belongs to the first.
        return reading - (zone.IsAmbiguousTime(clock) ? zone.GetAmbiguousTimeOffsets(clock).Max() : zone.GetUtcOffset(clock));
    }

    private static TimeZoneInfo FindTimeZone(string routine, string name, SourceSpan span)
    {
        try
        {
            if (name == LocalTimeZone())
                return TimeZoneInfo.Local;
            if (name.Length > 0)
                return TimeZoneInfo.FindSystemTimeZoneById(name);
        }
        catch (Exception error) when (error is TimeZoneNotFoundException or InvalidTimeZoneException or
            System.Security.SecurityException or IOException or UnauthorizedAccessException) { }
        string called = Signatures.Keys.First(key => key.Equals(routine, StringComparison.OrdinalIgnoreCase));
        throw new BasicException(span, $"{called} does not know the time zone '{name}'. Use a name such as Europe/London.");
    }

    // Windows has its own names for time zones. Other systems use names such as Europe/London.
    private static string LocalTimeZone()
    {
        string name = TimeZoneInfo.Local.Id;
        return TimeZoneInfo.TryConvertWindowsIdToIanaId(name, out var shared) ? shared : name;
    }

    private static long IsoDayOfWeek(DateTimeOffset date) =>
        date.DayOfWeek == DayOfWeek.Sunday ? 7L : (long)date.DayOfWeek;

    private static double FiniteNumber(string name, object? value, SourceSpan span)
    {
        double number = value is long integer ? integer : (double)value!;
        if (!double.IsFinite(number))
            throw new BasicException(span, $"'{name}' requires a finite number.");
        return number;
    }

    internal static DateTimeOffset ParseDateTime(string text, SourceSpan span)
    {
        // The 'zzz' format accepts some shortened offsets when parsing. The language
        // uses a fixed two-digit hour, colon and two-digit minute for UTC offsets.
        int offset = text.IndexOfAny(['+', '-'], Math.Min(text.Length, 10));
        bool validOffset = offset < 0 ||
            (text.Length - offset == 6 && text[offset + 3] == ':' &&
             char.IsAsciiDigit(text[offset + 1]) && char.IsAsciiDigit(text[offset + 2]) &&
             char.IsAsciiDigit(text[offset + 4]) && char.IsAsciiDigit(text[offset + 5]));
        if (validOffset && DateTimeOffset.TryParseExact(text, DateFormats, Culture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var date))
            return date;

        throw new BasicException(span, "ParseDateTime requires a valid ISO date or date/time.");
    }

    private static string[] CreateDateFormats()
    {
        var formats = new List<string> { "yyyy-MM-dd" };
        const string dateTime = "yyyy-MM-dd'T'HH:mm:ss";

        foreach (var suffix in new[] { string.Empty, "'Z'", "zzz" })
        {
            formats.Add(dateTime + suffix);
            for (int precision = 1; precision <= 7; precision++)
                formats.Add(dateTime + "." + new string('f', precision) + suffix);
        }

        return formats.ToArray();
    }

    private static TimeSpan ParseDuration(string text, SourceSpan span)
    {
        if (TimeSpan.TryParseExact(text, "c", Culture, out var duration))
            return duration;

        throw new BasicException(span, "ParseDuration requires a valid invariant duration.");
    }
}
