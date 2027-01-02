using System.Text;
using System.Text.Json;

namespace GeoBasic.Core;

/// <summary>Typed operations on text files, directories, CSV tables and JSON values.</summary>
internal static class StructuredFileLibrary
{
    private static readonly Encoding Utf8 = new UTF8Encoding(false, true);

    private sealed record Signature(string Result, params string[] Parameters);

    private static readonly Dictionary<string, Signature> Signatures = new(StringComparer.OrdinalIgnoreCase)
    {
        ["DataCursorOpen"] = new("DataCursor", "String", "Integer"),
        ["DataCursorRead"] = new("DataSnapshot", "DataCursor"),
        ["DataCursorClose"] = new("Void", "DataCursor"),
        ["DataFromCsv"] = new("DataSnapshot", "CsvTable"),
        ["DataSelectColumns"] = new("DataSnapshot", "DataSnapshot", "String[]"),
        ["DataRename"] = new("DataSnapshot", "DataSnapshot", "String", "String"),
        ["DataFilter"] = new("DataSnapshot", "DataSnapshot", "Boolean[]"),
        ["DataSortBy"] = new("DataSnapshot", "DataSnapshot", "String", "Boolean"),
        ["DataLookup"] = new("DataSnapshot", "DataSnapshot", "DataSnapshot", "String", "String"),
        ["DataMembers"] = new("DataSnapshot", "DataSnapshot", "String", "Integer"),
        ["DataCountBy"] = new("DataSnapshot", "DataSnapshot", "String"),
        ["DataGroupCount"] = new("Integer", "DataSnapshot", "String"),
        ["DataWriteCsv"] = new("Void", "DataSnapshot", "String", "Boolean"),
        ["DataSnapshotCsv"] = new("DataSnapshot", "String"),
        ["DataSnapshotExcel"] = new("DataSnapshot", "String", "String", "Integer"),
        ["DataHeadings"] = new("String[]", "DataSnapshot"),
        ["DataCells"] = new("CsvTable", "DataSnapshot"),
        ["DataRowCount"] = new("Integer", "DataSnapshot"),
        ["DataPreview"] = new("DataSnapshot", "DataSnapshot", "Integer", "Integer"),
        ["DataRaw"] = new("String[]", "DataSnapshot", "Integer", "String"),
        ["DataText"] = new("String", "DataSnapshot", "Integer", "String"),
        ["DataInteger"] = new("Integer", "DataSnapshot", "Integer", "String"),
        ["DataDecimal"] = new("Decimal", "DataSnapshot", "Integer", "String"),
        ["DataBoolean"] = new("Boolean", "DataSnapshot", "Integer", "String"),
        ["DataDateTime"] = new("DateTime", "DataSnapshot", "Integer", "String"),
        ["DataMissing"] = new("Boolean", "DataSnapshot", "Integer", "String"),
        ["DataConvert"] = new("DataSnapshot", "DataSnapshot", "String", "String"),
        ["DataDiagnostics"] = new("DataSnapshot", "DataSnapshot"),
        ["DataRejectedRows"] = new("DataSnapshot", "DataSnapshot"),
        ["DataGroupSum"] = new("DataSnapshot", "DataSnapshot", "String", "String"),
        ["DataBindView"] = new("Void", "UIElement", "String[]", "CsvTable"),
        ["ReadLines"] = new("String[]", "String"),
        ["WriteLines"] = new("Void", "String", "String[]"),
        ["AppendText"] = new("Void", "String", "String"),
        ["FileSize"] = new("Integer", "String"),
        ["DirectoryExists"] = new("Boolean", "String"),
        ["CreateDirectory"] = new("Void", "String"),
        ["ParseCsv"] = new("CsvTable", "String"),
        ["ReadCsv"] = new("CsvTable", "String"),
        ["WriteCsv"] = new("Void", "String", "CsvTable"),
        ["CsvText"] = new("String", "CsvTable"),
        ["CsvCreate"] = new("CsvTable", "Integer"),
        ["CsvAppendRow"] = new("CsvTable", "CsvTable", "String[]"),
        ["CsvSetCell"] = new("CsvTable", "CsvTable", "Integer", "Integer", "String"),
        ["CsvRows"] = new("Integer", "CsvTable"),
        ["CsvColumns"] = new("Integer", "CsvTable"),
        ["CsvCell"] = new("String", "CsvTable", "Integer", "Integer"),
        ["CsvRow"] = new("String[]", "CsvTable", "Integer"),
        ["ParseJson"] = new("JsonValue", "String"),
        ["ReadJson"] = new("JsonValue", "String"),
        ["WriteJson"] = new("Void", "String", "JsonValue"),
        ["JsonText"] = new("String", "JsonValue"),
        ["JsonKind"] = new("String", "JsonValue"),
        ["JsonGet"] = new("JsonValue", "JsonValue", "String"),
        ["JsonAt"] = new("JsonValue", "JsonValue", "Integer"),
        ["JsonKeys"] = new("String[]", "JsonValue"),
        ["JsonLength"] = new("Integer", "JsonValue"),
        ["JsonString"] = new("String", "JsonValue"),
        ["JsonInt"] = new("Integer", "JsonValue"),
        ["JsonDbl"] = new("Double", "JsonValue"),
        ["JsonBool"] = new("Boolean", "JsonValue"),
        ["JsonNull"] = new("JsonValue"),
        ["JsonFromString"] = new("JsonValue", "String"),
        ["JsonFromInt"] = new("JsonValue", "Integer"),
        ["JsonFromDbl"] = new("JsonValue", "Double"),
        ["JsonFromBool"] = new("JsonValue", "Boolean"),
        ["JsonObject"] = new("JsonValue"),
        ["JsonArray"] = new("JsonValue"),
        ["JsonSet"] = new("JsonValue", "JsonValue", "String", "JsonValue"),
        ["JsonAppend"] = new("JsonValue", "JsonValue", "JsonValue")
    };

