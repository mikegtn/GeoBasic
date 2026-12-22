using System.Text;

namespace GeoBasic.Core;

/// <summary>An immutable, portable database column definition.</summary>
public sealed record DatabaseColumn
{
    public DatabaseColumn(string name, string type, bool nullable = false, long? length = null)
    {
        DatabaseSchemaNames.Validate(name);
        ArgumentNullException.ThrowIfNull(type);
        Name = name;
        Type = type.ToUpperInvariant() switch
        {
            "INTEGER" or "INTEGER?" => "Integer",
            "DOUBLE" => "Double",
            "BOOLEAN" => "Boolean",
            "STRING" or "STRING?" => "String",
            "DATETIME" => "DateTime",
            "DURATION" => "Duration",
            "BLOB" or "INTEGER[]" => "Blob",
            _ => throw new InvalidOperationException($"Unknown portable column type '{type}'.")
        };
        Nullable = nullable || type.EndsWith('?');
        if (Type != "String" && length.HasValue)
            throw new InvalidOperationException("A column length is available only for String columns.");
        if (length is < 1 or > 4000)
            throw new InvalidOperationException("String column lengths must be between 1 and 4000.");
        Length = Type == "String" ? length ?? 255 : null;
    }

    public string Name { get; }
    public string Type { get; }
    public bool Nullable { get; }
    public long? Length { get; }
    public bool IsIdentity { get; private init; }
    public DatabaseValue? DefaultValue { get; private init; }
    public bool HasDefault => DefaultValue is not null;

    public DatabaseColumn WithDefault(DatabaseValue value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (IsIdentity)
            throw new InvalidOperationException("An identity column cannot have a default value.");
        bool compatible = (Type, value.Value) switch
        {
            (_, null) => Nullable,
            ("Integer", long) => true,
            ("Double", long or double) => true,
            ("Boolean", bool) => true,
            ("String", string text) => text.Length <= Length && !text.Contains('\0'),
            ("DateTime", DateTimeOffset) => true,
            ("Duration", TimeSpan) => true,
            ("Blob", byte[]) => true,
            _ => false
        };
        if (!compatible)
            throw new InvalidOperationException($"The value is not a compatible default for column '{Name}'.");
        return this with { DefaultValue = value };
    }

    public DatabaseColumn Identity()
    {
        if (Type != "Integer" || Nullable || HasDefault)
            throw new InvalidOperationException("Identity columns must be non-nullable integers without a default value.");
        return this with { IsIdentity = true };
    }
}

/// <summary>A named table with immutable column and relationship definitions.</summary>
public sealed record DatabaseTable
{
    public DatabaseTable(string name)
    {
        DatabaseSchemaNames.Validate(name);
        Name = name;
    }

    public string Name { get; }
    public IReadOnlyList<DatabaseColumn> Columns { get; private init; } = Array.Empty<DatabaseColumn>();
    public IReadOnlyList<string> PrimaryKeyColumns { get; private init; } = Array.Empty<string>();
    public IReadOnlyList<IReadOnlyList<string>> UniqueConstraints { get; private init; } = Array.Empty<IReadOnlyList<string>>();
    public IReadOnlyList<DatabaseForeignKey> ForeignKeys { get; private init; } = Array.Empty<DatabaseForeignKey>();

