using GeoBasic.Core;

internal static class DatabaseUiEditModelTests
{
    internal static void RunSqlite() => Run("SQLite", "Data Source=:memory:");

    internal static void Run(string driver, string source)
    {
        string table = "gb_edit_types_" + Guid.NewGuid().ToString("N")[..16];
        using var db = DatabaseDrivers.Open(driver, source);
        var schema = new DatabaseTable(table)
            .Column(new DatabaseColumn("area", "String", length: 12))
            .Column(new DatabaseColumn("id", "Integer"))
            .Column(new DatabaseColumn("enabled", "Boolean"))
            .Column(new DatabaseColumn("score", "Double"))
            .Column(new DatabaseColumn("stamp", "DateTime"))
            .Column(new DatabaseColumn("elapsed", "Duration"))
            .Column(new DatabaseColumn("payload", "Blob"))
            .Column(new DatabaseColumn("maybe", "Integer?"))
            .PrimaryKey(["area", "id"]);
        ((IDatabaseSchemaConnection)db).ApplySchema(new CreateTableOperation(schema));
        try
        {
            var start = new DateTimeOffset(2026, 12, 15, 6, 0, 0, TimeSpan.Zero);
            var values = new Dictionary<string, DatabaseValue>
            {
                ["area"] = new("West"),
                ["id"] = new(1L),
                ["enabled"] = new(true),
                ["score"] = new(1.5),
                ["stamp"] = new(start),
                ["elapsed"] = new(TimeSpan.FromSeconds(12)),
                ["payload"] = new(new byte[] { 1, 2 }),
                ["maybe"] = new(5L)
            };
            Check(db.Insert(table, values) == 1, "Editable type fixture insert.");
            var query = new DatabaseQuery(table).Alias("d")
                .ProjectAs("d.area", "Area").ProjectAs("d.id", "Id")
                .ProjectAs("d.enabled", "Flag").ProjectAs("d.score", "Score")
                .ProjectAs("d.stamp", "Stamp").ProjectAs("d.elapsed", "Elapsed")
                .ProjectAs("d.payload", "Payload").ProjectAs("d.maybe", "Maybe");
            var binding = new DatabaseUiEditBinding(query, schema, ["flag", "Score", "Stamp", "Elapsed", "Payload", "Maybe"], default);
            var editor = binding.ValidateConnection(db, default);
            Check(binding.EditableColumns.SequenceEqual(new[] { 2, 3, 4, 5, 6, 7 }), "Output aliases map to editable indices.");

            var falseSchema = new DatabaseTable(table).Column(new DatabaseColumn("area", "String", length: 12))
                .Column(new DatabaseColumn("id", "Integer")).Column(new DatabaseColumn("enabled", "Boolean"))
                .PrimaryKey(["id"]);
            var incompleteKey = new DatabaseUiEditBinding(new DatabaseQuery(table).Project(["id", "enabled"]), falseSchema, ["enabled"], default);
            Reject(() => incompleteKey.ValidateConnection(db, default), "The physical composite key must match the schema.");
            Reject(() => new DatabaseUiEditBinding(query, schema, ["Id"], default), "Primary keys are read-only.");
            Reject(() => new DatabaseUiEditBinding(query.ProjectAs("d.id", "Again"), schema, ["Flag"], default), "Duplicate physical projections.");

            var rows = db.Select(query);
            binding.ValidateRows(rows, default);
            Reject(() => binding.ValidateRows([rows[0], rows[0]], default), "Duplicate projected row keys.");
            var original = rows.Single();
            var edits = new (int Index, string Text, DatabaseValue Value)[]
            {
                (2, "False", new(false)),
                (3, "2.25", new(2.25)),
                (4, "2026-12-15T08:00:00+01:00", new(start.AddHours(1))),
                (5, "00:00:21", new(TimeSpan.FromSeconds(21))),
                (6, "0xAB00", new(new byte[] { 0xab, 0 })),
                (7, "", new(null))
            };
            Check(binding.CreateEdit(original, 2, "False", default).OldValue.Kind == "Boolean",
                "Native Boolean storage is normalised for UI events.");
            foreach (var item in new[] { (2, "yes"), (3, "NaN"), (4, "bad"), (5, "tomorrow"), (6, "0xg2"), (7, "4.5") })
            {
                var invalid = binding.CreateEdit(original, item.Item1, item.Item2, default);
                Reject(() => binding.ProposedValue(invalid, null, default), $"Invalid edit value for column {item.Item1}.");
            }
            var flag = binding.CreateEdit(original, 2, "False", default);
            Reject(() => binding.ProposedValue(flag, new DatabaseValue(null), default), "Non-nullable columns reject NULL overrides.");
            db.BeginTransaction();
            try
            {
                foreach (var (index, input, value) in edits)
                {
                    var edit = binding.CreateEdit(original, index, input, default);
                    var proposed = binding.ProposedValue(edit, null, default);
                    Check(DatabaseUiEditBinding.ValuesEqual(proposed, value), "Schema-based edit text conversion.");
                    var locked = editor.SelectForEdit(binding.RowQuery(edit));
                    Check(DatabaseUiEditBinding.ValuesEqual(binding.ReadLockedValue(edit, locked, default), edit.OldValue),
                        "Locked reads return the original typed cell.");
                    Check(db.Update(binding.UpdateQuery(edit), new Dictionary<string, DatabaseValue>
                    {
                        [binding.PhysicalColumn(edit)] = proposed
                    }) == 1, "Conditional edit affects one row.");
                    Check(DatabaseUiEditBinding.ValuesEqual(binding.ReadLockedValue(edit, editor.SelectForEdit(binding.RowQuery(edit)), default), proposed),
                        "Readback preserves the validated value.");
                }
            }
            finally { db.RollbackTransaction(); }
            binding.ValidateRows(db.Select(query), default);
            Check(binding.CreateEdit(db.Select(query).Single(), 2, "False", default).OldValue.Value is true,
                "The native edit transaction can be rolled back.");
        }
        finally { ((IDatabaseSchemaConnection)db).ApplySchema(new DropTableOperation(table)); }
    }

    private static void Check(bool value, string message)
    {
        if (!value) throw new InvalidOperationException(message);
    }

    private static void Reject(Action action, string message)
    {
        try { action(); }
        catch (BasicException) { return; }
        throw new InvalidOperationException(message);
    }
}
