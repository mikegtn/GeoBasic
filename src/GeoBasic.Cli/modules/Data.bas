' Typed views of a bounded input. Source coordinates belong to the underlying
' snapshot. A preview or conversion never replaces the caller's evidence.
Module Data
    Enum ColumnKind
        String
        Integer
        Decimal
        Boolean
        DateTime
    End Enum

    Enum CellKind
        Missing
        Text
        Number
        Boolean
        Date
        Formula
        Error
    End Enum

    Interface ITableView
        ReadOnly Property Headings As String[]
        ReadOnly Property Cells As CsvTable
    End Interface

    ' A diagnostic is copied by value, including its original source coordinates.
    Type Diagnostic
        Source As String
        Sheet As String
        Record As Integer
        FirstLine As Integer
        LastLine As Integer
        Cell As String
        Column As String
        Raw As String
        Code As String
    End Type

    ' Keep the native wire format private. The row and column choose one
    ' immutable source token even after that column has been converted.
    Class RawCell
        Private parts As String[]

        Public Sub New(snapshot As DataSnapshot, index As Integer, column As String)
            Me.parts = DataRaw(snapshot, index, column)
        End Sub

        Public ReadOnly Property Source As String
            Get
                Return Me.parts[0]
            End Get
        End Property

        Public ReadOnly Property Sheet As String
            Get
                Return Me.parts[1]
            End Get
        End Property

        Public ReadOnly Property Record As Integer
            Get
                Return ToInt(Me.parts[2])
            End Get
        End Property

        Public ReadOnly Property FirstLine As Integer
            Get
                Return ToInt(Me.parts[3])
            End Get
        End Property

        Public ReadOnly Property LastLine As Integer
            Get
                Return ToInt(Me.parts[4])
            End Get
        End Property

        Public ReadOnly Property Cell As String
            Get
                Return Me.parts[5]
            End Get
        End Property

        Public ReadOnly Property Column As String
            Get
                Return Me.parts[6]
            End Get
        End Property

        Public ReadOnly Property Kind As CellKind
            Get
                Dim name = Me.parts[7]
                If name = "Missing" Then
                    Return CellKind.Missing
                ElseIf name = "Text" Then
                    Return CellKind.Text
                ElseIf name = "Number" Then
                    Return CellKind.Number
                ElseIf name = "Boolean" Then
                    Return CellKind.Boolean
                ElseIf name = "Date" Then
                    Return CellKind.Date
                ElseIf name = "Formula" Then
                    Return CellKind.Formula
                ElseIf name = "Error" Then
                    Return CellKind.Error
                End If
                Throw "Unknown source cell kind '" & name & "'."
            End Get
        End Property

        Public ReadOnly Property Raw As String
            Get
                Return Me.parts[8]
            End Get
        End Property

        Public ReadOnly Property Date1904 As Boolean
            Get
                Return Me.parts[9] = "True"
            End Get
        End Property
    End Class

    Class Row
        Private snapshot As DataSnapshot
        Private index As Integer

        Public Sub New(snapshot As DataSnapshot, index As Integer)
            If index < 0 Or index >= DataRowCount(snapshot) Then
                Throw "Row index is outside the table."
            End If
            Me.snapshot = snapshot
            Me.index = index
        End Sub

        Public Function Raw(column As String) As RawCell
            Return New RawCell(Me.snapshot, Me.index, column)
        End Function

        Public Function IsMissing(column As String) As Boolean
            Return DataMissing(Me.snapshot, Me.index, column)
        End Function

        Public Function Text(column As String) As String
            Return DataText(Me.snapshot, Me.index, column)
        End Function

        Public Function IntegerValue(column As String) As Integer
            Return DataInteger(Me.snapshot, Me.index, column)
        End Function

        Public Function DecimalValue(column As String) As Decimal
            Return DataDecimal(Me.snapshot, Me.index, column)
        End Function

        Public Function BooleanValue(column As String) As Boolean
            Return DataBoolean(Me.snapshot, Me.index, column)
        End Function

        Public Function DateValue(column As String) As DateTime
            Return DataDateTime(Me.snapshot, Me.index, column)
        End Function
    End Class

    Delegate Function RowPredicate(item As Row) As Boolean

    Class Groups
        Private snapshot As DataSnapshot
        Private key As String

        Public Sub New(snapshot As DataSnapshot, key As String)
            If Not DataHeadings(snapshot).Contains(key) Then
                Throw "Unknown group column '" & key & "'."
            End If
            Me.snapshot = snapshot
            Me.key = key
        End Sub

        Public ReadOnly Property GroupCount As Integer
            Get
                Return DataGroupCount(Me.snapshot, Me.key)
            End Get
        End Property

        Public Function Members(index As Integer) As Table
            Return New Table(DataMembers(Me.snapshot, Me.key, index))
        End Function

        Public Function Count() As Table
            Return New Table(DataCountBy(Me.snapshot, Me.key))
        End Function

        Public Function Sum(column As String) As Table
            Return New Table(DataGroupSum(Me.snapshot, Me.key, column))
        End Function
    End Class

    Class Table Implements ITableView
        Private snapshot As DataSnapshot

        Public Sub New(snapshot As DataSnapshot)
            If snapshot = Nothing Then
                Throw "A table requires a snapshot."
            End If
            Me.snapshot = snapshot
        End Sub

        Public ReadOnly Property RowCount As Integer
            Get
                Return DataRowCount(Me.snapshot)
            End Get
        End Property

        Public ReadOnly Property Headings As String[]
            Get
                Return DataHeadings(Me.snapshot)
            End Get
        End Property

        Public ReadOnly Property Cells As CsvTable
            Get
                Return DataCells(Me.snapshot)
            End Get
        End Property

        Public Function Row(index As Integer) As Row
            Return New Row(Me.snapshot, index)
        End Function

        Public Function Preview(offset As Integer, limit As Integer) As Table
            Return New Table(DataPreview(Me.snapshot, offset, limit))
        End Function

        Public Function SelectColumns(names As String[]) As Table
            Return New Table(DataSelectColumns(Me.snapshot, names))
        End Function

        Public Function Rename(oldName As String, newName As String) As Table
            Return New Table(DataRename(Me.snapshot, oldName, newName))
        End Function

        Public Function Filter(predicate As RowPredicate) As Table
            If predicate = Nothing Then
                Throw "Filter requires a row predicate."
            End If
            ' Dispatch through GeoBasic so closures, failures and source spans
            ' behave exactly as in an ordinary loop. Publish only on success.
            Dim keep = New Boolean[Me.RowCount]
            For i As Integer = 0 To keep.Length - 1
                keep[i] = predicate.Invoke(Me.Row(i))
            Next i
            Return New Table(DataFilter(Me.snapshot, keep))
        End Function

        Public Function SortBy(name As String, descending As Boolean) As Table
            Return New Table(DataSortBy(Me.snapshot, name, descending))
        End Function

        Public Function Lookup(other As Table, leftKey As String, rightKey As String) As Table
            Return New Table(DataLookup(Me.snapshot, other.snapshot, leftKey, rightKey))
        End Function

        Public Sub WriteCsv(path As String)
            DataWriteCsv(Me.snapshot, path, False)
        End Sub

        Public Sub WriteDisplayCsv(path As String)
            DataWriteCsv(Me.snapshot, path, True)
        End Sub

        Public Function ConvertColumn(name As String, kind As ColumnKind) As Conversion
            Dim target = ""
            If kind = ColumnKind.String Then
                target = "String"
            ElseIf kind = ColumnKind.Integer Then
                target = "Integer"
            ElseIf kind = ColumnKind.Decimal Then
                target = "Decimal"
            ElseIf kind = ColumnKind.Boolean Then
                target = "Boolean"
            ElseIf kind = ColumnKind.DateTime Then
                target = "DateTime"
            End If
            Return New Conversion(DataConvert(Me.snapshot, name, target))
        End Function

        Public Function GroupBy(name As String) As Groups
            Return New Groups(Me.snapshot, name)
        End Function

        Public Function DecimalValues(name As String) As Decimal[]
            If Not Me.Headings.Contains(name) Then
                Throw "Unknown column '" & name & "'."
            End If
            Dim values As Decimal[] = New Decimal[Me.RowCount]
            For i As Integer = 0 To values.Length - 1
                values[i] = DataDecimal(Me.snapshot, i, name)
            Next i
            Return values
        End Function

        Public Function Sum(name As String) As Decimal
            If Not Me.Headings.Contains(name) Then
                Throw "Unknown column '" & name & "'."
            End If
            Dim total As Decimal
            For i As Integer = 0 To Me.RowCount - 1
                total += DataDecimal(Me.snapshot, i, name)
            Next i
            Return total
        End Function
    End Class

    Class Conversion
        Private acceptedTable As Table
        Private problems As Table
        Private rejectedSource As DataSnapshot
        Private issues As Diagnostic[]

        Public Sub New(result As DataSnapshot)
            Me.acceptedTable = New Table(result)
            Me.problems = New Table(DataDiagnostics(result))
            Me.rejectedSource = DataRejectedRows(result)
        End Sub

        Public ReadOnly Property Accepted As Table
            Get
                Return Me.acceptedTable
            End Get
        End Property

        ' A single conversion currently has one diagnostic per rejected row.
        ' RejectedRow always accesses the original evidence, never this projection.
        Public ReadOnly Property Rejected As Table
            Get
                Return Me.problems
            End Get
        End Property

        Public ReadOnly Property DiagnosticsTable As Table
            Get
                Return Me.problems
            End Get
        End Property

        Public Function RejectedRow(index As Integer) As Row
            Return New Row(Me.rejectedSource, index)
        End Function

        Public ReadOnly Property Diagnostics As Diagnostic[]
            Get
                If Me.issues = Nothing Then
                    Dim items = New Diagnostic[Me.problems.RowCount]
                    For i As Integer = 0 To items.Length - 1
                        Dim problem = Me.problems.Row(i)
                        Dim item As Diagnostic
                        item.Source = problem.Text("Source")
                        item.Sheet = problem.Text("Sheet")
                        item.Record = problem.IntegerValue("Record")
                        item.FirstLine = problem.IntegerValue("FirstLine")
                        item.LastLine = problem.IntegerValue("LastLine")
                        item.Cell = problem.Text("Cell")
                        item.Column = problem.Text("Column")
                        item.Raw = problem.Text("Raw")
                        item.Code = problem.Text("Code")
                        items[i] = item
                    Next i
                    Me.issues = items
                End If
                Return Me.issues.Copy()
            End Get
        End Property
    End Class

    Class CsvReader
        Private cursor As DataCursor

        Public Sub New(path As String, batchSize As Integer)
            Me.cursor = DataCursorOpen(path, batchSize)
        End Sub

        Public Function ReadBatch() As Table
            Dim batch = DataCursorRead(Me.cursor)
            If batch = Nothing Then
                Return Nothing
            End If
            Return New Table(batch)
        End Function

        Public Sub Close()
            DataCursorClose(Me.cursor)
        End Sub
    End Class

    Function OpenCsv(path As String, batchSize As Integer) As CsvReader
        Return New CsvReader(path, batchSize)
    End Function

    Function FromCsv(source As CsvTable) As Table
        Return New Table(DataFromCsv(source))
    End Function

    Function ReadCsv(path As String) As Table
        Return New Table(DataSnapshotCsv(path))
    End Function

    Function ReadExcel(path As String, sheet As String, headerRow As Integer) As Table
        Return New Table(DataSnapshotExcel(path, sheet, headerRow))
    End Function

    Sub BindTable(grid As UIElement, view As ITableView)
        DataBindView(grid, view.Headings, view.Cells)
    End Sub
End Module
