using System.Globalization;
using System.Text;

namespace GeoBasic.Core;

internal enum DatabaseSchemaProvider { SQLite, PostgreSQL, MySQL, SQLServer }

internal sealed record DatabaseSchemaStatement(string Sql, IReadOnlyList<DatabaseValue> Parameters)
{
    internal DatabaseSchemaStatement(string sql) : this(sql, Array.Empty<DatabaseValue>()) { }
}

// DDL uses generated SQL rather than the raw SQL escape hatch. Every identifier
// is quoted and every literal is emitted according to the selected dialect.
internal static class DatabaseSchemaDialect
{
    internal static DatabaseSchemaStatement Render(DatabaseSchemaProvider provider, DatabaseSchemaOperation operation)
    {
        ArgumentNullException.ThrowIfNull(operation);
        string Quote(string name) => Identifier(provider, name);
        return operation switch
        {
            CreateTableOperation create => new(CreateTable(provider, create.Table)),
            AddColumnOperation add => new(AddColumn(provider, add)),
            CreateIndexOperation index => new($"CREATE {(index.Unique ? "UNIQUE " : "")}INDEX {Quote(index.Name)} ON {Quote(index.Table)} ({JoinIdentifiers(provider, index.Columns)})"),
            DropTableOperation drop => new($"DROP TABLE {Quote(drop.Table)}"),
            DropColumnOperation drop => new($"ALTER TABLE {Quote(drop.Table)} DROP COLUMN {Quote(drop.Column)}"),
            RenameTableOperation rename => provider == DatabaseSchemaProvider.SQLServer
                ? new("EXEC sys.sp_rename @objname = @p0, @newname = @p1, @objtype = N'OBJECT'", [new(Quote(rename.Table)), new(Validated(rename.NewName))])
                : new($"ALTER TABLE {Quote(rename.Table)} RENAME TO {Quote(rename.NewName)}"),
            RenameColumnOperation rename => provider == DatabaseSchemaProvider.SQLServer
                ? new("EXEC sys.sp_rename @objname = @p0, @newname = @p1, @objtype = N'COLUMN'", [new($"{Quote(rename.Table)}.{Quote(rename.Column)}"), new(Validated(rename.NewName))])
                : new($"ALTER TABLE {Quote(rename.Table)} RENAME COLUMN {Quote(rename.Column)} TO {Quote(rename.NewName)}"),
            _ => throw new InvalidOperationException("Unknown database schema operation.")
        };
    }

    private static string CreateTable(DatabaseSchemaProvider provider, DatabaseTable table)
    {
        ArgumentNullException.ThrowIfNull(table);
        table.ValidateDefinition();
        var definitions = table.Columns.Select(column => ColumnDefinition(provider, column)).ToList();
        string LocalColumns(IReadOnlyList<string> columns) => JoinIdentifiers(provider,
            columns.Select(name => table.FindColumn(name).Name));
        if (table.PrimaryKeyColumns.Count > 0 &&
            !(provider == DatabaseSchemaProvider.SQLite && table.Columns.Any(column => column.IsIdentity)))
            definitions.Add($"PRIMARY KEY ({LocalColumns(table.PrimaryKeyColumns)})");
        foreach (var unique in table.UniqueConstraints)
            definitions.Add($"UNIQUE ({LocalColumns(unique)})");
        foreach (var foreign in table.ForeignKeys)
        {
            bool self = table.Name.Equals(foreign.Table, StringComparison.OrdinalIgnoreCase);
            string references = self ? LocalColumns(foreign.References) : JoinIdentifiers(provider, foreign.References);
            string action = foreign.OnDelete switch
            {
                "Cascade" => "CASCADE",
                "SetNull" => "SET NULL",
                _ => "NO ACTION"
            };
            definitions.Add($"FOREIGN KEY ({LocalColumns(foreign.Columns)}) REFERENCES {Identifier(provider, self ? table.Name : foreign.Table)} ({references}) ON DELETE {action}");
        }
        string suffix = provider == DatabaseSchemaProvider.MySQL ? " ENGINE=InnoDB DEFAULT CHARACTER SET utf8mb4" : "";
        return $"CREATE TABLE {Identifier(provider, table.Name)} ({string.Join(", ", definitions)}){suffix}";
    }

