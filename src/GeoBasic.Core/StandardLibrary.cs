using System.Globalization;
using System.Text;

namespace GeoBasic.Core;

/// <summary>The signatures and execution of the language's built-in routines.</summary>
internal static class StandardLibrary
{
    private const string Numeric = "Number";
    private const string Scalar = "Scalar";
    private const string ScalarOrEnum = "Scalar or enum";
    private const string TextConvertible = "Scalar, enum, DateTime or Duration";
    private const string StringOrArray = "String or array";
    private static readonly CultureInfo Culture = CultureInfo.InvariantCulture;
    private static readonly Encoding Utf8 = new UTF8Encoding(false, true);

    private sealed record Signature(string Result, params string[] Parameters);

    private static readonly Dictionary<string, Signature> Signatures = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Len"] = new("Integer", StringOrArray),
        ["Left"] = new("String", "String", "Integer"),
        ["Right"] = new("String", "String", "Integer"),
        ["Mid"] = new("String", "String", "Integer", "Integer"),
        ["Trim"] = new("String", "String"),
        ["UCase"] = new("String", "String"),
        ["LCase"] = new("String", "String"),
        ["InStr"] = new("Integer", "String", "String"),
        ["InStrAny"] = new("Integer", "String", "String", "Integer"),
        ["InStrNotAny"] = new("Integer", "String", "String", "Integer"),
        ["Replace"] = new("String", "String", "String", "String"),
        ["RegexMatch"] = new(PatternLibrary.MatchResultType, "String", "String"),
        ["RegexReplace"] = new("String", "String", "String", "String"),
        ["GlobMatch"] = new("Boolean", "String", "String"),
        ["URLEncode"] = new("String", "String"),
        ["URLDecode"] = new("String", "String"),
        ["CharCode"] = new("Integer", "String"),
        ["CharFromCode"] = new("String", "Integer"),
        ["CharIsLetter"] = new("Boolean", "String"),
        ["CharIsDigit"] = new("Boolean", "String"),
        ["CharIsWhitespace"] = new("Boolean", "String"),
        ["ToInt"] = new("Integer", ScalarOrEnum),
        ["ToDecimal"] = new("Decimal", "Integer, String or Decimal?"),
        ["ToDbl"] = new("Double", Scalar),
        ["ToBool"] = new("Boolean", Scalar),
        ["ToStr"] = new("String", TextConvertible),
        ["Abs"] = new(Numeric, Numeric),
        ["Min"] = new(Numeric, Numeric, Numeric),
        ["Max"] = new(Numeric, Numeric, Numeric),
        ["Sqrt"] = new("Double", Numeric),
        ["Round"] = new("Double", Numeric),
        ["Floor"] = new("Double", Numeric),
        ["Ceiling"] = new("Double", Numeric),
        ["FormatNumber"] = new("String", Numeric, "String"),
        ["RandomInteger"] = new("Integer", "Integer", "Integer"),
        ["RandomDouble"] = new("Double"),
        ["RandomBytes"] = new("BinaryData", "Integer"),
        ["ReadLine"] = new("String"),
        ["XmlParseEvents"] = new(XmlEvents.EventList, "String"),
        ["XmlReadEvents"] = new(XmlEvents.EventList, "String"),
        ["XmlEventsText"] = new("String", XmlEvents.EventList, "Boolean"),
        ["ReadText"] = new("String", "String"),
        ["WriteText"] = new("Void", "String", "String"),
        ["FileExists"] = new("Boolean", "String"),
        ["FullPath"] = new("String", "String"),
        ["ModuleFile"] = new("String", "String"),
        ["CheckFile"] = new("Void", "String"),
        ["CompileFile"] = new("Void", "String", "String"),
        ["Environment"] = new("String?", "String"),
        ["SetEnvironment"] = new("Void", "String", "String?"),
        // CheckValueOr accepts an Integer? as well.
        ["ValueOr"] = new("String", "String?", "String"),
        ["Arguments"] = new("String[]"),
        ["SetExitCode"] = new("Void", "Integer"),
        ["Today"] = new("String"),
        ["Now"] = new("String")
    };

    internal static bool IsBuiltIn(string name) => Signatures.ContainsKey(name) ||
        CollectionLibrary.IsBuiltIn(name) || DateTimeLibrary.IsBuiltIn(name) || StructuredFileLibrary.IsBuiltIn(name) || FileSystemLibrary.IsBuiltIn(name) ||
        HttpLibrary.IsBuiltIn(name) || BinaryLibrary.IsBuiltIn(name) || ProgramLibrary.IsBuiltIn(name) || IsTypedJsonBuiltin(name) || OptionalLibraryModules.IsRoutine(name);

    // Resolve a user-declared routine before consulting this classification.
    // Format conversions, authentication helpers and in-memory JSON/CSV remain ordinary values.
    internal static bool IsExternalOperation(string name)
    {
        string operation = name.ToUpperInvariant();
        return operation is "READLINE" or "XMLREADEVENTS" or "READTEXT" or "WRITETEXT" or "FILEEXISTS" or "READBINARY" or
            "CHECKFILE" or "COMPILEFILE" or "MODULEFILE" or "SETEXITCODE" or "SETENVIRONMENT" ||
            ProgramLibrary.IsBuiltIn(name) || StructuredFileLibrary.IsExternalOperation(operation) || FileSystemLibrary.IsExternalOperation(operation) ||
            (HttpLibrary.IsBuiltIn(name) && operation is not ("HTTPBASICAUTH" or "HTTPBEARERAUTH")) ||
            (OptionalLibraryModules.IsInferenceRoutine(name) && InferenceLibrary.IsExternalOperation(name)) ||
            (OptionalLibraryModules.IsMapRoutine(name) && MapLibrary.IsExternalOperation(name)) ||
            OptionalLibraryModules.IsCredentialRoutine(name);
    }

    // Typed JSON calls require the current execution's declarations and are bound
    // by TypeChecker and implemented by Interpreter.Execution.
    internal static bool IsTypedJsonBuiltin(string name) =>
        name.Equals("JsonSerialize", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("JsonDeserialize", StringComparison.OrdinalIgnoreCase);

    internal static string CheckCall(string name, IReadOnlyList<string> argumentTypes, SourceSpan span,
        Func<string, bool> isEnum, Func<string, string, bool> isAssignable)
    {
        if (CollectionLibrary.IsBuiltIn(name))
            return CollectionLibrary.CheckCall(name, argumentTypes, span, isAssignable);
        if (DateTimeLibrary.IsBuiltIn(name))
            return DateTimeLibrary.CheckCall(name, argumentTypes, span);
        if (StructuredFileLibrary.IsBuiltIn(name))
            return StructuredFileLibrary.CheckCall(name, argumentTypes, span);
        if (FileSystemLibrary.IsBuiltIn(name))
            return FileSystemLibrary.CheckCall(name, argumentTypes, span);

        if (HttpLibrary.IsBuiltIn(name))
            return HttpLibrary.CheckCall(name, argumentTypes, span);
        if (BinaryLibrary.IsBuiltIn(name))
            return BinaryLibrary.CheckCall(name, argumentTypes, span);
        if (ProgramLibrary.IsBuiltIn(name))
            return ProgramLibrary.CheckCall(name, argumentTypes, span);
        if (OptionalLibraryModules.IsMathRoutine(name))
            return MathLibrary.CheckCall(name, argumentTypes, span);
        if (OptionalLibraryModules.IsInferenceRoutine(name))
            return InferenceLibrary.CheckCall(name, argumentTypes, span);
        if (OptionalLibraryModules.IsMapRoutine(name))
            return MapLibrary.CheckCall(name, argumentTypes, span);
        if (OptionalLibraryModules.IsCredentialRoutine(name))
            return CredentialLibrary.CheckCall(name, argumentTypes, span);

        if (name.Equals("ValueOr", StringComparison.OrdinalIgnoreCase))
            return OptionalValues.CheckValueOr(name, argumentTypes, span);

        if (name.Equals("ToDecimal", StringComparison.OrdinalIgnoreCase))
        {
            if (argumentTypes.Count == 1 && argumentTypes[0] is "Integer" or "String" or "Decimal" or "Decimal?")
                return "Decimal";
            throw new BasicException(span, "ToDecimal expects an Integer, String, Decimal or Decimal?.");
        }

        var signature = Signatures[name];
        if (argumentTypes.Count >= 1 && argumentTypes[0] == "Decimal")
        {
            switch (name.ToUpperInvariant())
            {
                case "TOINT": case "TODBL": case "TOSTR": case "FORMATNUMBER":
                    signature = new Signature(signature.Result, ["Decimal", .. signature.Parameters.Skip(1)]);
                    break;
                case "ROUND":
                    if (argumentTypes.Count == 1 || argumentTypes.Count == 2 && argumentTypes[1] == "Integer")
                        return "Decimal";
                    throw new BasicException(span, "Round expects a Decimal and optional Integer scale.");
            }
        }
        bool rounding = name.Equals("Round", StringComparison.OrdinalIgnoreCase);
        bool optionalSecond = rounding || name.Equals("FullPath", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("Environment", StringComparison.OrdinalIgnoreCase);
        if (optionalSecond && argumentTypes.Count == 2)
            signature = rounding ? new Signature("Double", Numeric, "Integer") : new Signature("String", "String", "String");
        else if (optionalSecond && argumentTypes.Count != 1)
            throw new BasicException(span, $"'{name}' expects 1 or 2 arguments, but received {argumentTypes.Count}.");

        bool pattern = name.Equals("RegexMatch", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("RegexReplace", StringComparison.OrdinalIgnoreCase) || name.Equals("GlobMatch", StringComparison.OrdinalIgnoreCase);
        if (pattern && argumentTypes.Count == signature.Parameters.Length + 1)
            signature = new Signature(signature.Result, [.. signature.Parameters, "Boolean"]);
        else if (pattern && argumentTypes.Count != signature.Parameters.Length)
            throw new BasicException(span, $"'{name}' expects {signature.Parameters.Length} or {signature.Parameters.Length + 1} arguments, but received {argumentTypes.Count}.");

        if (argumentTypes.Count != signature.Parameters.Length)
            throw new BasicException(span, $"'{name}' expects {signature.Parameters.Length} arguments, but received {argumentTypes.Count}.");

        for (int index = 0; index < argumentTypes.Count; index++)
        {
            var expected = signature.Parameters[index];
            var actual = argumentTypes[index];
            bool matches = expected switch
            {
                Numeric => IsNumeric(actual),
                Scalar => IsScalar(actual),
                ScalarOrEnum => IsScalar(actual) || isEnum(actual),
                TextConvertible => IsScalar(actual) || isEnum(actual) || actual is "DateTime" or "Duration",
                StringOrArray => actual == "String" || actual.EndsWith("[]", StringComparison.Ordinal),
                "String?" => actual is "String" or "String?" or "Nothing",
                _ => expected == actual
            };
            if (!matches)
                throw new BasicException(span, $"'{name}' expects {expected} for argument {index + 1}, but received {actual}." + OptionalValues.Advice(expected, actual));
        }

        return signature.Result == Numeric
            ? argumentTypes.Contains("Double") ? "Double" : "Integer"
            : signature.Result;
    }

    private static bool IsNumeric(string type) => type is "Integer" or "Double";
    private static bool IsScalar(string type) => IsNumeric(type) || type is "Boolean" or "String" or "Integer?" or "String?";

    internal static object? Invoke(string name, IReadOnlyList<object?> arguments, SourceSpan span,
        TextReader input, CancellationToken cancellationToken = default, BasicCommand? command = null,
        ProgramEnvironment? environment = null)
    {
        try
        {
            if (CollectionLibrary.IsBuiltIn(name))
                return CollectionLibrary.Invoke(name, arguments, span);
            if (DateTimeLibrary.IsBuiltIn(name))
                return DateTimeLibrary.Invoke(name, arguments, span);
            if (StructuredFileLibrary.IsBuiltIn(name))
                return StructuredFileLibrary.Invoke(name, arguments, span);
#if GEOBASIC_BROWSER
            // Resolve the full language during verification. Only dispatch the
            // in-memory worker profile here. Unavailable services fail at the call site.
            if (OptionalLibraryModules.IsMapRoutine(name))
                return MapLibrary.Invoke(name, arguments, span);
#else
            if (FileSystemLibrary.IsBuiltIn(name))
                return FileSystemLibrary.Invoke(name, arguments, span);
            if (HttpLibrary.IsBuiltIn(name))
                return HttpLibrary.Invoke(name, arguments, span, cancellationToken);
            if (BinaryLibrary.IsBuiltIn(name))
                return BinaryLibrary.Invoke(name, arguments, span);
            if (ProgramLibrary.IsBuiltIn(name))
                return ProgramLibrary.Invoke(name, arguments, span, cancellationToken, environment);
            if (OptionalLibraryModules.IsMathRoutine(name))
                return MathLibrary.Invoke(name, arguments, span, cancellationToken);
            if (OptionalLibraryModules.IsInferenceRoutine(name))
                return InferenceLibrary.Invoke(name, arguments, span, cancellationToken);
            if (OptionalLibraryModules.IsMapRoutine(name))
                return MapLibrary.Invoke(name, arguments, span);
            if (OptionalLibraryModules.IsCredentialRoutine(name))
                return CredentialLibrary.Invoke(name, arguments, span, cancellationToken);
#endif

            return name.ToUpperInvariant() switch
            {
                "LEN" => Length(arguments[0], span),
                "LEFT" => Left(Text(arguments[0]), (long)arguments[1]!, span),
                "RIGHT" => Right(Text(arguments[0]), (long)arguments[1]!, span),
                "MID" => Mid(Text(arguments[0]), (long)arguments[1]!, (long)arguments[2]!, span),
                "TRIM" => Text(arguments[0]).Trim(),
                "UCASE" => Text(arguments[0]).ToUpperInvariant(),
                "LCASE" => Text(arguments[0]).ToLowerInvariant(),
                "INSTR" => InStr(Text(arguments[0]), Text(arguments[1])),
                "INSTRANY" => InStrAny(Text(arguments[0]), Text(arguments[1]), (long)arguments[2]!, span),
                "INSTRNOTANY" => InStrNotAny(Text(arguments[0]), Text(arguments[1]), (long)arguments[2]!, span),
                "REPLACE" => Replace(name, Text(arguments[0]), Text(arguments[1]), Text(arguments[2]), span),
                "URLENCODE" => UrlText.Encode(Text(arguments[0]), span),
                "URLDECODE" => UrlText.Decode(Text(arguments[0]), span),
                "CHARCODE" => CharCode(Text(arguments[0]), span),
                "CHARFROMCODE" => CharFromCode((long)arguments[0]!, span),
                "CHARISLETTER" => CharIsLetter(Text(arguments[0]), span),
                "CHARISDIGIT" => CharIsDigit(Text(arguments[0]), span),
                "CHARISWHITESPACE" => CharIsWhitespace(Text(arguments[0]), span),
                "TOINT" => ToInteger(arguments[0], span),
                "TODECIMAL" => DecimalSupport.Convert(arguments[0], span),
                "TODBL" => ToDouble(arguments[0], span),
                "TOBOOL" => ToBoolean(arguments[0], span),
                "TOSTR" => Format(arguments[0]),
                "ABS" => Absolute(arguments[0]),
                "MIN" => Extremum(arguments[0], arguments[1], minimum: true),
                "MAX" => Extremum(arguments[0], arguments[1], minimum: false),
                "SQRT" => SquareRoot(arguments[0], span),
                "ROUND" when arguments[0] is decimal exact =>
                    DecimalSupport.Round(exact, arguments.Count == 2 ? (long)arguments[1]! : 0, span),
                "ROUND" => arguments.Count == 2 ? Round(Number(arguments[0]), (long)arguments[1]!, span)
                    : Math.Round(Number(arguments[0]), MidpointRounding.ToEven),
                "FORMATNUMBER" => FormatNumber(arguments[0]!, Text(arguments[1]), span),
                "RANDOMINTEGER" => RandomValues.Integer((long)arguments[0]!, (long)arguments[1]!, span),
                "RANDOMDOUBLE" => RandomValues.Double(),
#if !GEOBASIC_BROWSER
                "RANDOMBYTES" => RandomValues.Bytes((long)arguments[0]!, span),
#endif
                "REGEXMATCH" => PatternLibrary.Find((string)arguments[0]!, (string)arguments[1]!, arguments.Count == 3 && (bool)arguments[2]!, span),
                "REGEXREPLACE" => PatternLibrary.Replace((string)arguments[0]!, (string)arguments[1]!, (string)arguments[2]!,
                    arguments.Count == 4 && (bool)arguments[3]!, span, cancellationToken),
                "GLOBMATCH" => PatternLibrary.Glob((string)arguments[0]!, (string)arguments[1]!, arguments.Count == 3 && (bool)arguments[2]!, span),
                "VALUEOR" => arguments[0] ?? arguments[1],
                "FLOOR" => Math.Floor(Number(arguments[0])),
                "CEILING" => Math.Ceiling(Number(arguments[0])),
                "READLINE" => input.ReadLine() ?? throw new BasicException(span, "ReadLine reached the end of input."),
                "XMLPARSEEVENTS" => XmlEvents.Parse(Text(arguments[0]), span, cancellationToken),
#if !GEOBASIC_BROWSER
                "XMLREADEVENTS" => XmlEvents.Read(Text(arguments[0]), span, cancellationToken),
#endif
                "XMLEVENTSTEXT" => XmlEvents.Render((BasicList?)arguments[0], (bool)arguments[1]!, span, cancellationToken),
#if !GEOBASIC_BROWSER
                "READTEXT" => File.ReadAllText(Text(arguments[0]), Utf8),
                "WRITETEXT" => WriteText(Text(arguments[0]), Text(arguments[1])),
                "FILEEXISTS" => File.Exists(Text(arguments[0])),
                "FULLPATH" => arguments.Count == 2
                    ? Path.GetFullPath(Text(arguments[0]), Text(arguments[1]))
                    : Path.GetFullPath(Text(arguments[0])),
                "MODULEFILE" => ModuleStore.Resolve(Text(arguments[0]), span, null) ?? "",
                "CHECKFILE" => CheckFile(Text(arguments[0])),
                "COMPILEFILE" => CompileFile(Text(arguments[0]), Text(arguments[1])),
                "ENVIRONMENT" => (environment ?? new ProgramEnvironment()).Read(Text(arguments[0]), span) ??
                    (arguments.Count == 2 ? Text(arguments[1]) : null),
                "SETENVIRONMENT" => (environment ?? new ProgramEnvironment()).Set(Text(arguments[0]), arguments[1] as string, span),
#endif
                "ARGUMENTS" => (command ?? new BasicCommand()).ReadArguments(span),
                "SETEXITCODE" => (command ?? new BasicCommand()).SetExitCode((long)arguments[0]!, span),
                "TODAY" => DateTime.Today.ToString("yyyy-MM-dd", Culture),
                "NOW" => DateTime.UtcNow.ToString("O", Culture),
#if GEOBASIC_BROWSER
                _ => throw BrowserHost.Unavailable(span)
#else
                _ => throw new InvalidOperationException($"Unknown built-in routine '{name}'.")
#endif
            };
        }
        catch (OverflowException)
        {
            throw new BasicException(span, $"'{name}' caused an Integer overflow.");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            throw new BasicException(span, $"'{name}' failed: {error.Message}");
        }
    }

    private static string Text(object? value) => (string)value!;

    private static char SingleCharacter(string text, SourceSpan span)
    {
        if (text.Length != 1)
            throw new BasicException(span, "Expected a String containing exactly one UTF-16 code unit.");
        return text[0];
    }

    internal static long CharCode(string text, SourceSpan span) => SingleCharacter(text, span);
    internal static bool CharIsLetter(string text, SourceSpan span) => char.IsLetter(SingleCharacter(text, span));
    internal static bool CharIsDigit(string text, SourceSpan span) => char.IsDigit(SingleCharacter(text, span));
    internal static bool CharIsWhitespace(string text, SourceSpan span) => char.IsWhiteSpace(SingleCharacter(text, span));

    internal static string CharFromCode(long code, SourceSpan span)
    {
        if (code is < char.MinValue or > char.MaxValue)
            throw new BasicException(span, "CharFromCode expects an Integer between 0 and 65535.");
        return ((char)code).ToString();
    }
    private static double Number(object? value) => value is long integer ? integer : (double)value!;

    internal static long Length(object? value, SourceSpan span) => value switch
    {
        string text => text.Length,
        BasicArray array => array.Length,
        null => throw new BasicException(span, "Len cannot read the length of Nothing."),
        _ => throw new InvalidOperationException("Len received another value type.")
    };

    private static int Count(string text, long count, SourceSpan span)
    {
        if (count < 0)
            throw new BasicException(span, "String length must be non-negative.");
        return (int)Math.Min(count, text.Length);
    }

    internal static string Left(string text, long count, SourceSpan span) => text[..Count(text, count, span)];
    internal static string Right(string text, long count, SourceSpan span) => text[(text.Length - Count(text, count, span))..];

    internal static string Mid(string text, long start, long count, SourceSpan span)
    {
        if (start < 1)
            throw new BasicException(span, "Mid start position must be at least 1.");
        if (count < 0)
            throw new BasicException(span, "String length must be non-negative.");
        if (start > text.Length)
            return string.Empty;

        int offset = (int)(start - 1);
        if (count == 1)
        {
            char character = text[offset];
            if (char.IsAscii(character))
                return AsciiMidCharacters.Values[character];
        }
        return text.Substring(offset, (int)Math.Min(count, text.Length - offset));
    }

    // The nested type defers the table's initialisation until the first ASCII slice.
    private static class AsciiMidCharacters
    {
        internal static readonly string[] Values = Create();

        private static string[] Create()
        {
            var values = new string[128];
            for (int index = 0; index < values.Length; index++)
                values[index] = ((char)index).ToString();
            return values;
        }
    }

    internal static string Replace(string name, string text, string oldValue, string newValue, SourceSpan span)
    {
        try
        {
            return text.Replace(oldValue, newValue, StringComparison.Ordinal);
        }
        catch (ArgumentException error)
        {
            throw new BasicException(span, $"'{name}' failed: {error.Message}");
        }
    }

    internal static long InStr(string text, string search) => (long)text.IndexOf(search, StringComparison.Ordinal) + 1;

    internal static long InStrAny(string text, string characters, long start, SourceSpan span)
    {
        if (start < 1)
            throw new BasicException(span, "InStrAny start position must be at least 1.");
        if (start > text.Length || characters.Length == 0)
            return 0;
        int offset = (int)(start - 1);
        int match = text.AsSpan(offset).IndexOfAny(characters.AsSpan());
        return match < 0 ? 0 : start + match;
    }

    internal static long InStrNotAny(string text, string characters, long start, SourceSpan span)
    {
        if (start < 1)
            throw new BasicException(span, "InStrNotAny start position must be at least 1.");
        if (start > text.Length)
            return 0;
        if (characters.Length == 0)
            return start;
        int offset = (int)(start - 1);
        int match = text.AsSpan(offset).IndexOfAnyExcept(characters.AsSpan());
        return match < 0 ? 0 : start + match;
    }

    private static double Round(double value, long places, SourceSpan span)
    {
        if (places is < 0 or > 15)
            throw new BasicException(span, "Round expects between 0 and 15 decimal places.");
        return Math.Round(value, (int)places, MidpointRounding.ToEven);
    }

    private static string FormatNumber(object value, string format, SourceSpan span)
    {
        try { return ((IFormattable)value).ToString(format, Culture); }
        catch (FormatException)
        {
            throw new BasicException(span, $"FormatNumber does not support the format '{format}' for this number.");
        }
    }

    internal static string FormatInteger(long value) => value.ToString(Culture);
    internal static string FormatDouble(double value) => value.ToString(Culture);
    internal static string FormatBoolean(bool value) => value.ToString();

    // The caller resolves user-defined routine shadowing before using this path.
    // String operations use exact typed signatures and share their error handling
    // with the public built-in path. Unhandled signatures retain the ordinary VM.
    internal static bool TryInvokeStringBuiltin(string name, ReadOnlySpan<VmValue> arguments,
        SourceSpan span, out VmValue result)
    {
        result = default;
        if (arguments.Length == 0)
            return false;
        string operation = name.ToUpperInvariant();
        switch (operation)
        {
            case "TOSTR" when arguments.Length == 1:
                if (arguments[0].Kind == VmValueKind.Integer)
                    result = VmValue.FromObject(FormatInteger(arguments[0].IntegerValue));
                else if (arguments[0].Kind == VmValueKind.Double)
                    result = VmValue.FromObject(FormatDouble(arguments[0].DoubleValue));
                else if (arguments[0].Kind == VmValueKind.Boolean)
                    result = VmValue.FromObject(FormatBoolean(arguments[0].BooleanValue));
                else if (arguments[0].ToObject() is string)
                    result = arguments[0];
                else
                    return false;
                return true;
            case "LEN" when arguments.Length == 1:
                result = VmValue.FromInteger(Length(arguments[0].ToObject(), span));
                return true;
            case "JOIN" when arguments.Length == 2:
                result = VmValue.FromObject(CollectionLibrary.Join(name, (BasicArray?)arguments[0].ToObject(),
                    Text(arguments[1].ToObject()), span));
                return true;
            case "CHARFROMCODE" when arguments.Length == 1 && arguments[0].Kind == VmValueKind.Integer:
                result = VmValue.FromObject(CharFromCode(arguments[0].IntegerValue, span));
                return true;
        }
        if (arguments[0].Kind != VmValueKind.Reference || arguments[0].ToObject() is not string text)
            return false;
        switch (operation)
        {
            case "TRIM" when arguments.Length == 1:
                result = VmValue.FromObject(text.Trim()); return true;
            case "UCASE" when arguments.Length == 1:
                result = VmValue.FromObject(text.ToUpperInvariant()); return true;
            case "LCASE" when arguments.Length == 1:
                result = VmValue.FromObject(text.ToLowerInvariant()); return true;
            case "LEFT" when arguments.Length == 2:
                result = VmValue.FromObject(Left(text, arguments[1].IntegerValue, span)); return true;
            case "RIGHT" when arguments.Length == 2:
                result = VmValue.FromObject(Right(text, arguments[1].IntegerValue, span)); return true;
            case "MID" when arguments.Length == 3:
                result = VmValue.FromObject(Mid(text, arguments[1].IntegerValue, arguments[2].IntegerValue, span)); return true;
            case "INSTR" when arguments.Length == 2:
                result = VmValue.FromInteger(InStr(text, Text(arguments[1].ToObject()))); return true;
            case "INSTRANY" when arguments.Length == 3:
                result = VmValue.FromInteger(InStrAny(text, Text(arguments[1].ToObject()), arguments[2].IntegerValue, span)); return true;
            case "INSTRNOTANY" when arguments.Length == 3:
                result = VmValue.FromInteger(InStrNotAny(text, Text(arguments[1].ToObject()), arguments[2].IntegerValue, span)); return true;
            case "URLENCODE" when arguments.Length == 1:
                result = VmValue.FromObject(UrlText.Encode(text, span)); return true;
            case "URLDECODE" when arguments.Length == 1:
                result = VmValue.FromObject(UrlText.Decode(text, span)); return true;
            case "CHARCODE" when arguments.Length == 1:
                result = VmValue.FromInteger(CharCode(text, span)); return true;
            case "CHARISLETTER" when arguments.Length == 1:
                result = VmValue.FromBoolean(CharIsLetter(text, span)); return true;
            case "CHARISDIGIT" when arguments.Length == 1:
                result = VmValue.FromBoolean(CharIsDigit(text, span)); return true;
            case "CHARISWHITESPACE" when arguments.Length == 1:
                result = VmValue.FromBoolean(CharIsWhitespace(text, span)); return true;
            case "REPLACE" when arguments.Length == 3:
                result = VmValue.FromObject(Replace(name, text, Text(arguments[1].ToObject()), Text(arguments[2].ToObject()), span)); return true;
            case "SPLIT" when arguments.Length == 2:
                result = VmValue.FromObject(CollectionLibrary.Split(text, Text(arguments[1].ToObject()), span)); return true;
            default:
                return false;
        }
    }

    private static long ToInteger(object? value, SourceSpan span)
    {
        try
        {
            return value switch
            {
                long integer => integer,
                decimal exact => checked((long)exact),
                double number when double.IsFinite(number) => checked((long)Math.Truncate(number)),
                bool boolean => boolean ? 1L : 0L,
                BasicEnum member => member.NumericValue,
                string text when long.TryParse(text, NumberStyles.Integer, Culture, out var result) => result,
                _ => throw new BasicException(span, "Cannot convert value to Integer.")
            };
        }
        catch (OverflowException)
        {
            throw new BasicException(span, "Cannot convert value to Integer: value is outside the Integer range.");
        }
    }

    private static double ToDouble(object? value, SourceSpan span) => value switch
    {
        long integer => integer,
        decimal exact => (double)exact,
        double number => number,
        bool boolean => boolean ? 1.0 : 0.0,
        string text when double.TryParse(text, NumberStyles.Float, Culture, out var result) && double.IsFinite(result) => result,
        _ => throw new BasicException(span, "Cannot convert value to Double.")
    };

    private static bool ToBoolean(object? value, SourceSpan span) => value switch
    {
        bool boolean => boolean,
        long integer => integer != 0,
        double number when double.IsFinite(number) => number != 0,
        string text when bool.TryParse(text, out var result) => result,
        _ => throw new BasicException(span, "Cannot convert value to Boolean.")
    };

    private static string Format(object? value) => value switch
    {
        null => "Nothing",
        BasicEnum member => $"{member.TypeName}.{member.MemberName}",
        DateTimeOffset dateTime => dateTime.ToUniversalTime().ToString("O", Culture),
        TimeSpan duration => duration.ToString("c", Culture),
        IFormattable number => number.ToString(null, Culture),
        _ => value!.ToString()!
    };

    private static object Absolute(object? value) => value is long integer
        ? (object)Math.Abs(integer)
        : Math.Abs((double)value!);

    private static object Extremum(object? first, object? second, bool minimum)
    {
        if (first is long a && second is long b)
            return minimum ? Math.Min(a, b) : Math.Max(a, b);
        return minimum ? Math.Min(Number(first), Number(second)) : Math.Max(Number(first), Number(second));
    }

    private static double SquareRoot(object? value, SourceSpan span)
    {
        double number = Number(value);
        if (!(number >= 0))
            throw new BasicException(span, "Sqrt requires a non-negative number.");
        return Math.Sqrt(number);
    }

#if !GEOBASIC_BROWSER
    private static object? WriteText(string path, string text)
    {
        byte[] encoded = Utf8.GetBytes(text);
        File.WriteAllBytes(path, encoded);
        return null;
    }

    private static object? CheckFile(string path)
    {
        BasicEngine.CheckFile(path);
        return null;
    }

    private static object? CompileFile(string sourcePath, string outputPath)
    {
        BasicEngine.CompileFile(sourcePath, outputPath);
        return null;
    }
#endif
}
