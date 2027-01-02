' Run with the temporary inputs prepared by data_stream.py.
Import Data

Sub ExpectClosed(reader As Data.CsvReader)
    Try
        Dim part = reader.ReadBatch()
    Catch err As Exception
        If InStr(err.Message, "closed") > 0 Then
            Return
        End If
        Throw err.Message
    End Try
    Throw "Read after close returned a batch or EOF"
End Sub

Sub CheckMixed(path As String, size As Integer)
    Dim reader = Data.OpenCsv(path, size)
    Dim other = reader
    Dim seen = 0
    Dim accepted = 0
    Dim rejected = 0
    Dim total As Decimal
    Dim first As Data.Table
    Try
        Dim part = reader.ReadBatch()
        first = part
        While part <> Nothing
            If part.RowCount < 1 Or part.RowCount > size Or Join(part.Headings, ",") <> "Key,Amount,Note" Then
                Throw "Invalid batch shape"
            End If
            For i As Integer = 0 To part.RowCount - 1
                seen += 1
                Dim cell = part.Row(i).Raw("Note")
                If cell.Source <> path Or cell.Record <> seen Or cell.Column <> "Note" Then
                    Throw "Missing source or discontinuous record numbers"
                End If
                If seen = 2 And (cell.FirstLine <> 3 Or cell.LastLine <> 4) Then
                    Throw "Multiline record lost its physical lines"
                End If
                If seen = 3 And (cell.FirstLine <> 5 Or cell.Raw <> "say ""yes""") Then
                    Throw "Quote or next physical line changed"
                End If
            Next
            Dim result = part.ConvertColumn("Amount", Data.ColumnKind.Decimal)
            accepted += result.Accepted.RowCount
            For Each value In result.Accepted.DecimalValues("Amount")
                total += value
            Next
            For Each issue In result.Diagnostics
                rejected += 1
                If issue.Record <> 2 + rejected Or issue.FirstLine <> 4 + rejected Then
                    Throw "Diagnostics lost their positions across batches"
                End If
                If (rejected = 1 And issue.Code <> "empty") Or (rejected = 2 And issue.Code <> "invalid_decimal") Then
                    Throw "Wrong issue code"
                End If
            Next
            part = reader.ReadBatch()
        End While
        If reader.ReadBatch() <> Nothing Then
            Throw "EOF must be repeatable"
        End If
    Finally
        reader.Close()
        other.Close()
    End Try
    ExpectClosed(other)
    If first.Row(0).Text("Key") <> "001" Or first.Row(0).Text("Note") <> "a,b" Then
        Throw "Earlier snapshots changed or expired"
    End If
    If seen <> 5 Or accepted <> 3 Or rejected <> 2 Or total <> -2.495D Then
        Throw "Wrong mixed result"
    End If
End Sub

Sub ExpectOpenError(path As String, size As Integer, expected As String)
    Try
        Dim reader = Data.OpenCsv(path, size)
        reader.Close()
    Catch err As Exception
        If InStr(err.Message, expected) > 0 Then
            Return
        End If
        Throw err.Message
    End Try
    Throw "Open accepted an invalid header or batch size"
End Sub

Sub ExpectLateError(path As String, reason As String)
    Dim reader = Data.OpenCsv(path, 1)
    Dim active = 0
    Dim staged = 0
    Try
        Dim part = reader.ReadBatch()
        While part <> Nothing
            staged += part.RowCount
            part = reader.ReadBatch()
        End While
        active = staged
    Catch err As Exception
        If InStr(err.Message, reason) = 0 Or InStr(err.Message, path) = 0 Then
            Throw err.Message
        End If
        ExpectClosed(reader)
    Finally
        reader.Close()
    End Try
    If active <> 0 Or staged = 0 Then
        Throw "Failed read activated a partial result or did not reach the bad record"
    End If
End Sub

CheckMixed("mixed.csv", 1)
CheckMixed("bom.csv", 2)
CheckMixed("bom.csv", 100)
ExpectOpenError("small.csv", 0, "batch size")
ExpectOpenError("small.csv", -1, "batch size")
ExpectOpenError("small.csv", 500001, "field limit")
ExpectOpenError("small.csv", 9223372036854775807, "batch size")
ExpectOpenError("duplicate.csv", 1, "heading")
ExpectOpenError("blank.csv", 1, "heading")
ExpectOpenError("empty.csv", 1, "heading")
ExpectLateError("broken.csv", "unterminated_quote at line 3")
ExpectLateError("wide.csv", "line 3")
ExpectLateError("short.csv", "line 3")
ExpectLateError("invalid-utf8.csv", "UTF-8")
Dim onlyHeadings = Data.OpenCsv("header.csv", 1)
Try
    If onlyHeadings.ReadBatch() <> Nothing Then
        Throw "Header-only CSV should return EOF"
    End If
Finally
    onlyHeadings.Close()
End Try
Dim partial = Data.OpenCsv("small.csv", 1)
partial.Close()
ExpectClosed(partial)
Print "PASS stream snapshots, coordinates, limits, EOF and failure"
