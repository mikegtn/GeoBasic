using GeoBasic.Core;

internal static class DatabaseTests
{
    public static void CrudAndMapping()
    {
        const string source = """
            Class Station
                Public Code As String
                Public Name As String?
                Public Platforms As Integer?
            End Class
            Type StationRecord
                Crs As String
                DisplayName As String?
            End Type
            Dim db = New Database("SQLite", "Data Source=:memory:")
            db.Open()
            Try
                Print db.IsOpen
                Print db.SupportsTransactions
                Print db.SupportsSavepoints
                db.ExecuteSql("CREATE TABLE stations (code TEXT PRIMARY KEY NOT NULL, name TEXT, platforms INTEGER)")
                Dim station = New Station()
                station.Code = "BRI"
                station.Name = Nothing
                station.Platforms = Nothing
                Print db.Insert("stations", station)
                Dim query = New DBQuery("stations").Where("code", "=", New DBValue("BRI"))
                Dim items = db.Select(Of Station[])(query)
                Print items.Len()
                Print items[0].Name = Nothing
                Print items[0].Platforms = Nothing
                Dim changes = New Dictionary(Of String,DBValue)()
                changes.Add("name", New DBValue("Bristol Temple Meads"))
                changes.Add("platforms", New DBValue(13))
                Print db.Update(query, changes)
                Dim matching = db.SelectOne(Of Station)(query)
                Print matching.Name
                Print matching.Platforms
                Dim raw = db.Select(query)
                Print raw[0]["code"].ToStr()
                Print raw[0]["platforms"].ToInt()
                Dim columns = New String[2]
                columns[0] = "code"
                columns[1] = "name"
                Dim map = New Dictionary(Of String,String)()
                map.Add("code", "Crs")
                map.Add("name", "DisplayName")
                Dim mapped = db.Select(Of List(Of StationRecord))(query.Project(columns), map)
                Print mapped[0].Crs
                Print mapped[0].DisplayName
                Dim parameters = New Dictionary(Of String,DBValue)()
                parameters.Add("code", New DBValue("BRI' OR 1=1 --"))
                Dim filtered = db.QuerySql("SELECT code FROM stations WHERE code = @code", parameters)
                Print filtered.Count
                Print db.Exists(query)
                Print db.Count(New DBQuery("stations"))
                Try
                    db.Delete(New DBQuery("stations"))
                    Print "unsafe delete"
                Catch err
                    Print "guarded"
                End Try
                Print db.Count(New DBQuery("stations"))
                Print db.Delete(query)
                Print db.Count(New DBQuery("stations"))
            Finally
                db.Close()
            End Try
            Print db.IsOpen
            """;
        WithProgram(source, (path, compiled) =>
        {
            foreach (var entry in new[] { path, compiled })
                RequireOutput(Run(entry), ["True", "True", "True", "1", "1", "True", "True", "1",
                    "Bristol Temple Meads", "13", "BRI", "13", "BRI", "Bristol Temple Meads", "0", "True", "1",
                    "guarded", "1", "1", "0", "False"]);
        });
        CheckProjectionOrder();
        CheckProjectionValues();
        CheckCompleteProjectionShape();
        CheckOwnedProjectionRecord();
        CheckDatabaseValueSnapshot();
    }