    private static string AddColumn(DatabaseSchemaProvider provider, AddColumnOperation operation)
    {
        var column = operation.Column ?? throw new InvalidOperationException("An added column needs a definition.");
        if (column.IsIdentity)
            throw new InvalidOperationException("An identity column can be defined only when a table is created.");
        if (!column.Nullable && !column.HasDefault)
            throw new InvalidOperationException("A non-nullable added column requires a default value.");
        string keyword = provider == DatabaseSchemaProvider.SQLServer ? "ADD" : "ADD COLUMN";
        string suffix = provider == DatabaseSchemaProvider.SQLServer && column.Nullable && column.HasDefault ? " WITH VALUES" : "";
        return $"ALTER TABLE {Identifier(provider, operation.Table)} {keyword} {ColumnDefinition(provider, column)}{suffix}";
    }

    private static string ColumnDefinition(DatabaseSchemaProvider provider, DatabaseColumn column)
    {
        string name = Identifier(provider, column.Name);
        if (column.IsIdentity && provider == DatabaseSchemaProvider.SQLite)
            return $"{name} INTEGER PRIMARY KEY AUTOINCREMENT";

        string type = ColumnType(provider, column);
        string identity = column.IsIdentity ? provider switch
        {
            DatabaseSchemaProvider.PostgreSQL => " GENERATED BY DEFAULT AS IDENTITY",
            DatabaseSchemaProvider.MySQL => " AUTO_INCREMENT",
            DatabaseSchemaProvider.SQLServer => " IDENTITY(1,1)",
            _ => ""
        } : "";
        string nullability = column.Nullable ? " NULL" : " NOT NULL";
        string defaultValue = column.DefaultValue is { } value ? " DEFAULT " + Literal(provider, value) : "";
        string lengthCheck = provider == DatabaseSchemaProvider.SQLite && column.Type == "String"
            ? $" CHECK (length({name}) <= {column.Length!.Value.ToString(CultureInfo.InvariantCulture)})" : "";
        return $"{name} {type}{identity}{nullability}{defaultValue}{lengthCheck}";
    }

    private static string ColumnType(DatabaseSchemaProvider provider, DatabaseColumn column)
    {
        string length = column.Length?.ToString(CultureInfo.InvariantCulture) ?? "255";
        return (provider, column.Type) switch
        {
            (_, "Integer") => "BIGINT",
            (DatabaseSchemaProvider.SQLite, "Double") => "REAL",
            (DatabaseSchemaProvider.PostgreSQL, "Double") => "DOUBLE PRECISION",
            (DatabaseSchemaProvider.MySQL, "Double") => "DOUBLE",
            (DatabaseSchemaProvider.SQLServer, "Double") => "FLOAT(53)",
            (DatabaseSchemaProvider.SQLite, "Boolean") => "INTEGER",
            (DatabaseSchemaProvider.SQLServer, "Boolean") => "BIT",
            (_, "Boolean") => "BOOLEAN",
            (DatabaseSchemaProvider.SQLServer, "String") => $"NVARCHAR({length})",
            (_, "String") => $"VARCHAR({length})",
            (DatabaseSchemaProvider.SQLite, "DateTime") => "TEXT",
            (DatabaseSchemaProvider.PostgreSQL, "DateTime") => "TIMESTAMP WITH TIME ZONE",
            (DatabaseSchemaProvider.MySQL, "DateTime") => "DATETIME(6)",
            (DatabaseSchemaProvider.SQLServer, "DateTime") => "DATETIMEOFFSET(7)",
            (DatabaseSchemaProvider.SQLite, "Duration") => "TEXT",
            (DatabaseSchemaProvider.PostgreSQL, "Duration") => "INTERVAL",
            (DatabaseSchemaProvider.MySQL, "Duration") => "TIME(6)",
            (DatabaseSchemaProvider.SQLServer, "Duration") => "NVARCHAR(64)",
            (DatabaseSchemaProvider.PostgreSQL, "Blob") => "BYTEA",
            (DatabaseSchemaProvider.SQLServer, "Blob") => "VARBINARY(MAX)",
            (_, "Blob") => "BLOB",
            _ => throw new InvalidOperationException($"Unsupported column type '{column.Type}'.")
        };
    }

