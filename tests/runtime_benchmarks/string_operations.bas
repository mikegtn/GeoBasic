Function Work() As Integer
    Dim checksum As Integer = 0
    For i As Integer = 1 To 1500
        Dim id = ToStr(i)
        Dim region = ToStr(i Mod 97)
        Dim text = "item-" & id
        text = text & "/"
        text = text & region
        text = text & "/active"
        Dim marker = InStr(text, "/")
        Dim extracted = Mid(text, 6, marker - 6)
        Dim detail = Mid(text, marker + 1, i Mod 3 + 1)
        Dim tail = Right(text, 7)
        Dim detailPosition = InStr(text, detail)
        checksum = checksum + Len(text) + Len(extracted) + detailPosition + Len(detail)
        If extracted = id Then
            checksum = checksum + marker
        Else
            checksum = checksum - marker
        End If
        If detail = region Then
            checksum = checksum + Len(tail)
        Else
            checksum = checksum - Len(tail)
        End If
    Next i
    Return checksum
End Function