    private static void CheckProjectionValues()
    {
        const string source = """
            Type Observation
                Label As String
                Count As Integer
            End Type
            Class Target
                Public Label As String
                Public Count As Integer
            End Class
            Class WithSetter
                Private stored As String
                Public Count As Integer
                Public Property Label As String
                    Get
                        Return Me.stored
                    End Get
                    Set
                        Print ToStr(Me.Count) & ":" & Value
                        Me.stored = Value
                    End Set
                End Property
                Public Sub New()
                    Print "new"
                End Sub
            End Class
            Function ReplaceRecord(rows As Observation[]) As String
                Dim replacement As Observation
                replacement.Label = "replacement"
                replacement.Count = 99
                rows[0] = replacement
                Return "after"
            End Function
            Dim db = New Database("SQLite", "Data Source=:memory:")
            db.Open()
            Try
                db.ExecuteSql("CREATE TABLE source (label TEXT, count INTEGER)")
                db.ExecuteSql("INSERT INTO source VALUES ('a',1),('b',2)")
                Dim records = db.Select(Of Observation[])(New DBQuery("source").OrderBy("label"))
                Dim copied = records[0]
                copied.Label = "copy"
                Print records[0].Label
                records[1] = records[0]
                records[1].Label = "assigned"
                Print records[0].Label
                records[0].Label = ReplaceRecord(records)
                Print records[0].Label
                Print records[0].Count
                Dim classes = db.Select(Of Target[])(New DBQuery("source").OrderBy("label"))
                Dim alias = classes[0]
                alias.Label = "changed"
                Print classes[0].Label
                classes[1] = classes[0]
                classes[1].Count = 10
                Print alias.Count
                Try
                    Transaction
                        records[0].Label = "discard"
                        classes[0].Count = 20
                        classes[0] = New Target()
                        Throw "rollback"
                    End Transaction
                Catch
                    Print records[0].Label
                    Print classes[0].Count
                    Print alias.Count
                End Try
                Dim setters = db.QuerySql(Of WithSetter[])("SELECT count AS Count, label AS Label FROM source ORDER BY label")
                Print setters[0].Label
                Print setters[1].Label
            Finally
                db.Close()
            End Try
            """;
        WithProgram(source, (path, compiled) =>
        {
            foreach (var entry in new[] { path, compiled })
                RequireOutput(Run(entry), ["a", "a", "after", "99", "changed", "10", "after", "10", "10",
                    "new", "1:a", "new", "2:b", "a", "b"]);
        });
    }

    private static void CheckOwnedProjectionRecord()
    {
        var record = new BasicRecord("Observation");
        record.Fields.Add("Label", new Cell("String", "a"));
        var array = BasicArray.FromOwnedRecords("Observation", [record], default);
        var original = array.ElementAt(0, default);
        if (!ReferenceEquals(original.Value, record))
            throw new InvalidOperationException("The fresh projection record was copied during insertion.");
        var copy = (BasicRecord)array.ReadVmValueAt(0).ToObject()!;
        copy.Fields["Label"].Assign("copy");
        if (record.Fields["Label"].Value as string != "a")
            throw new InvalidOperationException("Reading an array element did not copy its record.");
        original.Assign(copy);
        if (!ReferenceEquals(original.Value, record) || record.Fields["Label"].Value as string != "copy")
            throw new InvalidOperationException("Assigning a projected record did not preserve its field addresses.");
    }

