' Native routine type contracts shared by direct and receiver-style calls.
Module CompilerLibrary
    Import CompilerSyntax

    ' Advice for a message that says a value has the wrong type, or an empty string.
    Function ValueOrAdvice(expected As String, actual As String) As String
        If actual = "String?" And (expected = "String" Or expected = "StringOrArray") Then
            Return " Use ValueOr to supply a String when it is Nothing."
        End If
        If actual = "Integer?" And (expected = "Integer" Or expected = "Double" Or expected = "Number") Then
            Return " Use ValueOr to supply an Integer when it is Nothing."
        End If
        If actual = "Decimal?" And expected = "Decimal" Then
            Return " Use ValueOr to supply a Decimal when it is Nothing."
        End If
        Return ""
    End Function

    Function IsArrayCallback(key As String) As Boolean
        Return key = "ARRAYFILTER" Or key = "ARRAYMAP" Or key = "ARRAYANY" Or key = "ARRAYALL"
    End Function

    Class Catalog
        Private Signatures As Dictionary(Of String, String)
        Private ParsedSignatures As Dictionary(Of String, List(Of String[]))

        Public Sub New()
            Me.Signatures = New Dictionary(Of String, String)()
            Me.ParsedSignatures = New Dictionary(Of String, List(Of String[]))()
            Me.Register("LEN", "Integer|StringOrArray")
            Me.Register("LEFT RIGHT", "String|String|Integer")
            Me.Register("MID", "String|String|Integer|Integer")
            Me.Register("TRIM UCASE LCASE READTEXT MODULEFILE HTTPBEARERAUTH FILENAME FILEEXTENSION PARENTDIRECTORY", "String|String")
            Me.Register("INSTR", "Integer|String|String")
            Me.Register("INSTRANY", "Integer|String|String|Integer")
            Me.Register("INSTRNOTANY", "Integer|String|String|Integer")
            Me.Register("REPLACE", "String|String|String|String")
            Me.Register("URLENCODE URLDECODE", "String|String")
            Me.Register("CHARCODE FILESIZE", "Integer|String")
            Me.Register("CHARFROMCODE", "String|Integer")
            Me.Register("CHARISLETTER CHARISDIGIT CHARISWHITESPACE FILEEXISTS DIRECTORYEXISTS", "Boolean|String")
            Me.Register("TOINT", "Integer|ScalarOrEnum;Integer|Decimal")
            Me.Register("TODBL", "Double|Scalar;Double|Decimal")
            Me.Register("TODECIMAL", "Decimal|String;Decimal|Integer;Decimal|Decimal?")
            Me.Register("TOBOOL", "Boolean|Scalar")
            Me.Register("TOSTR", "String|TextConvertible;String|Decimal")
            Me.Register("ABS", "Number|Number")
            Me.Register("MIN MAX", "Number|Number|Number")
            Me.Register("ROUND", "Double|Number;Double|Number|Integer;Decimal|Decimal;Decimal|Decimal|Integer")
            Me.Register("FORMATNUMBER", "String|Number|String;String|Decimal|String")
            Me.Register("RANDOMINTEGER", "Integer|Integer|Integer")
            Me.Register("RANDOMDOUBLE", "Double")
            Me.Register("RANDOMBYTES", "BinaryData|Integer")
            Me.Register("SQRT FLOOR CEILING MATH.SQRT MATH.ABS MATH.FLOOR MATH.CEILING MATH.ROUND MATH.TRUNCATE MATH.SIN MATH.COS MATH.TAN MATH.ASIN MATH.ACOS MATH.ATAN MATH.SINH MATH.COSH MATH.TANH MATH.EXP MATH.EXPM1 MATH.LOG MATH.LOG1P MATH.LOG10 MATH.LOG2 MATH.ERF MATH.ERFC MATH.GAMMA MATH.LOGGAMMA MATH.DEGREES MATH.RADIANS", "Double|Number")
            Me.Register("READLINE TODAY NOW CURRENTDIRECTORY HOMEDIRECTORY DOCUMENTSDIRECTORY APPDATADIRECTORY TEMPDIRECTORY", "String")
            Me.Register("WRITETEXT COMPILEFILE APPENDTEXT COPYDIRECTORY MOVEDIRECTORY REPLACEFILE", "Void|String|String")
            Me.Register("FULLPATH", "String|String;String|String|String")
            Me.Register("CHECKFILE CREATEDIRECTORY DELETEFILE STOPWATCHING", "Void|String")
            Me.Register("READLINES", "String[]|String")
            Me.Register("LISTFILES LISTDIRECTORIES", "String[]|String;String[]|String|String;String[]|String|String|Boolean")
            Me.Register("COPYFILE MOVEFILE", "Void|String|String;Void|String|String|Boolean")
            Me.Register("DELETEDIRECTORY", "Void|String;Void|String|Boolean")
            Me.Register("CREATETEMPFILE CREATETEMPDIRECTORY", "String;String|String")
            Me.Register("DATECREATED DATEMODIFIED", "DateTime|String")
            Me.Register("READABLE WRITABLE", "Boolean|String;Void|String|Boolean")
            Me.Register("RENAMEFILE RENAMEDIRECTORY JOINPATH", "String|String|String")
            Me.Register("WRITELINES", "Void|String|NullableStringArray")
            Me.Register("PARSECSV READCSV", "CsvTable|String")
            Me.Register("WRITECSV", "Void|String|NullableCsv")
            Me.Register("CSVTEXT", "String|NullableCsv")
            Me.Register("CSVCREATE", "CsvTable|Integer")
            Me.Register("CSVAPPENDROW", "CsvTable|NullableCsv|NullableStringArray")
            Me.Register("CSVSETCELL", "CsvTable|NullableCsv|Integer|Integer|String")
            Me.Register("CSVROWS CSVCOLUMNS", "Integer|NullableCsv")
            Me.Register("CSVCELL", "String|NullableCsv|Integer|Integer")
            Me.Register("CSVROW", "String[]|NullableCsv|Integer")
            Me.Register("DATACURSOROPEN", "DataCursor|String|Integer")
            Me.Register("DATACURSORREAD", "DataSnapshot|DataCursor")
            Me.Register("DATACURSORCLOSE", "Void|DataCursor")
            Me.Register("DATAFROMCSV", "DataSnapshot|NullableCsv")
            Me.Register("DATASELECTCOLUMNS", "DataSnapshot|DataSnapshot|NullableStringArray")
            Me.Register("DATARENAME", "DataSnapshot|DataSnapshot|String|String")
            Me.Register("DATAFILTER", "DataSnapshot|DataSnapshot|Boolean[]")
            Me.Register("DATASORTBY", "DataSnapshot|DataSnapshot|String|Boolean")
            Me.Register("DATALOOKUP", "DataSnapshot|DataSnapshot|DataSnapshot|String|String")
            Me.Register("DATAMEMBERS", "DataSnapshot|DataSnapshot|String|Integer")
            Me.Register("DATACOUNTBY", "DataSnapshot|DataSnapshot|String")
            Me.Register("DATAGROUPCOUNT", "Integer|DataSnapshot|String")
            Me.Register("DATAWRITECSV", "Void|DataSnapshot|String|Boolean")
            Me.Register("DATASNAPSHOTCSV", "DataSnapshot|String")
            Me.Register("DATASNAPSHOTEXCEL", "DataSnapshot|String|String|Integer")
            Me.Register("DATAHEADINGS", "String[]|DataSnapshot")
            Me.Register("DATACELLS", "CsvTable|DataSnapshot")
            Me.Register("DATAROWCOUNT", "Integer|DataSnapshot")
            Me.Register("DATAPREVIEW", "DataSnapshot|DataSnapshot|Integer|Integer")
            Me.Register("DATARAW", "String[]|DataSnapshot|Integer|String")
            Me.Register("DATATEXT", "String|DataSnapshot|Integer|String")
            Me.Register("DATAINTEGER", "Integer|DataSnapshot|Integer|String")
            Me.Register("DATADECIMAL", "Decimal|DataSnapshot|Integer|String")
            Me.Register("DATABOOLEAN DATAMISSING", "Boolean|DataSnapshot|Integer|String")
            Me.Register("DATADATETIME", "DateTime|DataSnapshot|Integer|String")
            Me.Register("DATACONVERT DATAGROUPSUM", "DataSnapshot|DataSnapshot|String|String")
            Me.Register("DATADIAGNOSTICS DATAREJECTEDROWS", "DataSnapshot|DataSnapshot")
            Me.Register("DATABINDVIEW", "Void|UIElement|String[]|CsvTable")
            Me.Register("XMLPARSEEVENTS XMLREADEVENTS", "List(Of Dictionary(Of String,String))|String")
            Me.Register("XMLEVENTSTEXT", "String|List(Of Dictionary(Of String,String))|Boolean")
            Me.Register("PARSEJSON READJSON JSONFROMSTRING", "JsonValue|String")
            Me.Register("WRITEJSON", "Void|String|NullableJson")
            Me.Register("JSONTEXT JSONKIND JSONSTRING", "String|NullableJson")
            Me.Register("JSONGET", "JsonValue|NullableJson|String")
            Me.Register("JSONAT", "JsonValue|NullableJson|Integer")
            Me.Register("JSONKEYS", "String[]|NullableJson")
            Me.Register("JSONLENGTH JSONINT", "Integer|NullableJson")
            Me.Register("JSONDBL", "Double|NullableJson")
            Me.Register("JSONBOOL", "Boolean|NullableJson")
            Me.Register("JSONNULL JSONOBJECT JSONARRAY INFERENCE.LOCALHARDWARE INFERENCE.LOCALMODELS", "JsonValue")
            Me.Register("JSONFROMINT", "JsonValue|Integer")
            Me.Register("JSONFROMDBL", "JsonValue|Number")
            Me.Register("JSONFROMBOOL", "JsonValue|Boolean")
            Me.Register("JSONSET", "JsonValue|NullableJson|String|NullableJson")
            Me.Register("JSONAPPEND", "JsonValue|NullableJson|NullableJson")
            Me.Register("ENVIRONMENT", "String?|String;String|String|String")
            Me.Register("SETENVIRONMENT", "Void|String|String?")
            Me.Register("VALUEOR", "String|String?|String;Integer|Integer?|Integer;Decimal|Decimal?|Decimal")
            Me.Register("ARGUMENTS", "String[]")
            Me.Register("SETEXITCODE", "Void|Integer")
            Me.Register("UTCNOW UTCTODAY", "DateTime")
            Me.Register("MAKEDATE", "DateTime|Integer|Integer|Integer")
            Me.Register("MAKEDATETIME", "DateTime|Integer|Integer|Integer|Integer|Integer|Integer")
            Me.Register("PARSEDATETIME", "DateTime|String")
            Me.Register("FORMATDATETIME", "String|DateTime|String")
            Me.Register("YEAR MONTH DAY HOUR MINUTE SECOND DAYOFWEEK", "Integer|DateTime")
            Me.Register("ADDMONTHS ADDYEARS", "DateTime|DateTime|Integer")
            Me.Register("DAYS HOURS MINUTES SECONDS", "Duration|Number")
            Me.Register("TOTALDAYS TOTALHOURS TOTALMINUTES TOTALSECONDS", "Double|Duration")
            Me.Register("PARSEDURATION", "Duration|String")
            Me.Register("FORMATDURATION", "String|Duration|String")
            Me.Register("TOTIMEZONE FROMTIMEZONE", "DateTime|DateTime|String")
            Me.Register("LOCALTIMEZONE", "String")
            Me.Register("ARRAYLEN", "Integer?|ArrayOrNothing")
            Me.Register("ARRAYCOPY ARRAYREVERSE", "Array|Array")
            Me.Register("ARRAYSLICE", "Array|Array|Integer|Integer")
            Me.Register("ARRAYAPPEND", "Array|Array|ArrayElement")
            Me.Register("ARRAYINSERT", "Array|Array|Integer|ArrayElement")
            Me.Register("ARRAYREMOVEAT", "Array|Array|Integer")
            Me.Register("ARRAYCONCAT", "Array|Array|SameArray")
            Me.Register("ARRAYSORT", "Array|SortableArray")
            Me.Register("ARRAYINDEXOF", "Integer|Array|ArrayElement")
            Me.Register("ARRAYCONTAINS", "Boolean|Array|ArrayElement")
            Me.Register("SPLIT", "String[]|String|String")
            Me.Register("JOIN", "String|String[]|String")
            Me.Register("SUM", "Element|NumericArray")
            Me.Register("AVERAGE", "Decimal|Decimal[];Double|NumericArray")
            Me.Register("BINARYBYTE BINARYINT32 BINARYINT64", "BinaryData|Integer")
            Me.Register("BINARYDOUBLE", "BinaryData|Number")
            Me.Register("BINARYUTF8", "BinaryData|String")
            Me.Register("BINARYCONCAT", "BinaryData|BinaryData[]")
            Me.Register("BINARYSHA256", "BinaryData|BinaryData")
            Me.Register("BINARYEQUALS", "Boolean|BinaryData|BinaryData")
            Me.Register("BINARYPACK", "BinaryData|String|Integer|Integer[]|Double[]|String?[]")
            Me.Register("BINARYBYTEAT BINARYINT32AT", "Integer|BinaryData|Integer")
            Me.Register("BINARYSLICE", "BinaryData|BinaryData|Integer|Integer")
            Me.Register("BINARYUTF8TEXT", "String|BinaryData")
            Me.Register("MCPBINARYCOUNT", "Integer|JsonValue")
            Me.Register("READBINARY", "BinaryData|String;BinaryData|String|String")
            Me.Register("MCPBINARY", "BinaryData|JsonValue;BinaryData|JsonValue|Integer")
            Me.Register("HTTPGET HTTPDELETE", "String|String;String|String|Headers")
            Me.Register("HTTPPOST HTTPPUT", "String|String|String;String|String|String|String;String|String|String|Headers;String|String|String|String|Headers;String|String|BinaryData|String;String|String|BinaryData|String|Headers")
            Me.Register("HTTPREQUEST", "HttpResponse|String|String;HttpResponse|String|String|Headers;HttpResponse|String|String|String;HttpResponse|String|String|String|String;HttpResponse|String|String|String|Headers;HttpResponse|String|String|String|String|Headers;HttpResponse|String|String|BinaryData|String;HttpResponse|String|String|BinaryData|String|Headers")
            Me.Register("HTTPBASICAUTH", "String|String|String")
            Me.Register("REGEXMATCH", "RegexMatchResult|String|String;RegexMatchResult|String|String|Boolean")
            Me.Register("REGEXREPLACE", "String|String|String|String;String|String|String|String|Boolean")
            Me.Register("GLOBMATCH", "Boolean|String|String;Boolean|String|String|Boolean")
            Me.Register("RUNPROGRAM", "ProgramResult|String;ProgramResult|String|String[];ProgramResult|String|String[]|Duration or Number")
            Me.Register("MATH.PI MATH.E MATH.TAU", "Double")
            Me.Register("MATH.MIN MATH.MAX MATH.ATAN2 MATH.HYPOT MATH.POW MATH.BETA MATH.STUDENTTPDF MATH.STUDENTTCDF MATH.CHISQUAREPDF MATH.CHISQUARECDF", "Double|Number|Number")
            Me.Register("MATH.ROOT", "Double|Number|Integer")
            Me.Register("MATH.CLAMP", "Double|Number|Number|Number")
            Me.Register("MATH.SUM MATH.MEAN MATH.MEDIAN MATH.MINIMUM MATH.MAXIMUM MATH.VARIANCE MATH.POPULATIONVARIANCE MATH.STDDEV MATH.POPULATIONSTDDEV MATH.SKEWNESS MATH.KURTOSIS MATH.GEOMETRICMEAN MATH.HARMONICMEAN", "Double|NumericSample")
            Me.Register("MATH.QUANTILE MATH.PERCENTILE", "Double|NumericSample|Number")
            Me.Register("MATH.COVARIANCE MATH.POPULATIONCOVARIANCE MATH.CORRELATION MATH.DOT MATH.SLOPE MATH.INTERCEPT", "Double|NumericSample|NumericSample")
            Me.Register("MATH.LINEARREGRESSION", "Double[]|NumericSample|NumericSample")
            Me.Register("MATH.FACTORIAL", "Integer|Integer")
            Me.Register("MATH.PERMUTATIONS MATH.COMBINATIONS", "Integer|Integer|Integer")
            Me.Register("MATH.NORMALPDF MATH.NORMALCDF MATH.NORMALQUANTILE", "Double|Number;Double|Number|Number|Number")
            Me.Register("MATH.BINOMIALPMF MATH.BINOMIALCDF", "Double|Integer|Integer|Number")
            Me.Register("MATH.POISSONPMF MATH.POISSONCDF", "Double|Integer|Number")
            Me.Register("INFERENCE.QUERY", "String|String|String|String|String;String|String|String|String|String|String")
            Me.Register("INFERENCE.QUERYAT", "String|String|String|String|String|String;String|String|String|String|String|String|String")
            Me.Register("INFERENCE.CHAT", "JsonValue|String|String|String|JsonValue;JsonValue|String|String|String|JsonValue|Integer")
            Me.Register("INFERENCE.CHATAT", "JsonValue|String|String|String|String|JsonValue;JsonValue|String|String|String|String|JsonValue|Integer")
            Me.Register("INFERENCE.CHATWITHTOOLS", "JsonValue|String|String|String|JsonValue|MCPServer|String[];JsonValue|String|String|String|JsonValue|MCPServer|String[]|Integer")
            Me.Register("INFERENCE.CHATWITHTOOLSAT", "JsonValue|String|String|String|String|JsonValue|MCPServer|String[];JsonValue|String|String|String|String|JsonValue|MCPServer|String[]|Integer")
            Me.Register("INFERENCE.STREAM", "InferenceStream|String|String|String|JsonValue;InferenceStream|String|String|String|JsonValue|Integer;InferenceStream|String|String|String|String;InferenceStream|String|String|String|String|String")
            Me.Register("INFERENCE.STREAMAT", "InferenceStream|String|String|String|String|JsonValue;InferenceStream|String|String|String|String|JsonValue|Integer;InferenceStream|String|String|String|String|String;InferenceStream|String|String|String|String|String|String")
            Me.Register("INFERENCE.CHATJSON", "JsonValue|String|String|String|JsonValue|JsonValue;JsonValue|String|String|String|JsonValue|JsonValue|Integer")
            Me.Register("INFERENCE.CHATJSONAT", "JsonValue|String|String|String|String|JsonValue|JsonValue;JsonValue|String|String|String|String|JsonValue|JsonValue|Integer")
            Me.Register("INFERENCE.QUERYJSON", "JsonValue|String|String|String|String|JsonValue;JsonValue|String|String|String|String|JsonValue|String")
            Me.Register("INFERENCE.QUERYJSONAT", "JsonValue|String|String|String|String|String|JsonValue;JsonValue|String|String|String|String|String|JsonValue|String")
            Me.Register("INFERENCE.MODELS", "JsonValue|String|String")
            Me.Register("INFERENCE.MODELSAT", "JsonValue|String|String|String")
            Me.Register("INFERENCE.CONVERSATION", "InferenceConversation|String|String|String;InferenceConversation|String|String|String|String")
            Me.Register("INFERENCE.CONVERSATIONAT", "InferenceConversation|String|String|String|String;InferenceConversation|String|String|String|String|String")
            Me.Register("INFERENCE.RESTORECONVERSATION", "InferenceConversation|String|String|String|JsonValue")
            Me.Register("INFERENCE.RESTORECONVERSATIONAT", "InferenceConversation|String|String|String|String|JsonValue")
            Me.Register("INFERENCE.LOCALPREPARE", "JsonValue;JsonValue|String")
            Me.Register("INFERENCE.LOCALDOWNLOAD", "JsonValue|String;JsonValue|String|String")
            Me.Register("INFERENCE.LOCALQUERY", "String|String|String;String|String|String|String")
            Me.Register("INFERENCE.LOCALCHAT", "JsonValue|String|JsonValue;JsonValue|String|JsonValue|String;JsonValue|String|JsonValue|Integer;JsonValue|String|JsonValue|String|Integer")
            Me.Register("INFERENCE.LOCALSTREAM", "InferenceStream|String|JsonValue;InferenceStream|String|JsonValue|String;InferenceStream|String|JsonValue|Integer;InferenceStream|String|JsonValue|String|Integer")
            Me.Register("MAP.CREATE", "MapView|Integer|Integer")
            Me.Register("MAP.ATTACH", "MapView|UICanvas")
            Me.Register("MAP.PROJECT", "Double[]|Number|Number|String|String")
            Me.Register("CREDENTIALS.READ", "String?|String")
            Me.Register("CREDENTIALS.SAVE", "Void|String|String")
            Me.Register("CREDENTIALS.REMOVE", "Boolean|String")
        End Sub

        Private Sub Register(names As String, description As String)
            For Each name In Split(names, " ")
                Me.Signatures.Add(name, description)
            Next name
        End Sub

        Public Function HasRoutine(name As String) As Boolean
            Dim key = CompilerSyntax.NameKey(name)
            Return Me.Signatures.ContainsKey(key) Or key = "JSONSERIALIZE" Or key = "JSONDESERIALIZE" Or key = "WATCH" Or IsArrayCallback(key)
        End Function

        Private Function Matches(expected As String, actual As String, firstType As String, enumArgument As Boolean, arrayElementAssignable As Boolean, acceptsNothing As Boolean) As Boolean
            If expected = "String" Or expected = "Integer" Or expected = "Boolean" Or expected = "Double" Or expected = "JsonValue" Or expected = "BinaryData" Then
                Return expected = actual
            End If
            Dim isArray = Right(actual, 2) = "[]"
            Dim isNumber = actual = "Integer" Or actual = "Double"
            Dim isScalar = isNumber Or actual = "Integer?" Or actual = "String?" Or actual = "String" Or actual = "Boolean"
            If expected = "Number" Then
                Return isNumber
            End If
            If expected = "Duration or Number" Then
                Return isNumber Or actual = "Duration"
            End If
            If expected = "String?" Or expected = "Integer?" Or expected = "Decimal?" Then
                Return actual = expected Or actual & "?" = expected Or (acceptsNothing And actual = "Nothing")
            End If
            If expected = "Scalar" Then
                Return isScalar
            End If
            If expected = "ScalarOrEnum" Then
                Return isScalar Or enumArgument
            End If
            If expected = "TextConvertible" Then
                Return isScalar Or enumArgument Or actual = "DateTime" Or actual = "Duration"
            End If
            If expected = "StringOrArray" Then
                Return actual = "String" Or isArray
            End If
            If expected = "ArrayOrNothing" Then
                Return isArray Or actual = "Nothing"
            End If
            If expected = "Array" Then
                Return isArray
            End If
            If expected = "SameArray" Then
                Return isArray And actual = firstType
            End If
            If expected = "ArrayElement" Then
                Return arrayElementAssignable
            End If
            If expected = "NumericArray" Then
                Return actual = "Integer[]" Or actual = "Double[]" Or actual = "Decimal[]"
            End If
            If expected = "SortableArray" Then
                Return actual = "Integer[]" Or actual = "Double[]" Or actual = "String[]" Or actual = "DateTime[]" Or actual = "Duration[]" Or actual = "Decimal[]"
            End If
            If expected = "NumericSample" Then
                Return actual = "Integer[]" Or actual = "Double[]" Or actual = "List(Of Integer)" Or actual = "List(Of Double)"
            End If
            If expected = "NullableStringArray" Then
                Return actual = "String[]" Or actual = "Nothing"
            End If
            If expected = "NullableCsv" Then
                Return actual = "CsvTable" Or actual = "Nothing"
            End If
            If expected = "NullableJson" Then
                Return actual = "JsonValue" Or actual = "Nothing"
            End If
            If expected = "Headers" Then
                Return actual = "Dictionary(Of String,String)" Or actual = "Nothing"
            End If
            Return expected = actual
        End Function

        Private Function ResultType(result As String, types As String[]) As String
            If result = "Array" Then
                Return types[0]
            End If
            If result = "Element" Then
                Return Left(types[0], Len(types[0]) - 2)
            End If
            If result = "Number" Then
                For Each argumentType In types
                    If argumentType = "Double" Then
                        Return "Double"
                    End If
                Next argumentType
                Return "Integer"
            End If
            Return result
        End Function

        Public Function CheckRoutine(name As String, argumentTypes As String[], enumArgument As Boolean, arrayElementAssignable As Boolean, span As CompilerSyntax.SourceLocation) As String
            Dim key = CompilerSyntax.NameKey(name)
            If key = "WATCH" Then
                CompilerSyntax.Fail(span, "Watch is a statement which takes a path and a handler, then optionally a timeout and True to include subdirectories.")
            End If
            If Not Me.Signatures.ContainsKey(key) Then
                CompilerSyntax.Fail(span, "Unknown or unsupported routine '" & name & "'.")
            End If
            If Not Me.ParsedSignatures.ContainsKey(key) Then
                Dim parsed = New List(Of String[])()
                For Each description In Split(Me.Signatures[key], ";")
                    parsed.Add(Split(description, "|"))
                Next description
                Me.ParsedSignatures.Add(key, parsed)
            End If
            Dim overloads = Me.ParsedSignatures[key]
            Dim acceptsNothing = key = "SETENVIRONMENT"
            Dim firstType = ""
            If argumentTypes.Length > 0 Then
                firstType = argumentTypes[0]
            End If
            For Each signature In overloads
                If signature.Length - 1 = argumentTypes.Length Then
                    Dim index = 0
                    While index < argumentTypes.Length And Me.Matches(signature[index + 1], argumentTypes[index], firstType, enumArgument, arrayElementAssignable, acceptsNothing)
                        index = index + 1
                    End While
                    If index = argumentTypes.Length Then
                        Return Me.ResultType(signature[0], argumentTypes)
                    End If
                End If
            Next signature

            ' Build diagnostic strings only for calls that do not match an overload.
            Dim counts = New List(Of String)()
            Dim sawCount = False
            Dim mismatch = ""
            Dim expectedSignatures = New List(Of String)()
            ' Match the reference compiler's existing diagnostics for other scalar types.
            If key = "TODECIMAL" Then
                CompilerSyntax.Fail(span, "ToDecimal expects an Integer, String, Decimal or Decimal?.")
            ElseIf key = "ROUND" And firstType = "Decimal" Then
                CompilerSyntax.Fail(span, "Round expects a Decimal and optional Integer scale.")
            End If
            Dim showDecimal = key = "VALUEOR" And (argumentTypes.Contains("Decimal") Or argumentTypes.Contains("Decimal?"))
            For Each signature In overloads
                If Not showDecimal And (signature.Contains("Decimal") Or signature.Contains("Decimal[]")) Then
                    Continue For
                End If
                Dim count = signature.Length - 1
                Dim countText = ToStr(count)
                If Not counts.Contains(countText) Then
                    counts.Add(countText)
                End If
                If count = argumentTypes.Length Then
                    sawCount = True
                    Dim matches = True
                    Dim expectedTypes = New List(Of String)()
                    For index As Integer = 0 To count - 1
                        Dim expected = signature[index + 1]
                        Dim actual = argumentTypes[index]
                        expectedTypes.Add(expected)
                        If Not Me.Matches(expected, actual, firstType, enumArgument, arrayElementAssignable, acceptsNothing) Then
                            If matches Then
                                mismatch = "'" & name & "' expects " & expected & " for argument " & ToStr(index + 1) & ", but received " & actual & "." & ValueOrAdvice(expected, actual)
                            End If
                            matches = False
                        End If
                    Next index
                    expectedSignatures.Add("(" & Join(expectedTypes.ToArray(), ", ") & ")")
                End If
            Next signature
            If Not sawCount Then
                CompilerSyntax.Fail(span, "'" & name & "' expects " & Join(counts.ToArray(), " or ") & " arguments, but received " & ToStr(argumentTypes.Length) & ".")
            End If
            If expectedSignatures.Count = 1 Then
                CompilerSyntax.Fail(span, mismatch)
            End If
            CompilerSyntax.Fail(span, "'" & name & "' expects " & Join(expectedSignatures.ToArray(), " or ") & ", but received (" & Join(argumentTypes, ", ") & ").")
            Return ""
        End Function
    End Class
End Module
