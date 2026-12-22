namespace GeoBasic.Core;

public static partial class Interpreter
{
    internal sealed partial class Execution
    {
        private static DatabaseColumn CreateDatabaseColumn(object?[] arguments) =>
            new((string)arguments[0]!, (string)arguments[1]!,
                arguments.Length >= 3 && (bool)arguments[2]!,
                arguments.Length == 4 ? (long)arguments[3]! : null);

        private static T RequireSchemaValue<T>(object? value, SourceSpan span) where T : class =>
            value as T ?? throw new BasicException(span, "A database schema argument cannot be Nothing.");

        private static IReadOnlyList<string> SchemaColumnNames(object? value, SourceSpan span) =>
            value is string column ? [column] : DatabaseColumns(value, span);

        private static object CallDatabaseSchemaBuilderMethod(object receiver, string name, object?[] args, SourceSpan span)
        {
            try
            {
                string method = name.ToUpperInvariant();
                return (receiver, method) switch
                {
                    (DatabaseColumn column, "WITHDEFAULT") => column.WithDefault(RequireSchemaValue<DatabaseValue>(args[0], span)),
                    (DatabaseColumn column, "IDENTITY") => column.Identity(),
                    (DatabaseTable table, "COLUMN") => table.Column(args.Length == 1
                        ? RequireSchemaValue<DatabaseColumn>(args[0], span) : CreateDatabaseColumn(args)),
                    (DatabaseTable table, "PRIMARYKEY") => table.PrimaryKey(SchemaColumnNames(args[0], span)),
                    (DatabaseTable table, "UNIQUE") => table.Unique(SchemaColumnNames(args[0], span)),
                    (DatabaseTable table, "FOREIGNKEY") => table.ForeignKey(SchemaColumnNames(args[0], span),
                        (string)args[1]!, SchemaColumnNames(args[2], span), args.Length == 4 ? (string)args[3]! : "NoAction"),
                    (DatabaseMigration migration, "CREATETABLE") => migration.CreateTable(RequireSchemaValue<DatabaseTable>(args[0], span)),
                    (DatabaseMigration migration, "ADDCOLUMN") => migration.AddColumn((string)args[0]!, RequireSchemaValue<DatabaseColumn>(args[1], span)),
                    (DatabaseMigration migration, "CREATEINDEX") => migration.CreateIndex((string)args[0]!, (string)args[1]!,
                        SchemaColumnNames(args[2], span), args.Length == 4 && (bool)args[3]!),
                    (DatabaseMigration migration, "DROPTABLE") => migration.DropTable((string)args[0]!),
                    (DatabaseMigration migration, "DROPCOLUMN") => migration.DropColumn((string)args[0]!, (string)args[1]!),
                    (DatabaseMigration migration, "RENAMETABLE") => migration.RenameTable((string)args[0]!, (string)args[1]!),
                    (DatabaseMigration migration, "RENAMECOLUMN") => migration.RenameColumn((string)args[0]!, (string)args[1]!, (string)args[2]!),
                    _ => throw new BasicException(span, $"Unknown database schema method '{name}'.")
                };
            }
            catch (Exception error) when (error is not BasicException and not OperationCanceledException)
            {
                throw new BasicException(span, error.Message);
            }
        }

        private static DatabaseSchemaOperation BuildSchemaOperation(string method, object?[] args, SourceSpan span) => method switch
        {
            "CREATETABLE" => new CreateTableOperation(RequireSchemaValue<DatabaseTable>(args[0], span)),
            "ADDCOLUMN" => new AddColumnOperation((string)args[0]!, RequireSchemaValue<DatabaseColumn>(args[1], span)),
            "CREATEINDEX" => new CreateIndexOperation((string)args[0]!, (string)args[1]!,
                SchemaColumnNames(args[2], span), args.Length == 4 && (bool)args[3]!),
            "DROPTABLE" => new DropTableOperation((string)args[0]!),
            "DROPCOLUMN" => new DropColumnOperation((string)args[0]!, (string)args[1]!),
            "RENAMETABLE" => new RenameTableOperation((string)args[0]!, (string)args[1]!),
            "RENAMECOLUMN" => new RenameColumnOperation((string)args[0]!, (string)args[1]!, (string)args[2]!),
            _ => throw new BasicException(span, $"Unknown database schema operation '{method}'.")
        };

        private static bool DatabaseTableExists(IDatabaseConnection connection, string table)
        {
            DatabaseQuery.ValidateIdentifier(table);
            return connection is IDatabaseSchemaConnection schema
                ? schema.TableExists(table)
                : connection.Tables().Contains(table, StringComparer.OrdinalIgnoreCase);
        }
    }
}
