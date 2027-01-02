' The desktop map and the browser check use the same synthetic reporting contract.
' Pence are signed integers per observation and Decimal for totals.
Module AreaReports
    Import Data

    Class Result
        Public ByFeature As Data.Table
        Public ByPayment As Data.Table
        Public Mapped As Decimal
        Public Unmatched As Decimal
        Public InputTotal As Decimal
    End Class

    Function RequireIntegers(source As Data.Table, name As String) As Data.Table
        Dim result = source.ConvertColumn(name, Data.ColumnKind.Integer)
        If result.Rejected.RowCount <> 0 Then
            Dim issue = result.Diagnostics[0]
            Throw $"{name} on line {issue.FirstLine} has error {issue.Code}"
        End If
        Return result.Accepted
    End Function

    Function Attach(features As JsonValue, raw As Data.Table, basis As String) As Result
        Dim report = New Result()
        If basis <> "accepted" And basis <> "adjusted" Then
            Throw "Unknown basis"
        End If
        If raw.RowCount = 0 Or raw.Headings.Length <> 8 Or Join(raw.Headings, ",") <> "authority_code,boundary_vintage,period_start,period_end,basis,amount_pence,coverage_status,rejection_count" Then
            Throw "Wrong summary schema or no rows"
        End If
        Dim source = RequireIntegers(RequireIntegers(raw, "amount_pence"), "rejection_count")
        For r As Integer = 0 To source.RowCount - 1
            Dim row = source.Row(r)
            If row.Text("boundary_vintage") <> "2025-04-01" Or row.Text("period_start") <> "2025-12-01" Or row.Text("period_end") <> "2025-12-31" Or row.Text("basis") <> basis Then
                Throw "Mixed vintage, period or basis"
            End If
            If Trim(row.Text("authority_code")) = "" Then
                Throw "Missing summary code"
            End If
            Dim count = row.IntegerValue("rejection_count")
            Dim status = row.Text("coverage_status")
            If status <> "complete" And status <> "incomplete" Then
                Throw "Unrecognised coverage"
            End If
            If count < 0 Or (count > 0 And status <> "incomplete") Then
                Throw "Conflicting rejection count"
            End If
            report.InputTotal += row.IntegerValue("amount_pence")
        Next

        Dim codes = CsvAppendRow(CsvCreate(1), Split("authority_code", ","))
        For i As Integer = 0 To JsonLength(features) - 1
            Dim props = JsonGet(JsonAt(features, i), "properties")
            Dim field = New String[1]
            field[0] = JsonString(JsonGet(props, "authority_code"))
            If JsonString(JsonGet(props, "boundary_vintage")) <> "2025-04-01" Or Trim(field[0]) = "" Then
                Throw "Invalid area code or vintage"
            End If
            codes = CsvAppendRow(codes, field)
        Next

        ' Both sides require unique codes. Keep feature order for styling and publication
        ' order for unmatched records. Each Lookup checks the right-hand side for duplicates.
        Dim boundaries = Data.FromCsv(codes)
        report.ByFeature = boundaries.Lookup(source, "authority_code", "authority_code")
        report.ByPayment = source.Lookup(boundaries, "authority_code", "authority_code")

        For i As Integer = 0 To report.ByFeature.RowCount - 1
            Dim area = report.ByFeature.Row(i)
            If area.BooleanValue("Matched") Then
                report.Mapped += area.IntegerValue("amount_pence")
            ElseIf Not area.IsMissing("amount_pence") Then
                Throw "Unmatched area acquired an amount"
            End If
        Next
        For r As Integer = 0 To report.ByPayment.RowCount - 1
            Dim payment = report.ByPayment.Row(r)
            If Not payment.BooleanValue("Matched") Then
                report.Unmatched += payment.IntegerValue("amount_pence")
            End If
        Next
        If report.Mapped + report.Unmatched <> report.InputTotal Then
            Throw "Reconciliation failed"
        End If
        Return report
    End Function
End Module