    internal static bool IsBuiltIn(string name) => Signatures.ContainsKey(name);

    internal static bool IsExternalOperation(string operation) => operation is
        "DATACURSOROPEN" or "DATACURSORREAD" or "DATACURSORCLOSE" or "DATAWRITECSV" or
        "DATASNAPSHOTCSV" or "DATASNAPSHOTEXCEL" or "DATABINDVIEW" or
        "READLINES" or "WRITELINES" or "APPENDTEXT" or "FILESIZE" or "DIRECTORYEXISTS" or
        "CREATEDIRECTORY" or "READCSV" or "WRITECSV" or "READJSON" or "WRITEJSON";

    internal static string CheckCall(string name, IReadOnlyList<string> argumentTypes, SourceSpan span)
    {
        var signature = Signatures[name];
        if (argumentTypes.Count != signature.Parameters.Length)
            throw new BasicException(span, $"'{name}' expects {signature.Parameters.Length} arguments, but received {argumentTypes.Count}.");

        for (int index = 0; index < argumentTypes.Count; index++)
        {
            var expected = signature.Parameters[index];
            var actual = argumentTypes[index];
            if (expected == actual ||
                expected == "Double" && actual == "Integer" ||
                actual == "Nothing" && expected is "String[]" or "CsvTable" or "JsonValue")
                continue;
            throw new BasicException(span, $"'{name}' expects {expected} for argument {index + 1}, but received {actual}." + OptionalValues.Advice(expected, actual));
        }
        return signature.Result;
    }

