' JSON presentation, JSON Pointer and JSON Merge Patch for GeoBasic.
' Examples: https://github.com/mikegtn/GeoBasic/blob/main/docs/json-utils.md
Module JsonUtils
    ' Strict formatting for JSON text. ParseJson reports malformed input.
    Function FormatText(text As String) As String
        Return Format(ParseJson(text))
    End Function

    Function Format(value As JsonValue) As String
        Return FormatWithIndent(value, "  ")
    End Function

    ' For mixed output, leave ordinary text and incomplete JSON untouched.
    Function FormatIfJson(text As String) As String
        Dim first = Left(Trim(text), 1)
        If first <> "{" And first <> "[" Then
            Return text
        End If
        Dim value As JsonValue
        Try
            value = ParseJson(text)
        Catch err As Exception
            Return text
        End Try
        Return Format(value)
    End Function

    ' Work on validated JSON so only whitespace changes, even for very large numbers.
    Function FormatWithIndent(value As JsonValue, indent As String) As String
        If InStrNotAny(indent, " " & CharFromCode(9), 1) <> 0 Then
            Throw "Indentation may contain only spaces and tabs."
        End If
        Dim text = JsonText(value)
        If JsonKind(value) <> "Object" And JsonKind(value) <> "Array" Then
            Return text
        End If

        Dim whitespace = " " & CharFromCode(9) & CharFromCode(10) & CharFromCode(13)
        Dim quote = CharFromCode(34)
        Dim stops = quote & "\"
        Dim lines = New List(Of String)()
        Dim pad As String
        Dim line As String
        Dim pos = 1
        While pos > 0
            Dim start = pos
            Dim token = Mid(text, pos, 1)
            pos += 1
            Select Case token
                Case "{", "["
                    pos = InStrNotAny(text, whitespace, pos)
                    Dim following = Mid(text, pos, 1)
                    If following = "}" Or following = "]" Then
                        line &= token & following
                        pos += 1
                    Else
                        lines.Add(line & token)
                        pad &= indent
                        line = pad
                    End If
                Case "}", "]"
                    lines.Add(line)
                    pad = Left(pad, Len(pad) - Len(indent))
                    line = pad & token
                Case ","
                    lines.Add(line & ",")
                    line = pad
                Case ":"
                    line &= ": "
                Case quote
                    ' Skip escaped characters and copy the entire quoted token once.
                    pos = InStrAny(text, stops, pos)
                    While Mid(text, pos, 1) = "\"
                        pos = InStrAny(text, stops, pos + 2)
                    End While
                    pos += 1
                    line &= Mid(text, start, pos - start)
                Case Else
                    ' A number, boolean or null ends at the next comma or closing bracket.
                    pos = InStrAny(text, ",]}", pos)
                    line &= Trim(Mid(text, start, pos - start))
            End Select
            pos = InStrNotAny(text, whitespace, pos)
        End While
        lines.Add(line)
        Return Join(lines.ToArray(), CharFromCode(10))
    End Function

    ' RFC 6901 string form. Each part is one unescaped key or array index.
    Function MakePointer(parts As String[]) As String
        Dim tokens = New List(Of String)()
        For Each part In parts
            tokens.Add("/" & Replace(Replace(part, "~", "~0"), "/", "~1"))
        Next part
        Return Join(tokens.ToArray(), "")
    End Function

    ' Invalid syntax raises an error. An unresolved path returns Nothing.
    ' A present JSON null remains a JsonValue whose kind is "Null".
    Function ResolvePointer(value As JsonValue, pointer As String) As JsonValue
        If pointer = "" Then
            Return value
        End If
        If Left(pointer, 1) <> "/" Then
            Throw "A JSON Pointer must be empty or start with '/'."
        End If
        Dim escapeAt = InStrAny(pointer, "~", 1)
        While escapeAt > 0
            Dim code = Mid(pointer, escapeAt + 1, 1)
            If code <> "0" And code <> "1" Then
                Throw "Use ~0 for '~' and ~1 for '/' in a JSON Pointer."
            End If
            escapeAt = InStrAny(pointer, "~", escapeAt + 2)
        End While

        Dim current = value
        For Each part In Split(Mid(pointer, 2, Len(pointer)), "/")
            Dim key = Replace(Replace(part, "~1", "/"), "~0", "~")
            Select Case JsonKind(current)
                Case "Object"
                    If Not JsonKeys(current).Contains(key) Then
                        Return Nothing
                    End If
                    current = JsonGet(current, key)
                Case "Array"
                    Dim count = JsonLength(current)
                    ' Reject oversized indices before attempting an integer conversion.
                    If key = "" Or Len(key) > Len(ToStr(count)) Or InStrNotAny(key, "0123456789", 1) > 0 Then
                        Return Nothing
                    End If
                    If Len(key) > 1 And Left(key, 1) = "0" Then
                        Return Nothing
                    End If
                    Dim index = ToInt(key)
                    If index >= count Then
                        Return Nothing
                    End If
                    current = JsonAt(current, index)
                Case Else
                    Return Nothing
            End Select
        Next part
        Return current
    End Function

    ' RFC 7396. Null members remove keys. Arrays and scalar patches replace the target.
    Function MergePatch(target As JsonValue, patch As JsonValue) As JsonValue
        If JsonKind(patch) <> "Object" Then
            Return patch
        End If
        Dim members = New Dictionary(Of String, JsonValue)()
        If target <> Nothing And JsonKind(target) = "Object" Then
            members = JsonDeserialize(Of Dictionary(Of String, JsonValue))(target)
        End If
        For Each change In JsonDeserialize(Of Dictionary(Of String, JsonValue))(patch)
            Select Case JsonKind(change.Value)
                Case "Null"
                    members.Remove(change.Key)
                Case "Object"
                    Dim previous As JsonValue = Nothing
                    If members.ContainsKey(change.Key) Then
                        previous = members[change.Key]
                    End If
                    members[change.Key] = MergePatch(previous, change.Value)
                Case Else
                    members[change.Key] = change.Value
            End Select
        Next change
        Return ParseJson(JsonSerialize(members))
    End Function
End Module
