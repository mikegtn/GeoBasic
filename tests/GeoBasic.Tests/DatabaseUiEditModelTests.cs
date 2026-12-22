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
            Check(binding.OutputNames.SequenceEqual(new[] { "Area", "Id", "Flag", "Score", "Stamp", "Elapsed", "Payload", "Maybe" }),
                "Projected labels are retained for record forms.");
            Check(binding.IsInsertableOutput("Id") && !binding.IsEditableOutput("Id") && binding.IsEditableOutput("Flag"),
                "Record inserts can populate natural keys and updates cannot modify them.");
            Check(binding.SameKey(original, original, default), "A record compares its typed composite key.");
            Check(binding.ColumnForOutput("flag", default).Type == "Boolean" &&
                binding.ParseOutputValue("flag", "True", default).Value is true &&
                binding.ReadOutputValue(original, "flag", default).Value is true,
                "Record form values use the portable column type.");
            var insert = binding.InsertValues(new Dictionary<string, DatabaseValue>
            {
                ["Area"] = new("East"), ["Id"] = new(2L), ["Flag"] = new(true), ["Score"] = new(1.5),
                ["Stamp"] = new(start), ["Elapsed"] = new(TimeSpan.FromSeconds(12)), ["Payload"] = new(new byte[] { 1, 2 })
            }, default);
            Check(insert.Count == 7 && (string?)insert["area"].Value == "East" && !insert.ContainsKey("maybe"),
                "Insertion maps aliases to physical columns and omits nullable values.");
            Reject(() => binding.InsertValues(new Dictionary<string, DatabaseValue> { ["Flag"] = new(true) }, default),
                "Missing required insert columns are rejected.");
            Reject(() => binding.InsertValues(new Dictionary<string, DatabaseValue> { ["Flag"] = new(true), ["flag"] = new(false) }, default),
                "Duplicate output labels are rejected regardless of case.");
            Reject(() => binding.UpdateRecordValues(original, new Dictionary<string, DatabaseValue> { ["Area"] = new("East") }, default),
                "Record updates cannot change a key.");
            Check(binding.UpdateRecordValues(original, new Dictionary<string, DatabaseValue>
            {
                ["Flag"] = new(true), ["Score"] = new(8.5)
            }, default).Keys.SequenceEqual(new[] { "score" }), "Record updates include only changed editable columns.");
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

            db.BeginTransaction();
            try
            {
                var insertedKey = binding.InsertedKeyQuery(insert) ?? throw new InvalidOperationException("Explicit record key was not captured.");
                var insertedQuery = binding.RecordRowQuery(insertedKey);
                Check(db.Insert(table, insert) == 1, "Record insertion adds exactly one row.");
                binding.VerifyStoredRecord(editor.SelectForEdit(insertedQuery), insert, original: null, default);
                var newRecord = db.Select(query).Single(row => (string?)row.Values[0].Value == "East");
                Check(!binding.SameKey(original, newRecord, default), "Record keys distinguish rows in an aliased projection.");
                var changed = binding.UpdateRecordValues(newRecord, new Dictionary<string, DatabaseValue>
                {
                    ["Flag"] = new(false), ["Score"] = new(3.5)
                }, default);
                var keyQuery = binding.RecordKeyQuery(newRecord);
                binding.VerifyOriginalRecord(newRecord, editor.SelectForEdit(insertedQuery), default);
                Check(db.Update(keyQuery, changed) == 1, "Multi-field record update affects one row.");
                var locked = editor.SelectForEdit(insertedQuery);
                binding.VerifyStoredRecord(locked, changed, newRecord, default);
                Reject(() => binding.VerifyOriginalRecord(newRecord, locked, default), "A stale projected record cannot be deleted or updated.");
                var updated = db.Select(query).Single(row => (string?)row.Values[0].Value == "East");
                binding.VerifyOriginalRecord(updated, locked, default);
                Check(db.Delete(keyQuery) == 1 && editor.SelectForEdit(insertedQuery).Count == 0, "A record is deleted by its complete key.");
            }
            finally { db.RollbackTransaction(); }
            Check(db.Select(query).Count == 1, "Record operations follow transaction rollback.");
        }
        finally { ((IDatabaseSchemaConnection)db).ApplySchema(new DropTableOperation(table)); }

        VerifyGeneratedRecord(db, table + "_generated");
    }

    private static void VerifyGeneratedRecord(IDatabaseConnection db, string table)
    {
        var schema = new DatabaseTable(table)
            .Column(new DatabaseColumn("id", "Integer").Identity())
            .Column(new DatabaseColumn("label", "String").WithDefault(new DatabaseValue("Default label")))
            .Column(new DatabaseColumn("note", "String?"))
            .PrimaryKey(["id"]);
        var schemaConnection = (IDatabaseSchemaConnection)db;
        schemaConnection.ApplySchema(new CreateTableOperation(schema));
        try
        {
            var query = new DatabaseQuery(table).ProjectAs("id", "Id").ProjectAs("label", "Label").ProjectAs("note", "Note");
            var binding = new DatabaseUiEditBinding(query, schema, ["Label", "Note"], default);
            var editor = binding.ValidateConnection(db, default);
            Check(!binding.IsInsertableOutput("Id") && binding.IsInsertableOutput("Label"), "Generated identity fields remain read-only during insertion.");
            Reject(() => binding.InsertValues(new Dictionary<string, DatabaseValue> { ["Id"] = new(1L) }, default),
                "Generated primary keys cannot be supplied explicitly.");
            var values = binding.InsertValues(new Dictionary<string, DatabaseValue>(), default);
            Check(values.Count == 0 && binding.InsertedKeyQuery(values) is null, "Database defaults and generated keys are omitted.");
            db.BeginTransaction();
            try
            {
                if (db.SupportsReturning)
                {
                    var returned = db.InsertReturning(table, values, binding.PhysicalKeyColumns);
                    Check(returned.Count == 1, "Generated record returns one primary key.");
                    var locked = editor.SelectForEdit(binding.RecordRowQuery(binding.ReturnedKeyQuery(returned[0], default)));
                    binding.VerifyStoredRecord(locked, values, original: null, default);
                }
                else Check(db.Insert(table, values) == 1, "Generated record insertion affects one row.");
                var row = db.Select(query).Single();
                Check((string?)binding.ReadOutputValue(row, "Label", default).Value == "Default label" &&
                    binding.ReadOutputValue(row, "Note", default).Value is null, "Default and nullable fields are stored by the database.");
            }
            finally { db.RollbackTransaction(); }
            Check(db.Select(query).Count == 0, "Generated record insertion rolls back.");
        }
        finally { schemaConnection.ApplySchema(new DropTableOperation(table)); }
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