    private static void CheckCompleteProjectionShape()
    {
        const string source = """
            Type DataRecord
                Number As Integer
                Status As Boolean
                Measure As Double
                Text As String?
                Raw As Integer[]
            End Type
            Class DataRow
                Public Number As Integer
                Public Property Status As Boolean
                Public Measure As Double
                Public Text As String?
                Public Raw As Integer[]
            End Class
            Type PartialRecord
                Number As Integer
                Nested As DataRecord
            End Type
            Class PartialRow
                Public Number As Integer
                Public Nested As DataRecord
            End Class
            Type BinaryRecord
                Raw As DBValue
            End Type
            Class BinaryRow
                Public Raw As DBValue
            End Class
            Dim db = New Database("SQLite", "Data Source=:memory:")
            db.Open()
            Try
                db.ExecuteSql("CREATE TABLE data (num INTEGER, flag INTEGER, measure REAL, text TEXT, payload BLOB)")
                db.ExecuteSql("INSERT INTO data VALUES (1,1,1.25,'first',X'01'),(2,0,3.5,NULL,X'0203')")
                Dim map = New Dictionary(Of String,String)()
                map.Add("num", "number")
                map.Add("flag", "status")
                map.Add("payload", "raw")
                Dim query = New DBQuery("data").Project(Split("payload,text,measure,flag,num", ",")).OrderBy("num")
                Dim objects = db.Select(Of DataRow[])(query, map)
                Dim records = db.Select(Of DataRecord[])(query, map)
                Print objects[1].Number = 2 And Not objects[1].Status And objects[1].Measure = 3.5
                Print records[1].Number = 2 And Not records[1].Status And records[1].Measure = 3.5
                Print objects[1].Text = Nothing And records[1].Text = Nothing
                Print objects[1].Raw[1] = 3 And records[1].Raw[1] = 3
                Dim sql = "SELECT payload AS Raw, text AS Text, measure AS Measure, flag AS Status, num AS Number FROM data ORDER BY num"
                Dim sqlRecords = db.QuerySql(Of DataRecord[])(sql)
                Dim sqlObjects = db.QuerySql(Of DataRow[])(sql)
                Print sqlRecords[1].Number = 2 And Not sqlRecords[1].Status And sqlRecords[1].Measure = 3.5
                Print sqlObjects[1].Number = 2 And Not sqlObjects[1].Status And sqlObjects[1].Measure = 3.5
                Dim binaryRecords = db.QuerySql(Of BinaryRecord[])("SELECT payload AS Raw FROM data ORDER BY num")
                Dim binaryObjects = db.QuerySql(Of BinaryRow[])("SELECT payload AS Raw FROM data ORDER BY num")
                Dim recordBytes = binaryRecords[1].Raw.ToBytes()
                Dim objectBytes = binaryObjects[1].Raw.ToBytes()
                Print recordBytes[1] = 3 And objectBytes[1] = 3
                Dim copied = records[1]
                copied.Number = 20
                Print records[1].Number
                Dim alias = objects[1]
                alias.Number = 30
                Print objects[1].Number
                Try
                    Transaction
                        records[1].Number = 50
                        objects[1].Number = 60
                        Throw "rollback"
                    End Transaction
                Catch
                    Print records[1].Number
                    Print objects[1].Number
                End Try
                Dim partialRecords = db.QuerySql(Of PartialRecord[])("SELECT num AS Number FROM data ORDER BY num")
                Dim partialObjects = db.QuerySql(Of PartialRow[])("SELECT num AS Number FROM data ORDER BY num")
                partialRecords[1].Nested.Number = 10
                partialObjects[1].Nested.Number = 11
                Print partialRecords[0].Nested.Number
                Print partialObjects[0].Nested.Number
                Dim duplicateMap = New Dictionary(Of String,String)()
                duplicateMap.Add("num", "Number")
                Dim duplicateQuery = New DBQuery("data").ProjectAs("num", "num").ProjectAs("num", "number")
                Try
                    Dim invalid = db.Select(Of DataRecord[])(duplicateQuery, duplicateMap)
                Catch err
                    Print InStr(err.Message, "Multiple database columns refer to member") > 0
                End Try
                Try
                    Dim invalid = db.Select(Of DataRow[])(duplicateQuery, duplicateMap)
                Catch err
                    Print InStr(err.Message, "Multiple database columns refer to member") > 0
                End Try
                db.ExecuteSql("INSERT INTO data VALUES (3,2,9,NULL,X'01')")
                Try
                    Dim invalid = db.Select(Of DataRecord[])(query, map)
                Catch err
                    Print InStr(err.Message, "to 'Boolean'") > 0
                End Try
                Try
                    Dim invalid = db.Select(Of DataRow[])(query, map)
                Catch err
                    Print InStr(err.Message, "to 'Boolean'") > 0
                End Try
            Finally
                db.Close()
            End Try
            """;
        WithProgram(source, (path, compiled) =>
        {
            foreach (var entry in new[] { path, compiled })
                RequireOutput(Run(entry), ["True", "True", "True", "True", "True", "True", "True", "2", "30", "2", "30",
                    "0", "0", "True", "True", "True", "True"]);
        });
    }

