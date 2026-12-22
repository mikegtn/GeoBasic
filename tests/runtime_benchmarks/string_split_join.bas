Function Work() As Integer
    Dim checksum As Integer = 0
    For i As Integer = 1 To 1500
        Dim number = ToStr(i Mod 101)
        Dim alternate = ToStr(i Mod 17)
        Dim text = "  North-" & number
        text = text & ",,SOUTH-"
        text = text & alternate
        text = text & ",east-"
        text = text & number
        text = text & ",  "
        Dim trimmed = Trim(text)
        Dim parts = Split(trimmed, ",")
        Dim joined = Join(parts, "|")
        Dim upper = UCase(joined)
        Dim replaced = Replace(upper, "SOUTH", "S")
        Dim lower = LCase(replaced)
        Dim eastPosition = InStr(lower, "|east-")
        checksum = checksum + Len(trimmed) + parts.Length + Len(joined) + Len(lower) + eastPosition
        If parts[1] = "" And parts[4] = "" Then
            checksum = checksum + 1
        End If
    Next i
    Return checksum
End Function