    internal static object? Invoke(string name, IReadOnlyList<object?> args, SourceSpan span)
    {
        try
        {
            return name.ToUpperInvariant() switch
            {
#if !GEOBASIC_BROWSER
                "DATACURSOROPEN" => new DataCursor(Text(args[0]), (long)args[1]!, span),
                "DATACURSORREAD" => Cursor(args[0], span).ReadBatch(span),
                "DATACURSORCLOSE" => CloseCursor(args[0], span),
#endif
                "DATAFROMCSV" => DataSnapshot.FromCsv(Csv(args[0], span), span),
                "DATASELECTCOLUMNS" => Snapshot(args[0], span).SelectColumns(Strings(args[1], span), span),
                "DATARENAME" => Snapshot(args[0], span).Rename(Text(args[1]), Text(args[2]), span),
                "DATAFILTER" => Snapshot(args[0], span).Filter((BasicArray?)args[1], span),
                "DATASORTBY" => Snapshot(args[0], span).SortBy(Text(args[1]), (bool)args[2]!, span),
                "DATALOOKUP" => Snapshot(args[0], span).Lookup(Snapshot(args[1], span), Text(args[2]), Text(args[3]), span),
                "DATAMEMBERS" => Snapshot(args[0], span).Members(Text(args[1]), (long)args[2]!, span),
                "DATACOUNTBY" => Snapshot(args[0], span).CountBy(Text(args[1]), span),
                "DATAGROUPCOUNT" => Snapshot(args[0], span).GroupCount(Text(args[1]), span),
#if !GEOBASIC_BROWSER
                "DATAWRITECSV" => Snapshot(args[0], span).WriteCsv(Text(args[1]), (bool)args[2]!, span),
                "DATASNAPSHOTCSV" => DataSnapshot.Read(Text(args[0]), span),
                "DATASNAPSHOTEXCEL" => DataSnapshot.Read(Text(args[0]), span, Text(args[1]), (long)args[2]!),
#endif
                "DATAHEADINGS" => Snapshot(args[0], span).Headings(span),
                "DATACELLS" => Snapshot(args[0], span).Cells(span),
                "DATAROWCOUNT" => Snapshot(args[0], span).RowCount,
                "DATAPREVIEW" => Snapshot(args[0], span).Preview((long)args[1]!, (long)args[2]!, span),
                "DATARAW" => Snapshot(args[0], span).Raw((long)args[1]!, Text(args[2]), span),
                "DATATEXT" => Snapshot(args[0], span).Value<string>((long)args[1]!, Text(args[2]), span),
                "DATAINTEGER" => Snapshot(args[0], span).Value<long>((long)args[1]!, Text(args[2]), span),
                "DATADECIMAL" => Snapshot(args[0], span).Value<decimal>((long)args[1]!, Text(args[2]), span),
                "DATABOOLEAN" => Snapshot(args[0], span).Value<bool>((long)args[1]!, Text(args[2]), span),
                "DATADATETIME" => Snapshot(args[0], span).Value<DateTimeOffset>((long)args[1]!, Text(args[2]), span),
                "DATAMISSING" => Snapshot(args[0], span).Missing((long)args[1]!, Text(args[2]), span),
                "DATACONVERT" => Snapshot(args[0], span).ConvertColumn(Text(args[1]), Text(args[2]), span),
                "DATADIAGNOSTICS" => Snapshot(args[0], span).Diagnostics(span),
                "DATAREJECTEDROWS" => Snapshot(args[0], span).Rejected(span),
                "DATAGROUPSUM" => Snapshot(args[0], span).GroupSum(Text(args[1]), Text(args[2]), span),
                "DATABINDVIEW" => BindView(args, span),
#if !GEOBASIC_BROWSER
                "READLINES" => ReadLines(Text(args[0]), span),
                "WRITELINES" => WriteLines(Text(args[0]), Strings(args[1], span)),
                "APPENDTEXT" => AppendText(Text(args[0]), Text(args[1])),
                "FILESIZE" => new FileInfo(Text(args[0])).Length,
                "DIRECTORYEXISTS" => Directory.Exists(Text(args[0])),
                "CREATEDIRECTORY" => CreateDirectory(Text(args[0])),
#endif
                "PARSECSV" => CsvTable.Parse(Text(args[0]), span),
#if !GEOBASIC_BROWSER
                "READCSV" => CsvTable.Parse(File.ReadAllText(Text(args[0]), Utf8), span),
                "WRITECSV" => WriteText(Text(args[0]), Csv(args[1], span).ToCsv()),
#endif
                "CSVTEXT" => Csv(args[0], span).ToCsv(),
                "CSVCREATE" => CsvTable.Create((long)args[0]!, span),
                "CSVAPPENDROW" => Csv(args[0], span).AppendRow(Strings(args[1], span), span),
                "CSVSETCELL" => Csv(args[0], span).SetCell((long)args[1]!, (long)args[2]!, Text(args[3]), span),
                "CSVROWS" => (long)Csv(args[0], span).Rows,
                "CSVCOLUMNS" => (long)Csv(args[0], span).Columns,
                "CSVCELL" => Csv(args[0], span).Cell((long)args[1]!, (long)args[2]!, span),
                "CSVROW" => Csv(args[0], span).Row((long)args[1]!, span),
                "PARSEJSON" => JsonValue.Parse(Utf8.GetBytes(Text(args[0]))),
#if !GEOBASIC_BROWSER
                "READJSON" => JsonValue.Parse(Utf8.GetBytes(File.ReadAllText(Text(args[0]), Utf8))),
                "WRITEJSON" => WriteText(Text(args[0]), Json(args[1], span).ToJson()),
#endif
                "JSONTEXT" => Json(args[0], span).ToJson(),
                "JSONKIND" => Json(args[0], span).Kind,
                "JSONGET" => Json(args[0], span).Get(Text(args[1]), span),
                "JSONAT" => Json(args[0], span).At((long)args[1]!, span),
                "JSONKEYS" => Json(args[0], span).Keys(span),
                "JSONLENGTH" => Json(args[0], span).Length(span),
                "JSONSTRING" => Json(args[0], span).GetString(span),
                "JSONINT" => Json(args[0], span).GetInteger(span),
                "JSONDBL" => Json(args[0], span).GetDouble(span),
                "JSONBOOL" => Json(args[0], span).GetBoolean(span),
                "JSONNULL" => JsonValue.Build(writer => writer.WriteNullValue()),
                "JSONFROMSTRING" => JsonFromString(Text(args[0])),
                "JSONFROMINT" => JsonValue.Build(writer => writer.WriteNumberValue((long)args[0]!)),
                "JSONFROMDBL" => JsonFromDouble(args[0], span),
                "JSONFROMBOOL" => JsonValue.Build(writer => writer.WriteBooleanValue((bool)args[0]!)),
                "JSONOBJECT" => JsonValue.Build(writer =>
                {
                    writer.WriteStartObject();
                    writer.WriteEndObject();
                }),
                "JSONARRAY" => JsonValue.Build(writer =>
                {
                    writer.WriteStartArray();
                    writer.WriteEndArray();
                }),
                "JSONSET" => JsonSet(Json(args[0], span), Text(args[1]), Json(args[2], span), span),
                "JSONAPPEND" => Json(args[0], span).Append(Json(args[1], span), span),
#if GEOBASIC_BROWSER
                _ => throw BrowserHost.Unavailable(span)
#else
                _ => throw new InvalidOperationException($"Unknown structured file routine '{name}'.")
#endif
            };
        }
        catch (JsonException exception)
        {
            throw new BasicException(span, $"'{name}' failed: invalid JSON. {exception.Message}");
        }
        catch (EncoderFallbackException)
        {
            throw new BasicException(span, $"'{name}' failed: text contains invalid Unicode.");
        }
        catch (DecoderFallbackException)
        {
            throw new BasicException(span, $"'{name}' failed: file contains invalid UTF-8.");
        }
    }