    private static void CheckDatabaseValueSnapshot()
    {
        var dictionary = new BasicDictionary("String", DatabaseBindings.ValueType);
        dictionary.Set("Second", new DatabaseValue(2L), default);
        dictionary.Set("First", new DatabaseValue(1L), default);
        var cell = dictionary.ElementAt("Second", default);
        var snapshot = dictionary.CaptureDatabaseValues(default);
        cell.Assign(new DatabaseValue(3L));
        dictionary.Invoke("Remove", ["First"], default);
        if (!snapshot.Keys.SequenceEqual(["Second", "First"]) ||
            (long)snapshot["Second"].Value! != 2L ||
            (long)snapshot["First"].Value! != 1L ||
            !ReferenceEquals(dictionary.ElementAt("Second", default), cell))
            throw new InvalidOperationException("Capturing database values changed dictionary order or storage identity.");
    }

    private static void CheckProjectionOrder()
    {
        const string source = """
            Type Observation
                Label As String
                Count As Integer?
            End Type
            Class Target
                Private stored As String
                Public Number As Integer
                Public Property Label As String
                    Get
                        Return Me.stored
                    End Get
                    Set
                        Print "set:" & Value
                        Me.stored = Value
                    End Set
                End Property
                Public Sub New()
                    Print "new"
                End Sub
            End Class
            Dim db = New Database("SQLite", "Data Source=:memory:")
            db.Open()
            Try
                db.ExecuteSql("CREATE TABLE source (caption TEXT, number INTEGER)")
                db.ExecuteSql("INSERT INTO source VALUES ('a',1),('b',NULL),('c',3)")
                Dim query = New DBQuery("source").OrderBy("caption")
                Dim map = New Dictionary(Of String,String)()
                map.Add("caption", "Label")
                map.Add("number", "Count")
                Dim records = db.Select(Of List(Of Observation))(query, map)
                Print records[0].Label
                Print records[1].Count = Nothing
                Print records[2].Count
                Dim raw = db.QuerySql("SELECT 1 AS a UNION ALL SELECT 2")
                Print raw[1]["a"].ToInt()
                Try
                    Dim duplicate = db.QuerySql("SELECT 1 AS val, 2 AS VAL")
                Catch err
                    Print InStr(err.Message, "duplicate column names") > 0
                End Try
                Try
                    Dim converted = db.QuerySql(Of Target[])("SELECT caption AS Label, number AS Number FROM source ORDER BY caption")
                Catch err
                    Print InStr(err.Message, "Cannot convert database value") > 0
                End Try
            Finally
                db.Close()
            End Try
            """;
        WithProgram(source, (path, compiled) =>
        {
            foreach (var entry in new[] { path, compiled })
                RequireOutput(Run(entry), ["a", "True", "3", "2", "True", "new", "set:a", "True"]);
        });
    }

