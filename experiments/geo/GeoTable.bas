' Experimental geographical table. String keys identify features independently
' of their positions. Keep typed values in Data.Table and geometry in the layer.
Module GeoTable
    Import Data
    Import "PointRelation.bas"

    Type Candidate
        Key As String
        FeatureIndex As Integer
        Relation As PointRelation.Location
    End Type

    Type Association
        SourceRef As String
        Status As String
        Matches As Candidate[]
    End Type

    Function KeyAt(feature As JsonValue, column As String, index As Integer) As String
        Dim reason = $"Feature {index} missing text key '{column}'"
        Try
            Dim value = JsonString(JsonGet(JsonGet(feature, "properties"), column))
            If Trim(value) <> "" Then
                Return value
            End If
        Catch err As Exception
            Throw reason & " (" & err.Message & ")"
        End Try
        Throw reason
    End Function

    ' Use the original record, even when the input is sorted or filtered.
    Sub RequireKeys(rows As Data.Table, column As String)
        Dim seen = New Dictionary(Of String, Integer)()
        For i As Integer = 0 To rows.RowCount - 1
            Dim item = rows.Row(i)
            Dim recordNumber = item.Raw(column).Record
            If item.IsMissing(column) Then
                Throw $"Missing key '{column}' at record {recordNumber}"
            End If
            Dim value As String
            Try
                value = item.Text(column)
            Catch err As Exception
                Throw $"Expected text key '{column}' at record {recordNumber}"
            End Try
            If Trim(value) = "" Then
                Throw $"Missing key '{column}' at record {recordNumber}"
            End If
            If seen.ContainsKey(value) Then
                Throw $"Key '{column}' value '{value}' duplicated at records {seen[value]} and {recordNumber}"
            End If
            seen.Add(value, recordNumber)
        Next
    End Sub

    Class Layer
        Private shapes As PointRelation.PreparedLayer
        Private indices As Dictionary(Of String, Integer)
        Private keys As String[]
        Private keyName As String
        Private indexRows As Data.Table

        Public Sub New(features As JsonValue, column As String)
            If Trim(column) = "" Or column = "FeatureIndex" Or column = "Matched" Then
                Throw "Expected a nonempty feature key distinct from FeatureIndex and Matched"
            End If
            Me.shapes = PointRelation.Prepare(features)
            Me.indices = New Dictionary(Of String, Integer)()
            Me.keys = New String[Me.shapes.Count]
            Me.keyName = column
            Dim fields = New String[2]
            fields[0] = column
            fields[1] = "FeatureIndex"
            Dim rows = CsvAppendRow(CsvCreate(2), fields)
            For i As Integer = 0 To Me.shapes.Count - 1
                Dim value = KeyAt(Me.shapes.Source(i), column, i)
                If Me.indices.ContainsKey(value) Then
                    Throw $"Feature key '{column}' value '{value}' duplicated at indices {Me.indices[value]} and {i}"
                End If
                Me.indices.Add(value, i)
                Me.keys[i] = value
                fields[0] = value
                fields[1] = ToStr(i)
                rows = CsvAppendRow(rows, fields)
            Next
            Me.indexRows = Data.FromCsv(rows).ConvertColumn("FeatureIndex", Data.ColumnKind.Integer).Accepted
        End Sub

        Public ReadOnly Property Rows As Data.Table
            Get
                Return Me.indexRows
            End Get
        End Property

        Public ReadOnly Property KeyColumn As String
            Get
                Return Me.keyName
            End Get
        End Property

        Public Function IndexOf(key As String) As Integer
            If Not Me.indices.ContainsKey(key) Then
                Throw $"Unknown feature key '{key}'"
            End If
            Return Me.indices[key]
        End Function

        Public Function Source(key As String) As JsonValue
            Return Me.shapes.Source(Me.IndexOf(key))
        End Function

        Public Function Lookup(attributes As Data.Table, column As String) As Table
            Return New Table(Me, attributes, column)
        End Function

        ' One candidate for every matching feature, in source order.
        Public Function Candidates(sourceRef As String, x As Decimal, y As Decimal) As Association
            If Trim(sourceRef) = "" Then
                Throw "Missing point reference"
            End If
            Dim result As Association
            result.SourceRef = sourceRef
            result.Status = "unmatched"
            Dim found = New List(Of Candidate)()
            Dim hits = Me.shapes.ClassifyAll(x, y)
            For i As Integer = 0 To hits.Length - 1
                If hits[i] <> PointRelation.Location.Outside Then
                    Dim item As Candidate
                    item.Key = Me.keys[i]
                    item.FeatureIndex = i
                    item.Relation = hits[i]
                    found.Add(item)
                    If hits[i] = PointRelation.Location.Boundary Then
                        result.Status = "boundary"
                    ElseIf result.Status <> "boundary" Then
                        result.Status = "inside"
                    End If
                End If
            Next
            If found.Count > 1 Then
                result.Status = "multiple"
            End If
            result.Matches = found.ToArray()
            Return result
        End Function

        ' Opt-in policy for selection only. Allocation remains a caller decision.
        Public Function UniqueInterior(x As Decimal, y As Decimal) As String
            Dim result = Me.Candidates("selection", x, y)
            If result.Status = "inside" Then
                Return result.Matches[0].Key
            End If
            Return ""
        End Function
    End Class

    ' The grid can bind this view directly. A typed row is always addressed
    ' by its source key, independently of how a caller sorts a derived view.
    Class Table Implements Data.ITableView
        Private areas As Layer
        Private rows As Data.Table
        Private observations As Data.Table

        Public Sub New(layer As Layer, attributes As Data.Table, column As String)
            RequireKeys(attributes, column)
            Me.areas = layer
            Me.rows = layer.Rows.Lookup(attributes, layer.KeyColumn, column)
            Me.observations = attributes.Lookup(layer.Rows, column, layer.KeyColumn)
        End Sub

        Public ReadOnly Property Headings As String[]
            Get
                Return Me.rows.Headings
            End Get
        End Property

        Public ReadOnly Property Cells As CsvTable
            Get
                Return Me.rows.Cells
            End Get
        End Property

        Public ReadOnly Property ByFeature As Data.Table
            Get
                Return Me.rows
            End Get
        End Property

        Public ReadOnly Property ByAttribute As Data.Table
            Get
                Return Me.observations
            End Get
        End Property

        Public Function RowByKey(key As String) As Data.Row
            Return Me.rows.Row(Me.areas.IndexOf(key))
        End Function
    End Class

    ' The first table always has one row per point, even when its location
    ' is ambiguous. The detail table contains only references and relations.
    Type PointJoin
        ByPoint As Data.Table
        Candidates As Data.Table
    End Type

    Function Associate(layer As Layer, points As Data.Table, key As String, xColumn As String, yColumn As String) As PointJoin
        RequireKeys(points, key)
        Dim summaries = CsvAppendRow(CsvCreate(3), Split("SourceRef,PointStatus,CandidateCount", ","))
        Dim details = CsvAppendRow(CsvCreate(5), Split("SourceRef,SourceRecord,FeatureKey,FeatureIndex,Relation", ","))
        Dim summary = New String[3]
        Dim link = New String[5]
        For i As Integer = 0 To points.RowCount - 1
            Dim item = points.Row(i)
            Dim reference = item.Text(key)
            Dim recordNumber = item.Raw(key).Record
            Dim result As Association
            Try
                result = layer.Candidates(reference, item.DecimalValue(xColumn), item.DecimalValue(yColumn))
            Catch err As Exception
                Throw $"Point '{reference}' at record {recordNumber}: {err.Message}"
            End Try
            summary[0] = result.SourceRef
            summary[1] = result.Status
            summary[2] = ToStr(result.Matches.Length)
            summaries = CsvAppendRow(summaries, summary)
            For Each hit In result.Matches
                link[0] = result.SourceRef
                link[1] = ToStr(recordNumber)
                link[2] = hit.Key
                link[3] = ToStr(hit.FeatureIndex)
                link[4] = "inside"
                If hit.Relation = PointRelation.Location.Boundary Then
                    link[4] = "boundary"
                End If
                details = CsvAppendRow(details, link)
            Next
        Next

        Dim status = Data.FromCsv(summaries).ConvertColumn("CandidateCount", Data.ColumnKind.Integer).Accepted
        ' The internal lookup always finds a summary. Its Matched flag says
        ' nothing about the location, so expose only the genuine spatial status.
        Dim names = points.Headings
        Dim selected = New String[names.Length + 2]
        For j As Integer = 0 To names.Length - 1
            selected[j] = names[j]
        Next
        selected[names.Length] = "PointStatus"
        selected[names.Length + 1] = "CandidateCount"
        Dim output As PointJoin
        output.ByPoint = points.Lookup(status, key, "SourceRef").SelectColumns(selected)
        Dim links = Data.FromCsv(details).ConvertColumn("SourceRecord", Data.ColumnKind.Integer).Accepted
        output.Candidates = links.ConvertColumn("FeatureIndex", Data.ColumnKind.Integer).Accepted
        Return output
    End Function

    Function Prepare(features As JsonValue, column As String) As Layer
        Return New Layer(features, column)
    End Function
End Module