    private static DataCursor Cursor(object? value, SourceSpan span) =>
        value as DataCursor ?? throw new BasicException(span, "Cannot read a DataCursor from Nothing.");

    private static object? CloseCursor(object? value, SourceSpan span)
    {
        Cursor(value, span).Close();
        return null;
    }

    private static DataSnapshot Snapshot(object? value, SourceSpan span) =>
        value as DataSnapshot ?? throw new BasicException(span, "Cannot read a DataSnapshot from Nothing.");

    private static object? BindView(IReadOnlyList<object?> args, SourceSpan span)
    {
        if (args[0] is not BasicUiElement grid) throw new BasicException(span, "BindTable requires a DataGrid.");
        grid.BindTable(BasicUiElement.ReadStrings(args[1], span), Csv(args[2], span), span);
        return null;
    }

    private static string Text(object? value) => (string)value!;

    private static string[] Strings(object? value, SourceSpan span)
    {
        if (value is not BasicArray array)
            throw new BasicException(span, "Cannot read a String array from Nothing.");
        return array.Values.Select(item => (string)item!).ToArray();
    }

    private static CsvTable Csv(object? value, SourceSpan span) =>
        value as CsvTable ?? throw new BasicException(span, "Cannot read a CsvTable from Nothing.");

    private static JsonValue Json(object? value, SourceSpan span) =>
        value as JsonValue ?? throw new BasicException(span, "Cannot read a JsonValue from Nothing.");

    private static BasicArray ReadLines(string path, SourceSpan span)
    {
        using var reader = new StreamReader(path, Utf8);
        var lines = new List<object?>();
        while (reader.ReadLine() is { } line)
        {
            if (lines.Count == BasicArray.MaxLength)
                throw new BasicException(span, $"File exceeds {BasicArray.MaxLength} lines.");
            lines.Add(line);
        }
        return BasicArray.FromValues("String", lines, span);
    }

    private static object? WriteLines(string path, string[] lines)
    {
        var text = lines.Length == 0 ? string.Empty : string.Join('\n', lines) + "\n";
        return WriteText(path, text);
    }

    private static object? WriteText(string path, string text)
    {
        var encoded = Utf8.GetBytes(text);
        File.WriteAllBytes(path, encoded);
        return null;
    }

    private static object? AppendText(string path, string text)
    {
        var encoded = Utf8.GetBytes(text);
        using var stream = new FileStream(path, FileMode.Append, FileAccess.Write);
        stream.Write(encoded);
        return null;
    }

    private static object? CreateDirectory(string path)
    {
        Directory.CreateDirectory(path);
        return null;
    }

    private static JsonValue JsonFromString(string text)
    {
        Utf8.GetByteCount(text);
        return JsonValue.Build(writer => writer.WriteStringValue(text));
    }

    private static JsonValue JsonFromDouble(object? value, SourceSpan span)
    {
        double number = value is long integer ? integer : (double)value!;
        if (!double.IsFinite(number))
            throw new BasicException(span, "JsonFromDbl requires a finite Double.");
        return JsonValue.Build(writer => writer.WriteNumberValue(number));
    }

    private static JsonValue JsonSet(JsonValue json, string key, JsonValue value, SourceSpan span)
    {
        Utf8.GetByteCount(key);
        return json.Set(key, value, span);
    }
}