    private static string Literal(DatabaseSchemaProvider provider, DatabaseValue value) => value.Value switch
    {
        null => "NULL",
        long number => number.ToString(CultureInfo.InvariantCulture),
        double number => number.ToString("R", CultureInfo.InvariantCulture),
        bool boolean => provider is DatabaseSchemaProvider.PostgreSQL or DatabaseSchemaProvider.MySQL
            ? boolean ? "TRUE" : "FALSE" : boolean ? "1" : "0",
        string text => StringLiteral(provider, text),
        DateTimeOffset date => DateLiteral(provider, date),
        TimeSpan duration => DurationLiteral(provider, duration),
        byte[] bytes => BlobLiteral(provider, bytes),
        _ => throw new InvalidOperationException("Unsupported column default value.")
    };

    private static string StringLiteral(DatabaseSchemaProvider provider, string value)
    {
        byte[] utf8 = new UTF8Encoding(false, true).GetBytes(value);
        string quoted = "'" + value.Replace("'", "''", StringComparison.Ordinal) + "'";
        return provider switch
        {
            // Hex encoding avoids depending on the connection's backslash mode.
            DatabaseSchemaProvider.MySQL => $"(CONVERT(X'{Convert.ToHexString(utf8)}' USING utf8mb4))",
            DatabaseSchemaProvider.PostgreSQL => "E" + quoted.Replace("\\", "\\\\", StringComparison.Ordinal),
            DatabaseSchemaProvider.SQLServer => "N" + quoted,
            _ => quoted
        };
    }

    private static string DateLiteral(DatabaseSchemaProvider provider, DateTimeOffset value)
    {
        if (provider == DatabaseSchemaProvider.MySQL)
        {
            if (value.Year < 1000)
                throw new InvalidOperationException("MySQL DATETIME defaults require a year of at least 1000.");
            return $"'{value.ToString("yyyy-MM-dd HH:mm:ss.ffffff", CultureInfo.InvariantCulture)}'";
        }
        return StringLiteral(provider, value.ToString("O", CultureInfo.InvariantCulture));
    }

    private static string DurationLiteral(DatabaseSchemaProvider provider, TimeSpan value)
    {
        if (provider == DatabaseSchemaProvider.PostgreSQL)
        {
            decimal seconds = value.Ticks / (decimal)TimeSpan.TicksPerSecond;
            return $"INTERVAL '{seconds.ToString(CultureInfo.InvariantCulture)} seconds'";
        }
        if (provider == DatabaseSchemaProvider.MySQL)
        {
            if (value > TimeSpan.FromHours(839) - TimeSpan.FromSeconds(1) ||
                value < -TimeSpan.FromHours(839) + TimeSpan.FromSeconds(1))
                throw new InvalidOperationException("MySQL TIME defaults must be in the range -838:59:59 to 838:59:59.");
            TimeSpan magnitude = value.Duration();
            long hours = magnitude.Ticks / TimeSpan.TicksPerHour;
            return FormattableString.Invariant($"'{(value < TimeSpan.Zero ? "-" : "")}{hours}:{magnitude.Minutes:00}:{magnitude.Seconds:00}.{magnitude.Ticks % TimeSpan.TicksPerSecond / 10:000000}'");
        }
        return StringLiteral(provider, value.ToString("c", CultureInfo.InvariantCulture));
    }

    private static string BlobLiteral(DatabaseSchemaProvider provider, byte[] value)
    {
        string hex = Convert.ToHexString(value);
        return provider switch
        {
            DatabaseSchemaProvider.PostgreSQL => $"decode('{hex}', 'hex')",
            DatabaseSchemaProvider.MySQL => $"(X'{hex}')",
            DatabaseSchemaProvider.SQLServer => "0x" + hex,
            _ => $"X'{hex}'"
        };
    }

    private static string Validated(string name)
    {
        DatabaseSchemaNames.Validate(name);
        return name;
    }

    internal static string Identifier(DatabaseSchemaProvider provider, string name)
    {
        DatabaseSchemaNames.Validate(name);
        return provider switch
        {
            DatabaseSchemaProvider.MySQL => "`" + name.Replace("`", "``", StringComparison.Ordinal) + "`",
            DatabaseSchemaProvider.SQLServer => "[" + name.Replace("]", "]]", StringComparison.Ordinal) + "]",
            _ => "\"" + name.Replace("\"", "\"\"", StringComparison.Ordinal) + "\""
        };
    }

    private static string JoinIdentifiers(DatabaseSchemaProvider provider, IEnumerable<string> names) =>
        string.Join(", ", names.Select(name => Identifier(provider, name)));
}