    public static void TransactionParity()
    {
        const string source = """
            Class Station
                Public Code As String
                Public Name As String?
            End Class
            Dim db = New Database("SQLite", "Data Source=:memory:")
            Dim second = New Database("SQLite", "Data Source=:memory:")
            db.Open()
            second.Open()
            db.ExecuteSql("CREATE TABLE stations (code TEXT PRIMARY KEY, name TEXT)")
            second.ExecuteSql("CREATE TABLE stations (code TEXT PRIMARY KEY, name TEXT)")
            Dim model = New List(Of String)()
            Dim station = New Station()
            station.Code = "BTH"
            station.Name = "Bath"
            Try
                Transaction
                    Transaction
                        db.Insert("stations", station)
                        model.Add("BTH")
                        Print "discard inner commit"
                    End Transaction
                    Throw "outer failed"
                End Transaction
            Catch err
                Print err.Message
            End Try
            Print db.Count(New DBQuery("stations"))
            Print model.Count
            Transaction
                db.Insert("stations", station)
                model.Add("BTH")
                Print "Bath committed"
                Try
                    Transaction
                        station.Code = "BRI"
                        station.Name = "Bristol"
                        db.Insert("stations", station)
                        model.Add("BRI")
                        Print "discard nested failure"
                        Throw "inner failed"
                    End Transaction
                Catch err
                    Print err.Message
                End Try
                Print station.Code
                Print db.Count(New DBQuery("stations"))
                Print model.Count
                station.Code = "WSM"
                station.Name = "Weston"
                db.Insert("stations", station)
                model.Add("WSM")
            End Transaction
            Print db.Count(New DBQuery("stations"))
            Print model.Count
            Try
                Transaction
                    station.Code = "TAU"
                    db.Insert("stations", station)
                    model.Add("TAU")
                    second.Insert("stations", station)
                End Transaction
            Catch err
                Print InStr(err.Message, "one database connection") > 0
            End Try
            Print db.Count(New DBQuery("stations"))
            Print second.Count(New DBQuery("stations"))
            Print model.Count
            Print station.Code
            Try
                Transaction
                    db.ExecuteSql("DELETE FROM stations")
                End Transaction
            Catch err
                Print InStr(err.Message, "Transaction") > 0
            End Try
            Print db.Count(New DBQuery("stations"))
            second.Close()
            db.Close()
            """;
        WithProgram(source, (path, compiled) =>
        {
            foreach (var entry in new[] { path, compiled })
                RequireOutput(Run(entry), ["outer failed", "0", "0", "Bath committed", "inner failed", "BTH", "1", "1",
                    "2", "2", "True", "2", "0", "2", "WSM", "True", "2"]);
        });
    }

    public static void CommitAndAutomaticRollback()
    {
        const string source = """
            Dim db = New Database("SQLite", "Data Source=:memory:")
            db.Open()
            db.ExecuteSql("CREATE TABLE parent (id INTEGER PRIMARY KEY)")
            db.ExecuteSql("CREATE TABLE child (id INTEGER PRIMARY KEY, parent_id INTEGER REFERENCES parent(id) DEFERRABLE INITIALLY DEFERRED)")
            db.ExecuteSql("CREATE TABLE aborted (id INTEGER UNIQUE ON CONFLICT ROLLBACK)")
            Dim child = New Dictionary(Of String,DBValue)()
            child.Add("id", New DBValue(1))
            child.Add("parent_id", New DBValue(99))
            Dim model = New List(Of Integer)()
            Try
                Transaction
                    db.Insert("child", child)
                    model.Add(1)
                    Print "discard failed commit"
                End Transaction
            Catch err
                Print InStr(err.Message, "commit failed") > 0
            End Try
            Print db.Count(New DBQuery("child"))
            Print model.Count
            Dim data = New Dictionary(Of String,DBValue)()
            data.Add("id", New DBValue(1))
            db.Insert("aborted", data)
            Try
                Transaction
                    data["id"] = New DBValue(2)
                    db.Insert("aborted", data)
                    model.Add(2)
                    Try
                        data["id"] = New DBValue(1)
                        db.Insert("aborted", data)
                    Catch err
                        Print "discard handled database failure"
                    End Try
                    Print "discard doomed transaction"
                End Transaction
            Catch err
                Print InStr(err.Message, "cannot commit") > 0
            End Try
            Print db.Count(New DBQuery("aborted"))
            Print model.Count
            Print data["id"].ToInt()
            data["id"] = New DBValue(3)
            Transaction
                db.Insert("aborted", data)
                model.Add(3)
                Print "recovered"
            End Transaction
            Print db.Count(New DBQuery("aborted"))
            Print model.Count
            db.Close()
            """;
        WithProgram(source, (path, compiled) =>
        {
            foreach (var entry in new[] { path, compiled })
                RequireOutput(Run(entry), ["True", "0", "0", "True", "1", "0", "1", "recovered", "2", "1"]);
        });
    }

