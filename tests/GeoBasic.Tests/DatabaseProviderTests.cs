using GeoBasic.Core;

internal static class DatabaseProviderTests
{
    internal static void Run()
    {
        string driverName = "RegressionDriver" + Guid.NewGuid().ToString("N");
        var connections = new List<TestConnection>();
        DatabaseDrivers.Register(driverName, () => new TestDriver(connections));
        const string expected = "True\nTrue\nFalse\nTrue\n1\nkept\n" +
            "True\nTrue\nTrue\nTrue\nTrue\nTrue\n" +
            "False\nTrue\nTrue\nTrue\nTrue\nTrue\nTrue\n" +
            "True\nFalse\n0\nTrue\nTrue\nTrue\nTrue\nTrue\nTrue\n" +
            "False\nTrue\n1\n1\nTrue\n0\noriginal\nFalse\nTrue\n";
        string source = $$"""
            Dim values = New Dictionary(Of String,DBValue)()
            values.Add("name", New DBValue("kept"))
            Dim query = New DBQuery("items")
            Dim direct = New Database("{{driverName.ToLowerInvariant()}}", "no transaction")
            direct.Open()
            Print direct.Driver = "{{driverName}}"
            Print direct.IsOpen
            Print direct.SupportsTransactions
            Try
                Transaction
                    direct.Insert("items", values)
                    Print "discard unsupported transaction"
                End Transaction
            Catch err
                Print InStr(err.Message, "does not support transactions") > 0
            End Try
            Print direct.Insert("items", values)
            Print direct.Select(Of String?[])(query)[0]
            Dim aliased = query.Alias("i")
            Dim joined = aliased.InnerJoin("items", "j", "i.name", "j.name").ProjectAs("i.name", "JoinedName")
            Try
                direct.Select(joined)
            Catch err
                Print InStr(err.Message, "does not support joined queries") > 0
            End Try
            Try
                direct.SelectOne(Of String?)(query.ProjectAs("name", "renamed"))
            Catch err
                Print InStr(err.Message, "does not support joined queries") > 0
            End Try
            Try
                direct.Count(aliased)
            Catch err
                Print InStr(err.Message, "does not support joined queries") > 0
            End Try
            Try
                direct.Exists(joined)
            Catch err
                Print InStr(err.Message, "does not support joined queries") > 0
            End Try
            Try
                direct.Delete(joined.AllRows())
            Catch err
                Print InStr(err.Message, "do not accept table aliases") > 0
            End Try
            Try
                direct.Update(aliased.AllRows(), values)
            Catch err
                Print InStr(err.Message, "do not accept table aliases") > 0
            End Try
            Print direct.SupportsAdvancedQueries
            Dim advanced = query.Where(New DBExpr("name").Compare("=", New DBValue("kept")))
            Try
                direct.Select(advanced)
            Catch err
                Print InStr(err.Message, "does not support advanced queries") > 0
            End Try
            Try
                direct.SelectOne(Of String?)(advanced)
            Catch err
                Print InStr(err.Message, "does not support advanced queries") > 0
            End Try
            Try
                direct.Count(advanced)
            Catch err
                Print InStr(err.Message, "does not support advanced queries") > 0
            End Try
            Try
                direct.Exists(advanced)
            Catch err
                Print InStr(err.Message, "does not support advanced queries") > 0
            End Try
            Try
                direct.Update(advanced, values)
            Catch err
                Print InStr(err.Message, "does not support advanced queries") > 0
            End Try
            Try
                direct.Delete(advanced)
            Catch err
                Print InStr(err.Message, "does not support advanced queries") > 0
            End Try
            direct.Close()

            Dim analytics = New Database("{{driverName}}", "advanced queries")
            analytics.Open()
            Print analytics.SupportsAdvancedQueries
            Print analytics.SupportsAnalyticQueries
            Print analytics.Count(advanced)
            Dim definition = query.ProjectAs("name", "name")
            Dim cte = New DBQuery("named_items").With("named_items", definition).ProjectAs("name", "name")
            Dim compound = definition.UnionAll(definition)
            Dim win = New DBWindow().OrderBy("name")
            Dim ranked = definition.Window("ROW_NUMBER", "*", "Rank", win)
            Dim nested = query.Where(New DBExpr(compound).Exists())
            Try
                analytics.Select(cte)
            Catch err
                Print InStr(err.Message, "does not support CTEs") > 0
            End Try
            Try
                analytics.SelectOne(Of String?)(compound)
            Catch err
                Print InStr(err.Message, "does not support CTEs") > 0
            End Try
            Try
                analytics.Count(ranked)
            Catch err
                Print InStr(err.Message, "does not support CTEs") > 0
            End Try
            Try
                analytics.Exists(nested)
            Catch err
                Print InStr(err.Message, "does not support CTEs") > 0
            End Try
            Try
                analytics.Update(nested.AllRows(), values)
            Catch err
                Print InStr(err.Message, "do not accept table aliases") > 0
            End Try
            Try
                analytics.Delete(ranked.AllRows())
            Catch err
                Print InStr(err.Message, "do not accept table aliases") > 0
            End Try
            analytics.Close()

            Dim outerOnly = New Database("{{driverName}}", "no savepoints")
            outerOnly.Open()
            Print outerOnly.SupportsSavepoints
            Transaction
                outerOnly.Insert("items", values)
                Try
                    Transaction
                        outerOnly.Insert("items", values)
                        Print "discard unsupported savepoint"
                    End Transaction
                Catch err
                    Print InStr(err.Message, "does not support nested transaction savepoints") > 0
                End Try
                Print outerOnly.Count(query)
            End Transaction
            Print outerOnly.Count(query)
            outerOnly.Close()

            Dim uncertain = New Database("{{driverName}}", "unknown commit")
            uncertain.Open()
            Dim model = New List(Of String)()
            Dim label = "original"
            Try
                Transaction
                    uncertain.Insert("items", values)
                    model.Add("tentative")
                    label = "changed"
                    Print "discard unknown commit"
                End Transaction
            Catch err
                Print InStr(err.Message, "outcome unknown") > 0
            End Try
            Print model.Count
            Print label
            Print uncertain.IsOpen
            Try
                uncertain.Open()
            Catch err
                Print InStr(err.Message, "invalidated") > 0
            End Try
            """;

        var directory = Directory.CreateTempSubdirectory("geobasic-provider-");
        try
        {
            string path = Path.Combine(directory.FullName, "provider.bas");
            string compiled = Path.ChangeExtension(path, ".blc");
            File.WriteAllText(path, source);
            BasicEngine.CompileFile(path, compiled);
            foreach (string entry in new[] { path, compiled })
            {
                connections.Clear();
                using var output = new StringWriter();
                BasicEngine.RunFile(entry, output);
                string actual = output.ToString().ReplaceLineEndings("\n");
                Check(actual == expected, $"Unexpected provider output:\n{actual}");
                Check(connections.Count == 4, "Invalidated connection must not reopen.");

                var direct = connections[0];
                Check(direct.BeginCalls == 0 && direct.InsertCalls == 1 && direct.RowCount == 1 && direct.Disposed,
                    "A driver without transactions must reject the operation before writing and support portable CRUD outside the block.");
                Check(!((IDatabaseConnection)direct).SupportsJoinedQueries && !((IDatabaseConnection)direct).SupportsAdvancedQueries &&
                    direct.SelectCalls == 1 && direct.UpdateCalls == 0 && direct.DeleteCalls == 0,
                    "A driver without extended query capabilities must reject unsupported reads and writes before dispatch.");

                var analytics = connections[1];
                Check(((IDatabaseConnection)analytics).SupportsAdvancedQueries && !((IDatabaseConnection)analytics).SupportsAnalyticQueries &&
                    analytics.SelectCalls == 1 && analytics.UpdateCalls == 0 && analytics.DeleteCalls == 0 && analytics.Disposed,
                    "A custom driver supporting M28 queries must opt into M29 before receiving analytic queries.");

                var outerOnly = connections[2];
                Check(outerOnly.BeginCalls == 1 && outerOnly.CommitCalls == 1 && outerOnly.SavepointCalls == 0 &&
                    outerOnly.InsertCalls == 1 && outerOnly.RowCount == 1 && outerOnly.Disposed,
                    "An unsupported nested savepoint must reject the nested write before the provider sees it.");

                var uncertain = connections[3];
                Check(uncertain.BeginCalls == 1 && uncertain.CommitCalls == 1 && uncertain.RollbackCalls == 0 &&
                    uncertain.InsertCalls == 1 && uncertain.RowCount == 1 && uncertain.Disposed,
                    "An unconfirmed commit must quarantine the connection without claiming the provider's committed row was undone.");
            }
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }

    private sealed class TestDriver(List<TestConnection> connections) : IDatabaseDriver
    {
        public IDatabaseConnection Open(string source)
        {
            var connection = new TestConnection(source);
            connections.Add(connection);
            return connection;
        }
    }

    private sealed class TestConnection(string mode) : IDatabaseConnection
    {
        private readonly List<DatabaseRow> rows = [];
        private int initialCount;

        public int BeginCalls { get; private set; }
        public int CommitCalls { get; private set; }
        public int RollbackCalls { get; private set; }
        public int SavepointCalls { get; private set; }
        public int InsertCalls { get; private set; }
        public int SelectCalls { get; private set; }
        public int UpdateCalls { get; private set; }
        public int DeleteCalls { get; private set; }
        public int RowCount => rows.Count;
        public bool Disposed { get; private set; }

        public bool SupportsTransactions => mode != "no transaction";
        public bool SupportsSavepoints => false;
        public bool SupportsReturning => false;
        public bool SupportsJoinedQueries => mode == "advanced queries";
        public bool SupportsAdvancedQueries => mode == "advanced queries";
        public DatabaseTransactionState TransactionState { get; private set; }

        public void BeginTransaction()
        {
            BeginCalls++;
            if (!SupportsTransactions)
                throw new NotSupportedException();
            initialCount = rows.Count;
            TransactionState = DatabaseTransactionState.Active;
        }

        public void CommitTransaction()
        {
            CommitCalls++;
            Check(TransactionState == DatabaseTransactionState.Active, "Commit requires an active transaction.");
            // The row survives, but the provider cannot report a confirmed
            // outcome to GeoBasic. Returning normally is insufficient.
            TransactionState = mode == "unknown commit" ? DatabaseTransactionState.Unknown : DatabaseTransactionState.Inactive;
        }

        public void RollbackTransaction()
        {
            RollbackCalls++;
            Check(TransactionState == DatabaseTransactionState.Active, "Rollback requires an active transaction.");
            rows.RemoveRange(initialCount, rows.Count - initialCount);
            TransactionState = DatabaseTransactionState.Inactive;
        }

        public void Savepoint(string name)
        {
            SavepointCalls++;
            throw new NotSupportedException();
        }

        public void RollbackToSavepoint(string name) => throw new NotSupportedException();
        public void ReleaseSavepoint(string name) => throw new NotSupportedException();

        public IReadOnlyList<DatabaseRow> Select(DatabaseQuery query)
        {
            SelectCalls++;
            Check(query.Table == "items", "The portable query must retain its table name.");
            return rows.ToArray();
        }

        public long Count(DatabaseQuery query) => Select(query).Count;
        public bool Exists(DatabaseQuery query) => Count(query) != 0;

        public long Insert(string table, IReadOnlyDictionary<string, DatabaseValue> values)
        {
            InsertCalls++;
            Check(table == "items" && values.Count == 1, "The portable insert must retain its row and table.");
            rows.Add(new DatabaseRow(["name"], [values["name"]]));
            return 1;
        }

        public IReadOnlyList<DatabaseRow> InsertReturning(string table, IReadOnlyDictionary<string, DatabaseValue> values,
            IReadOnlyList<string> columns) => throw new NotSupportedException();

        public long Update(DatabaseQuery query, IReadOnlyDictionary<string, DatabaseValue> values)
        {
            UpdateCalls++;
            throw new NotSupportedException();
        }
        public long Delete(DatabaseQuery query)
        {
            DeleteCalls++;
            throw new NotSupportedException();
        }
        public IReadOnlyList<DatabaseRow> QuerySql(string sql, IReadOnlyDictionary<string, DatabaseValue> parameters) => throw new NotSupportedException();
        public long ExecuteSql(string sql, IReadOnlyDictionary<string, DatabaseValue> parameters) => throw new NotSupportedException();
        public IReadOnlyList<string> Tables() => ["items"];
        public IReadOnlyList<string> Columns(string table) => ["name"];

        public void Dispose() => Disposed = true;
    }
}
