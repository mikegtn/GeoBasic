using System.Security.Cryptography;
using System.Text.Json;

namespace GeoBasic.Core;

/// <summary>An immutable, ordered collection of portable database schema changes.</summary>
public sealed class DatabaseMigration
{
    public DatabaseMigration(long version, string name)
    {
        if (version <= 0)
            throw new InvalidOperationException("A database migration version must be positive.");
        if (string.IsNullOrWhiteSpace(name) || name.Length > 255)
            throw new InvalidOperationException("A database migration requires a name of 1 to 255 characters.");
        Version = version;
        Name = name;
    }

    private DatabaseMigration(DatabaseMigration migration, DatabaseSchemaOperation operation)
        : this(migration.Version, migration.Name) =>
        Operations = Array.AsReadOnly(migration.Operations.Append(operation).ToArray());

    public long Version { get; }
    public string Name { get; }
    public IReadOnlyList<DatabaseSchemaOperation> Operations { get; } = Array.Empty<DatabaseSchemaOperation>();

    public DatabaseMigration CreateTable(DatabaseTable table) => Append(new CreateTableOperation(table));
    public DatabaseMigration AddColumn(string table, DatabaseColumn column) => Append(new AddColumnOperation(table, column));
    public DatabaseMigration CreateIndex(string table, string name, IReadOnlyList<string> columns, bool unique = false) =>
        Append(new CreateIndexOperation(table, name, Array.AsReadOnly(columns.ToArray()), unique));
    public DatabaseMigration DropTable(string table) => Append(new DropTableOperation(table));
    public DatabaseMigration DropColumn(string table, string column) => Append(new DropColumnOperation(table, column));
    public DatabaseMigration RenameTable(string table, string newName) => Append(new RenameTableOperation(table, newName));
    public DatabaseMigration RenameColumn(string table, string column, string newName) => Append(new RenameColumnOperation(table, column, newName));

    private DatabaseMigration Append(DatabaseSchemaOperation operation) => new(this, operation);

    // A versioned, deterministic representation of schema intent. The hash is
    // independent of native SQL syntax and provider implementation details.
    internal string Fingerprint()
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartArray();
            writer.WriteNumberValue(1);
            writer.WriteNumberValue(Version);
            writer.WriteStringValue(Name);
            foreach (var operation in Operations)
                WriteOperation(writer, operation);
            writer.WriteEndArray();
        }
        return Convert.ToHexString(SHA256.HashData(stream.ToArray()));
    }

    private static void WriteOperation(Utf8JsonWriter writer, DatabaseSchemaOperation operation)
    {
        writer.WriteStartArray();
        switch (operation)
        {
            case CreateTableOperation create:
                writer.WriteStringValue("CreateTable");
                writer.WriteStringValue(create.Table.Name);
                writer.WriteStartArray();
                foreach (var column in create.Table.Columns) WriteColumn(writer, column);
                writer.WriteEndArray();
                JsonSerializer.Serialize(writer, create.Table.PrimaryKeyColumns);
                JsonSerializer.Serialize(writer, create.Table.UniqueConstraints);
                writer.WriteStartArray();
                foreach (var foreign in create.Table.ForeignKeys)
                {
                    writer.WriteStartArray();
                    JsonSerializer.Serialize(writer, foreign.Columns);
                    writer.WriteStringValue(foreign.Table);
                    JsonSerializer.Serialize(writer, foreign.References);
                    writer.WriteStringValue(foreign.OnDelete);
                    writer.WriteEndArray();
                }
                writer.WriteEndArray();
                break;
            case AddColumnOperation add:
                writer.WriteStringValue("AddColumn");
                writer.WriteStringValue(add.Table);
                WriteColumn(writer, add.Column);
                break;
            case CreateIndexOperation index:
                writer.WriteStringValue("CreateIndex");
                writer.WriteStringValue(index.Table);
                writer.WriteStringValue(index.Name);
                JsonSerializer.Serialize(writer, index.Columns);
                writer.WriteBooleanValue(index.Unique);
                break;
            case DropTableOperation drop:
                writer.WriteStringValue("DropTable");
                writer.WriteStringValue(drop.Table);
                break;
            case DropColumnOperation drop:
                writer.WriteStringValue("DropColumn");
                writer.WriteStringValue(drop.Table);
                writer.WriteStringValue(drop.Column);
                break;
            case RenameTableOperation rename:
                writer.WriteStringValue("RenameTable");
                writer.WriteStringValue(rename.Table);
                writer.WriteStringValue(rename.NewName);
                break;
            case RenameColumnOperation rename:
                writer.WriteStringValue("RenameColumn");
                writer.WriteStringValue(rename.Table);
                writer.WriteStringValue(rename.Column);
                writer.WriteStringValue(rename.NewName);
                break;
            default: throw new InvalidOperationException("Unsupported database schema operation.");
        }
        writer.WriteEndArray();
    }

    private static void WriteColumn(Utf8JsonWriter writer, DatabaseColumn column)
    {
        writer.WriteStartArray();
        writer.WriteStringValue(column.Name);
        writer.WriteStringValue(column.Type);
        writer.WriteBooleanValue(column.Nullable);
        if (column.Length is long length) writer.WriteNumberValue(length); else writer.WriteNullValue();
        writer.WriteBooleanValue(column.IsIdentity);
        writer.WriteBooleanValue(column.HasDefault);
        if (column.DefaultValue is { } value)
        {
            writer.WriteStringValue(value.Kind);
            JsonSerializer.Serialize(writer, value.Value);
        }
        writer.WriteEndArray();
    }
}
