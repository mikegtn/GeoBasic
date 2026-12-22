using System.Globalization;
using GeoBasic.Core;

internal static class DatabaseSchemaDialectTests
{
    private static readonly Dictionary<string, DatabaseValue> Empty = new();

    internal static void Run()
    {
        using var connection = DatabaseDrivers.Open("SQLite", ":memory:");
        var schema = (IDatabaseSchemaConnection)connection;
        var id = new DatabaseColumn("id", "Integer").Identity();
        var table = new DatabaseTable("fixture").Column(id);
        Reject(() => schema.ValidateSchema(new CreateTableOperation(table)));
        Reject(() => table.Column(new DatabaseColumn("ID", "Integer")));
        Reject(() => new DatabaseColumn("name", "String?").Identity());
        Reject(() => new DatabaseColumn("number", "Boolean").WithDefault(new DatabaseValue(1L)));
        Reject(() => schema.ValidateSchema(new AddColumnOperation("fixture", new DatabaseColumn("other", "Integer"))));
        Reject(() => schema.ValidateSchema(new CreateTableOperation(table.PrimaryKey(["missing"]))));
        Reject(() => schema.ValidateSchema(new CreateTableOperation(table.PrimaryKey(["id"]).ForeignKey(["id"], "another", ["id"], "SetNull"))));
        Reject(() => new DatabaseColumn(new string('a', 64), "Integer"));
        var columns = new[] { "id" };
        var indexed = new CreateIndexOperation("fixture", "index", columns);
        columns[0] = "changed";
        Check(indexed.Columns.Single() == "id", "Index columns are an immutable snapshot.");
        RunProvider("SQLite", ":memory:");
    }

    internal static void RunProvider(string driver, string source)
    {
        using var connection = DatabaseDrivers.Open(driver, source);
        var schema = (IDatabaseSchemaConnection)connection;
        string prefix = "gb_ddl_" + Guid.NewGuid().ToString("N")[..12];
        string parent = prefix + "_Parent";
        string renamed = prefix + "_Renamed";
        string child = prefix + "_Child";
        const string text = "O'Brien\\path; Δ -- data";
        var date = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero).AddTicks(1234560);
        var duration = TimeSpan.FromHours(25) + TimeSpan.FromTicks(1234560);
        byte[] payload = [0, 127, 255];
        try
        {
            var definition = new DatabaseTable(parent)
                .Column(new DatabaseColumn("Id", "Integer").Identity())
                .Column(new DatabaseColumn("TextValue", "String").WithDefault(new DatabaseValue(text)))
                .Column(new DatabaseColumn("Number", "Double").WithDefault(new DatabaseValue(1.25)))
                .Column(new DatabaseColumn("Flag", "Boolean").WithDefault(new DatabaseValue(true)))
                .Column(new DatabaseColumn("Observed", "DateTime").WithDefault(new DatabaseValue(date)))
                .Column(new DatabaseColumn("Elapsed", "Duration").WithDefault(new DatabaseValue(duration)))
                .Column(new DatabaseColumn("Payload", "Blob").WithDefault(new DatabaseValue(payload)))
                .Column(new DatabaseColumn("Missing", "String?").WithDefault(new DatabaseValue(null)))
                .PrimaryKey(["id"]);
            schema.ApplySchema(new CreateTableOperation(definition));
            Check(connection.Insert(parent, Empty) == 1, "Identity/default insert.");
            var row = connection.Select(new DatabaseQuery(parent)).Single();
            var values = row.Columns.Zip(row.Values).ToDictionary(pair => pair.First, pair => pair.Second, StringComparer.OrdinalIgnoreCase);
            long id = Convert.ToInt64(values["id"].Value, CultureInfo.InvariantCulture);
            Check(id > 0 && Equals(values["textvalue"].Value, text) && Equals(values["number"].Value, 1.25), "Generated and scalar defaults.");
            Check(Convert.ToBoolean(values["flag"].Value, CultureInfo.InvariantCulture) && values["missing"].Value is null, "Boolean/null defaults.");
            Check(Date(values["observed"]) == date && Duration(values["elapsed"]) == duration, "Temporal defaults.");
            Check(((byte[])values["payload"].Value!).SequenceEqual(payload), "Binary default.");

            schema.ApplySchema(new AddColumnOperation(parent, new DatabaseColumn("old_name", "String?").WithDefault(new DatabaseValue("backfill"))));
            Check(Equals(connection.Select(new DatabaseQuery(parent).Project(["old_name"])).Single().Values[0].Value, "backfill"), "Nullable added column backfill.");
            schema.ApplySchema(new RenameColumnOperation(parent, "old_name", "new_name"));
            schema.ApplySchema(new DropColumnOperation(parent, "new_name"));
            Check(!connection.Columns(parent).Contains("new_name", StringComparer.OrdinalIgnoreCase), "Dropping a column with an inline default.");
            schema.ApplySchema(new RenameTableOperation(parent, renamed));

            schema.ApplySchema(new CreateTableOperation(new DatabaseTable(child)
                .Column(new DatabaseColumn("id", "Integer"))
                .Column(new DatabaseColumn("parent_id", "Integer?"))
                .PrimaryKey(["id"]).ForeignKey(["parent_id"], renamed, ["Id"], "Cascade")));
            var childRow = new Dictionary<string, DatabaseValue> { ["id"] = new(1L), ["parent_id"] = new(id) };
            connection.Insert(child, childRow);
            connection.BeginTransaction();
            connection.Delete(new DatabaseQuery(renamed).Where("Id", "=", new DatabaseValue(id)));
            Check(connection.Count(new DatabaseQuery(child)) == 0, "Foreign-key cascade participates in native transaction.");
            connection.RollbackTransaction();
            Check(connection.Count(new DatabaseQuery(child)) == 1, "Cascade rollback restores the child.");
            connection.Delete(new DatabaseQuery(renamed).Where("Id", "=", new DatabaseValue(id)));
            Check(connection.Count(new DatabaseQuery(child)) == 0, "Committed delete cascades to the child.");
        }
        finally
        {
            if (connection.TransactionState == DatabaseTransactionState.Active)
                connection.RollbackTransaction();
            foreach (string table in new[] { child, parent, renamed })
                if (schema.TableExists(table)) schema.ApplySchema(new DropTableOperation(table));
        }

        if (driver is "SQLite" or "PostgreSQL" or "MySQL")
        {
            connection.ExecuteSql("CREATE TEMPORARY TABLE __geobasic_migrations (id INTEGER)", Empty);
            Reject(() => schema.TableExists("__geobasic_migrations"));
        }
    }

    private static DateTimeOffset Date(DatabaseValue value) => value.Value is DateTimeOffset date ? date :
        DateTimeOffset.ParseExact((string)value.Value!, "O", CultureInfo.InvariantCulture);

    private static TimeSpan Duration(DatabaseValue value) => value.Value is TimeSpan duration ? duration :
        TimeSpan.ParseExact((string)value.Value!, "c", CultureInfo.InvariantCulture);

    private static void Reject(Action action)
    {
        try { action(); }
        catch (InvalidOperationException) { return; }
        throw new InvalidOperationException("An invalid schema operation was accepted.");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
