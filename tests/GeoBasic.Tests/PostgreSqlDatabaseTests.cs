using GeoBasic.Core;

internal static class PostgreSqlDatabaseTests
{
    private static readonly IReadOnlyDictionary<string, DatabaseValue> NoParameters = new Dictionary<string, DatabaseValue>();

    internal static void Run(string source)
    {
        using var db = DatabaseDrivers.Open("PostgreSQL", source);
        db.ExecuteSql("""
            CREATE TEMPORARY TABLE "GeoBasicMetadata" (
                "Id" BIGINT PRIMARY KEY,
                "TextValue" TEXT,
                "Flag" BOOLEAN,
                "AtUtc" TIMESTAMP WITH TIME ZONE,
                "Elapsed" INTERVAL,
                "Payload" BYTEA)
            """, NoParameters);
        Check(db.Tables().Contains("GeoBasicMetadata"), "Visible temporary table metadata");
        Check(db.Columns("geobasicmetadata").SequenceEqual(new[] { "Id", "TextValue", "Flag", "AtUtc", "Elapsed", "Payload" }),
            "PostgreSQL case-insensitive column resolution");

        db.ExecuteSql("""CREATE TEMPORARY TABLE "EditKeys" ("id" BIGINT PRIMARY KEY, "ID" BIGINT, "label" TEXT)""", NoParameters);
        var schema = new DatabaseTable("EditKeys").Column(new DatabaseColumn("id", "Integer"))
            .Column(new DatabaseColumn("label", "String")).PrimaryKey(["id"]);
        var ambiguousKey = new DatabaseUiEditBinding(new DatabaseQuery("EditKeys").ProjectAs("ID", "Key")
            .ProjectAs("label", "Label"), schema, ["Label"], default);
        Reject(() => ambiguousKey.ValidateConnection(db, default), "An editable binding must project the actual physical key");
        db.ExecuteSql("""CREATE TEMPORARY TABLE "EDITKEYS" ("id" BIGINT PRIMARY KEY, "label" TEXT)""", NoParameters);
        var differentTable = new DatabaseUiEditBinding(new DatabaseQuery("EDITKEYS").ProjectAs("id", "Key")
            .ProjectAs("label", "Label"), schema, ["Label"], default);
        Reject(() => differentTable.ValidateConnection(db, default), "An editable binding must name the actual physical table");

        var date = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero).AddTicks(1234560);
        var duration = TimeSpan.FromTicks(-1234560);
        var bytes = new byte[] { 0, 127, 255 };
        var row = new Dictionary<string, DatabaseValue>
        {
            ["id"] = new(1L), ["TEXTVALUE"] = new(null), ["flag"] = new(true),
            ["atUtc"] = new(date), ["elapsed"] = new(duration), ["payload"] = new(bytes)
        };
        var returned = db.InsertReturning("geobasicmetadata", row, new[] { "ID", "textvalue", "FLAG", "atutc", "elapsed", "payload" }).Single();
        Check(returned.Values[0].Value is 1L && returned.Values[1].Value is null && returned.Values[2].Value is true,
            "Typed integer, nullable text and Boolean values");
        Check((DateTimeOffset)returned.Values[3].Value! == date && (TimeSpan)returned.Values[4].Value! == duration &&
            ((byte[])returned.Values[5].Value!).SequenceEqual(bytes), "Typed temporal values and binary data");

        db.BeginTransaction();
        try
        {
            Reject(() => db.Insert("geobasicmetadata", row), "Duplicate-key failure");
            Check(db.TransactionState == DatabaseTransactionState.Active, "Failed PostgreSQL statements recover their savepoint");
            var next = new Dictionary<string, DatabaseValue>(row) { ["id"] = new(2L) };
            db.Insert("geobasicmetadata", next);
            db.Savepoint("nested\"; quoted");
            db.Insert("geobasicmetadata", new Dictionary<string, DatabaseValue>(row) { ["id"] = new(3L) });
            db.RollbackToSavepoint("nested\"; quoted");
            db.ReleaseSavepoint("nested\"; quoted");
            db.CommitTransaction();
        }
        catch
        {
            db.RollbackTransaction();
            throw;
        }
        Check(db.Count(new DatabaseQuery("geobasicmetadata")) == 2, "Commit after caught statement failure and nested rollback");

        var nullRows = new DatabaseQuery("geobasicmetadata").ProjectAs(DatabaseExpression.Value(new DatabaseValue(null)), "Value");
        var ids = new DatabaseQuery("geobasicmetadata").ProjectAs("id", "Value");
        var nullableCompound = nullRows.Union(ids);
        var values = db.Select(nullableCompound).Select(record => record.Values[0].Value).ToArray();
        Check(values.Length == 3 && values.Contains(null) && values.Contains(1L) && values.Contains(2L),
            "A UNION can infer compatible output types when a branch projects NULL");
        Check(db.Count(nullableCompound) == 3, "A compound Count retains the nullable projection");

        db.ExecuteSql("CREATE TEMPORARY TABLE parent_table (id BIGINT PRIMARY KEY)", NoParameters);
        db.ExecuteSql("""
            CREATE TEMPORARY TABLE child_table (
                id BIGINT PRIMARY KEY,
                parent_id BIGINT REFERENCES parent_table(id) DEFERRABLE INITIALLY DEFERRED)
            """, NoParameters);
        db.BeginTransaction();
        db.Insert("child_table", new Dictionary<string, DatabaseValue> { ["id"] = new(1L), ["parent_id"] = new(99L) });
        try
        {
            db.CommitTransaction();
            throw new InvalidOperationException("PostgreSQL committed an invalid deferred foreign key.");
        }
        catch (DatabaseCommitRolledBackException)
        {
            Check(db.TransactionState == DatabaseTransactionState.Inactive, "Deferred constraint failure confirms native rollback");
            db.RollbackTransaction();
        }
        Check(db.Count(new DatabaseQuery("child_table")) == 0, "Connection remains usable after confirmed rollback");
        Reject(() => db.ExecuteSql("BEGIN", NoParameters), "Raw transaction control is rejected");
        Check(db.TransactionState == DatabaseTransactionState.Inactive, "Raw transaction control preserves connection state");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }

    private static void Reject(Action action, string message)
    {
        try { action(); }
        catch (Exception) { return; }
        throw new InvalidOperationException(message);
    }
}