    public DatabaseTable Column(DatabaseColumn column)
    {
        ArgumentNullException.ThrowIfNull(column);
        if (Columns.Any(existing => existing.Name.Equals(column.Name, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException($"Table '{Name}' already contains column '{column.Name}'.");
        return this with { Columns = Array.AsReadOnly(Columns.Append(column).ToArray()) };
    }

    public DatabaseTable PrimaryKey(IReadOnlyList<string> columns)
    {
        if (PrimaryKeyColumns.Count != 0)
            throw new InvalidOperationException($"Table '{Name}' already defines a primary key.");
        return this with { PrimaryKeyColumns = DatabaseSchemaNames.Copy(columns) };
    }

    public DatabaseTable Unique(IReadOnlyList<string> columns)
    {
        var copy = DatabaseSchemaNames.Copy(columns);
        if (UniqueConstraints.Any(existing => existing.SequenceEqual(copy, StringComparer.OrdinalIgnoreCase)))
            throw new InvalidOperationException($"Table '{Name}' already defines this unique constraint.");
        return this with { UniqueConstraints = Array.AsReadOnly(UniqueConstraints.Append(copy).ToArray()) };
    }

    public DatabaseTable ForeignKey(IReadOnlyList<string> columns, string table,
        IReadOnlyList<string> references, string onDelete = "NoAction")
    {
        var relation = new DatabaseForeignKey(columns, table, references, onDelete);
        return this with { ForeignKeys = Array.AsReadOnly(ForeignKeys.Append(relation).ToArray()) };
    }

    internal void ValidateDefinition()
    {
        if (Columns.Count == 0)
            throw new InvalidOperationException($"Table '{Name}' requires at least one column.");
        var identities = Columns.Where(column => column.IsIdentity).ToArray();
        if (identities.Length > 1 || identities.Length == 1 &&
            (PrimaryKeyColumns.Count != 1 || !identities[0].Name.Equals(PrimaryKeyColumns[0], StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("An identity column must be the table's sole primary-key column.");
        foreach (string key in PrimaryKeyColumns)
        {
            var column = FindColumn(key);
            if (column.Nullable)
                throw new InvalidOperationException($"Primary-key column '{column.Name}' must be non-nullable.");
        }
        foreach (var key in UniqueConstraints)
            foreach (string column in key)
                FindColumn(column);
        foreach (var foreign in ForeignKeys)
        {
            foreach (string name in foreign.Columns)
            {
                var column = FindColumn(name);
                if (foreign.OnDelete == "SetNull" && !column.Nullable)
                    throw new InvalidOperationException($"SetNull requires nullable foreign-key column '{column.Name}'.");
            }
            if (Name.Equals(foreign.Table, StringComparison.OrdinalIgnoreCase))
                foreach (string reference in foreign.References)
                    FindColumn(reference);
        }
    }

    internal DatabaseColumn FindColumn(string name) => Columns.FirstOrDefault(column =>
        column.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) ??
        throw new InvalidOperationException($"Table '{Name}' does not define column '{name}'.");
}

public sealed record DatabaseForeignKey
{
    public DatabaseForeignKey(IReadOnlyList<string> columns, string table,
        IReadOnlyList<string> references, string onDelete = "NoAction")
    {
        DatabaseSchemaNames.Validate(table);
        ArgumentNullException.ThrowIfNull(onDelete);
        Columns = DatabaseSchemaNames.Copy(columns);
        References = DatabaseSchemaNames.Copy(references);
        if (Columns.Count != References.Count)
            throw new InvalidOperationException("A foreign key must reference the same number of columns.");
        Table = table;
        OnDelete = onDelete.Trim().ToUpperInvariant() switch
        {
            "NOACTION" or "NO ACTION" or "RESTRICT" => "NoAction",
            "CASCADE" => "Cascade",
            "SETNULL" or "SET NULL" => "SetNull",
            _ => throw new InvalidOperationException($"Unsupported foreign-key deletion action '{onDelete}'.")
        };
    }

    public IReadOnlyList<string> Columns { get; }
    public string Table { get; }
    public IReadOnlyList<string> References { get; }
    public string OnDelete { get; }
}

/// <summary>One portable schema change, executable alone or within a migration.</summary>
public abstract record DatabaseSchemaOperation;
public sealed record CreateTableOperation(DatabaseTable Table) : DatabaseSchemaOperation;
public sealed record AddColumnOperation(string Table, DatabaseColumn Column) : DatabaseSchemaOperation;
public sealed record CreateIndexOperation : DatabaseSchemaOperation
{
    public CreateIndexOperation(string table, string name, IReadOnlyList<string> columns, bool unique = false)
    {
        DatabaseSchemaNames.Validate(table);
        DatabaseSchemaNames.Validate(name);
        Table = table;
        Name = name;
        Columns = DatabaseSchemaNames.Copy(columns);
        Unique = unique;
    }

    public string Table { get; }
    public string Name { get; }
    public IReadOnlyList<string> Columns { get; }
    public bool Unique { get; }
}
public sealed record DropTableOperation(string Table) : DatabaseSchemaOperation;
public sealed record DropColumnOperation(string Table, string Column) : DatabaseSchemaOperation;
public sealed record RenameTableOperation(string Table, string NewName) : DatabaseSchemaOperation;
public sealed record RenameColumnOperation(string Table, string Column, string NewName) : DatabaseSchemaOperation;

/// <summary>Optional schema capabilities for database adapters.</summary>
public interface IDatabaseSchemaConnection
{
    bool SupportsTransactionalDdl { get; }
    bool TableExists(string table);
    void ValidateSchema(DatabaseSchemaOperation operation);
    void ApplySchema(DatabaseSchemaOperation operation);
    void AcquireMigrationLock();
    void ReleaseMigrationLock();
}

internal static class DatabaseSchemaNames
{
    private static readonly Encoding StrictUtf8 = new UTF8Encoding(false, true);

    internal static void Validate(string name)
    {
        DatabaseQuery.ValidateIdentifier(name);
        if (StrictUtf8.GetByteCount(name) > 63)
            throw new InvalidOperationException("Portable schema identifiers can contain at most 63 UTF-8 bytes.");
    }

    internal static IReadOnlyList<string> Copy(IReadOnlyList<string> names)
    {
        ArgumentNullException.ThrowIfNull(names);
        if (names.Count == 0)
            throw new InvalidOperationException("A schema key or index requires at least one column.");
        foreach (string name in names)
            Validate(name);
        if (names.Distinct(StringComparer.OrdinalIgnoreCase).Count() != names.Count)
            throw new InvalidOperationException("Schema keys and indexes cannot reference duplicate column names.");
        return Array.AsReadOnly(names.ToArray());
    }
}