    public static void DurableKeysAndBulk()
    {
        var directory = Directory.CreateTempSubdirectory("geobasic-db-durable-");
        try
        {
            string filename = Path.Combine(directory.FullName, "stations.sqlite").Replace('\\', '/');
            string source = $$"""
                Dim db = New Database("SQLite", "Data Source={{filename}}")
                db.Open()
                db.ExecuteSql("CREATE TABLE items (id INTEGER PRIMARY KEY, payload BLOB, name TEXT)")
                Dim data = New Dictionary(Of String,DBValue)()
                Dim bytes = New Integer[3]
                bytes[0] = 0
                bytes[1] = 127
                bytes[2] = 255
                data.Add("payload", New DBValue(bytes))
                data.Add("name", New DBValue("Café"))
                Dim keyColumns = New String[1]
                keyColumns[0] = "id"
                Print db.InsertReturning(Of Integer)("items", data, keyColumns)
                Dim row = db.SelectOne(Of Dictionary(Of String,DBValue))(New DBQuery("items"))
                Print row["payload"].ToBytes()[2]
                Print row["name"].ToStr()
                Dim batch = New List(Of Dictionary(Of String,DBValue))()
                Dim first = New Dictionary(Of String,DBValue)()
                first.Add("id", New DBValue(2))
                first.Add("name", New DBValue(Nothing))
                Dim duplicate = New Dictionary(Of String,DBValue)()
                duplicate.Add("id", New DBValue(2))
                batch.Add(first)
                batch.Add(duplicate)
                Try
                    db.InsertMany("items", batch)
                Catch err
                    Print "batch rolled back"
                End Try
                Print db.Count(New DBQuery("items"))
                Transaction
                    Try
                        db.InsertMany("items", batch)
                    Catch err
                        Print "batch savepoint rolled back"
                    End Try
                    Print db.Count(New DBQuery("items"))
                    duplicate["id"] = New DBValue(3)
                    Print db.InsertMany("items", batch)
                End Transaction
                db.Close()
                Dim reopened = New Database("SQLite", "Data Source={{filename}}")
                reopened.Open()
                Print reopened.Count(New DBQuery("items"))
                Print reopened.Columns("items").Len()
                Dim ids = reopened.Select(Of Integer[])(New DBQuery("items").Project(keyColumns).OrderBy("id"))
                Print ids[0]
                Print ids[1]
                Print ids[2]
                reopened.Close()
                """;
            var path = Path.Combine(directory.FullName, "durable.bas");
            var compiled = Path.ChangeExtension(path, ".blc");
            File.WriteAllText(path, source);
            BasicEngine.CompileFile(path, compiled);
            foreach (var entry in new[] { path, compiled })
            {
                File.Delete(filename);
                RequireOutput(Run(entry), ["1", "255", "Café", "batch rolled back", "1", "batch savepoint rolled back", "1", "2", "3", "3", "1", "2", "3"]);
            }
        }
        finally { directory.Delete(recursive: true); }
    }

    private static string Run(string path)
    {
        using var output = new StringWriter();
        BasicEngine.RunFile(path, output);
        return output.ToString().ReplaceLineEndings("\n");
    }

    private static void RequireOutput(string actual, string[] expected)
    {
        if (actual != string.Join("\n", expected) + "\n")
            throw new InvalidOperationException($"Unexpected database output:\n{actual}\nExpected:\n{string.Join("\n", expected)}");
    }

    private static void WithProgram(string source, Action<string, string> test)
    {
        var directory = Directory.CreateTempSubdirectory("geobasic-db-");
        try
        {
            var path = Path.Combine(directory.FullName, "main.bas");
            var compiled = Path.ChangeExtension(path, ".blc");
            File.WriteAllText(path, source);
            BasicEngine.CompileFile(path, compiled);
            test(path, compiled);
        }
        finally { directory.Delete(recursive: true); }
    }
}
