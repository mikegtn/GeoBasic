using System.Globalization;

namespace GeoBasic.Core;

public static partial class Interpreter
{
    internal sealed partial class Execution
    {
        private object CreateDatabaseInstance(string type, object?[] arguments, SourceSpan span)
        {
            try
            {
                switch (DatabaseBindings.CanonicalType(type))
                {
                    case DatabaseBindings.DatabaseType:
                        RejectTransactionEffect("creating Database", span);
                        return nativeLifetime.Track(new BasicDatabase((string)arguments[0]!, (string)arguments[1]!));
                    case DatabaseBindings.QueryType:
                        return new DatabaseQuery((string)arguments[0]!);
                    case DatabaseBindings.ExpressionType:
                        return CreateDatabaseExpression(arguments[0], span);
                    case DatabaseBindings.WindowType:
                        return new DatabaseWindow();
                    case DatabaseBindings.ValueType:
                        return CreateDatabaseValue(arguments[0], span);
                    case DatabaseBindings.ColumnType:
                        return CreateDatabaseColumn(arguments);
                    case DatabaseBindings.TableType:
                        return new DatabaseTable((string)arguments[0]!);
                    case DatabaseBindings.MigrationType:
                        return new DatabaseMigration((long)arguments[0]!, (string)arguments[1]!);
                    default:
                        throw new InvalidOperationException($"Unknown database type '{type}'.");
                }
            }
            catch (Exception error) when (error is not BasicException and not OperationCanceledException)
            {
                throw new BasicException(span, error.Message);
            }
        }

        private static DatabaseValue CreateDatabaseValue(object? value, SourceSpan span)
        {
            if (value is DatabaseValue databaseValue)
                return databaseValue;
            if (value is BasicEnum enumeration)
                value = enumeration.NumericValue;
            if (value is BasicArray array)
            {
                if (array.ElementType != "Integer")
                    throw new BasicException(span, "Database blobs require an Integer[] array.");
                var bytes = new byte[array.Length];
                int index = 0;
                foreach (var element in array.Values)
                {
                    if (element is not long number || number is < 0 or > 255)
                        throw new BasicException(span, "Database blob elements must be integers from 0 to 255.");
                    bytes[index++] = (byte)number;
                }
                value = bytes;
            }
            return new DatabaseValue(value);
        }

        private static object? ReadDatabaseMember(object receiver, string name, SourceSpan span)
        {
            object? gate = (receiver as BasicDatabase)?.Gate;
            if (gate is not null && !Monitor.TryEnter(gate))
                throw new BasicException(span, "The database connection is busy on another thread.");
            try
            {
                return (receiver, name.ToUpperInvariant()) switch
                {
                    (BasicDatabase db, "DRIVER") => db.Driver,
                    (BasicDatabase db, "ISOPEN") => db.IsOpen,
                    (BasicDatabase db, "SUPPORTSTRANSACTIONS") => db.SupportsTransactions,
                    (BasicDatabase db, "SUPPORTSSAVEPOINTS") => db.SupportsSavepoints,
                    (BasicDatabase db, "SUPPORTSRETURNING") => db.SupportsReturning,
                    (BasicDatabase db, "SUPPORTSTRANSACTIONALDDL") => db.Connection is IDatabaseSchemaConnection { SupportsTransactionalDdl: true },
                    (BasicDatabase db, "SUPPORTSJOINEDQUERIES") => db.Connection.SupportsJoinedQueries,
                    (BasicDatabase db, "SUPPORTSADVANCEDQUERIES") => db.Connection.SupportsAdvancedQueries,
                    (BasicDatabase db, "SUPPORTSANALYTICQUERIES") => db.Connection.SupportsAnalyticQueries,
                    (BasicDatabase db, "SUPPORTSFORMULAEVALUATION") => db.Connection is ISpreadsheetDatabaseConnection,
                    (DatabaseQuery query, "TABLE") => query.Table,
                    (DatabaseValue value, "KIND") => value.Kind,
                    (DatabaseValue value, "ISNULL") => value.Kind == "Null",
                    (DatabaseExpression expression, "KIND") => expression.Kind,
                    (DatabaseWindow window, "PARTITIONCOLUMNS") => BasicArray.FromValues("String", window.PartitionColumns, span),
                    (DatabaseWindow window, "ORDERCOUNT") => (long)window.Orders.Count,
                    (DatabaseWindow window, "HASFRAME") => window.HasFrame,
                    (DatabaseWindow window, "FRAMESTART") => window.Start,
                    (DatabaseWindow window, "FRAMEEND") => window.End,
                    (DatabaseColumn column, "NAME") => column.Name,
                    (DatabaseColumn column, "TYPE") => column.Type,
                    (DatabaseColumn column, "NULLABLE") => column.Nullable,
                    (DatabaseColumn column, "LENGTH") => column.Length,
                    (DatabaseColumn column, "HASDEFAULT") => column.HasDefault,
                    (DatabaseColumn column, "ISIDENTITY") => column.IsIdentity,
                    (DatabaseTable table, "NAME") => table.Name,
                    (DatabaseTable table, "COLUMNS") => BasicArray.FromValues(DatabaseBindings.ColumnType, table.Columns, span),
                    (DatabaseMigration migration, "VERSION") => migration.Version,
                    (DatabaseMigration migration, "NAME") => migration.Name,
                    (DatabaseMigration migration, "STEPCOUNT") => (long)migration.Operations.Count,
                    _ => throw new BasicException(span, $"Unknown database property '{name}'.")
                };
            }
            catch (Exception error) when (error is not BasicException and not OperationCanceledException)
            {
                throw new BasicException(span, error.Message);
            }
            finally
            {
                if (gate is not null) Monitor.Exit(gate);
            }
        }

        private object? CallDatabaseValueMethod(DatabaseValue value, string name, SourceSpan span) =>
            ConvertDatabaseValue(value, name.ToUpperInvariant() switch
            {
                "TOINT" => "Integer",
                "TODBL" => "Double",
                "TOSTR" => "String",
                "TOBOOL" => "Boolean",
                "TODATETIME" => "DateTime",
                "TODURATION" => "Duration",
                "TOBYTES" => "Integer[]",
                _ => throw new BasicException(span, $"Unknown DBValue method '{name}'.")
            }, span);

        private static DatabaseQuery CallDatabaseQueryMethod(DatabaseQuery query, string name, object?[] args, SourceSpan span)
        {
            try
            {
                return name.ToUpperInvariant() switch
                {
                    "WHERE" when args.Length == 1 => query.Where(RequireDatabaseExpression(args[0], span)),
                    "WHERE" => query.Where((string)args[0]!, (string)args[1]!,
                        args[2] as DatabaseValue ?? throw new BasicException(span, "Where requires a DBValue.")),
                    "WHERENULL" => query.WhereNull((string)args[0]!),
                    "ORDERBY" when args[0] is string column => query.OrderBy(column, args.Length == 2 && (bool)args[1]!),
                    "ORDERBY" => query.OrderBy(RequireDatabaseExpression(args[0], span), args.Length == 2 && (bool)args[1]!),
                    "PROJECT" => query.Project(DatabaseColumns(args[0], span)),
                    "PROJECTAS" when args[0] is string column => query.ProjectAs(column, (string)args[1]!),
                    "PROJECTAS" => query.ProjectAs(RequireDatabaseExpression(args[0], span), (string)args[1]!),
                    "GROUPBY" when args[0] is string column => query.GroupBy(column),
                    "GROUPBY" => query.GroupBy(DatabaseColumns(args[0], span)),
                    "HAVING" => query.Having(RequireDatabaseExpression(args[0], span)),
                    "AGGREGATE" => query.Aggregate((string)args[0]!, (string)args[1]!, (string)args[2]!, args.Length == 4 && (bool)args[3]!),
                    "WITH" => query.With((string)args[0]!, RequireDatabaseQuery(args[1], span)),
                    "UNION" => query.Union(RequireDatabaseQuery(args[0], span)),
                    "UNIONALL" => query.UnionAll(RequireDatabaseQuery(args[0], span)),
                    "INTERSECT" => query.Intersect(RequireDatabaseQuery(args[0], span)),
                    "EXCEPT" => query.Except(RequireDatabaseQuery(args[0], span)),
                    "WINDOW" => query.Window((string)args[0]!, (string)args[1]!, (string)args[2]!,
                        RequireSchemaValue<DatabaseWindow>(args[3], span), args.Length >= 5 ? (long)args[4]! : null,
                        args.Length == 6 ? RequireSchemaValue<DatabaseValue>(args[5], span) : null),
                    "ALIAS" => query.Alias((string)args[0]!),
                    "INNERJOIN" => query.InnerJoin((string)args[0]!, (string)args[1]!, (string)args[2]!, (string)args[3]!),
                    "LEFTJOIN" => query.LeftJoin((string)args[0]!, (string)args[1]!, (string)args[2]!, (string)args[3]!),
                    "LIMIT" => query.Limit((long)args[0]!, args.Length == 2 ? (long)args[1]! : 0L),
                    "ALLROWS" => query.AllRows(),
                    _ => throw new BasicException(span, $"Unknown DBQuery method '{name}'.")
                };
            }
            catch (Exception error) when (error is not BasicException and not OperationCanceledException)
            {
                throw new BasicException(span, error.Message);
            }
        }

        private object? CallDatabaseMethod(BasicDatabase db, string name, object?[] args, SourceSpan span)
        {
            CheckAsyncCancellation();
            string? target = null;
            if (GenericTypeNames.TryParse(name, out var definition, out var types))
            {
                name = definition;
                target = CanonicalTypeName(types[0]);
            }
            var method = name.ToUpperInvariant();
            bool portable = !DatabaseBindings.IsSchemaOperation(method) &&
                method is not ("OPEN" or "CLOSE" or "EXECUTESQL" or "QUERYSQL" or "TABLES" or "COLUMNS" or
                    "MIGRATE" or "SCHEMAVERSION" or "TABLEEXISTS");
            if (!portable)
                RejectTransactionEffect("Database." + name, span);
            if (Monitor.IsEntered(db.Gate) || !Monitor.TryEnter(db.Gate))
                throw new BasicException(span, "The database connection is busy with another operation.");
            try
            {
                if (portable)
                    EnlistDatabase(db, span);
                object? result = ExecuteDatabaseMethod(db, method, target, args, span);
                if (portable)
                    CheckDatabaseTransactionHealth(db, span);
                CheckAsyncCancellation();
                return result;
            }
            catch (Exception error)
            {
                if (portable)
                    CheckDatabaseTransactionHealth(db, span);
                if (error is BasicException or OperationCanceledException)
                    throw;
                throw new BasicException(span, $"Database.{name}: {error.Message}");
            }
            finally { Monitor.Exit(db.Gate); }
        }

        private object? ExecuteDatabaseMethod(BasicDatabase db, string method, string? target, object?[] args, SourceSpan span)
        {
            if (method == "OPEN") { db.Open(); return null; }
            if (method == "CLOSE") { db.Close(); return null; }
            if (DatabaseBindings.IsSchemaOperation(method))
            {
                ApplyDatabaseSchema(db, BuildSchemaOperation(method, args, span), span);
                return null;
            }
            var connection = db.Connection;
            switch (method)
            {
                case "SELECT":
                    return ProjectDatabaseRows(SelectDatabaseRows(connection, RequireDatabaseReadQuery(connection, args[0], span),
                            target is null ? null : DatabaseBindings.SequenceElementType(target)),
                        target ?? DatabaseBindings.RowsType, ReadDatabaseMap(args, 1, span), span);
                case "SELECTONE":
                    return ProjectSingleDatabaseRow(SelectDatabaseRows(connection, RequireDatabaseReadQuery(connection, args[0], span), target),
                        target!, ReadDatabaseMap(args, 1, span), span);
                case "COUNT":
                    return connection.Count(RequireDatabaseReadQuery(connection, args[0], span));
                case "EXISTS":
                    return connection.Exists(RequireDatabaseReadQuery(connection, args[0], span));
                case "INSERT":
                    return connection.Insert((string)args[0]!, ReadDatabaseWriteValues(args[1], ReadDatabaseMap(args, 2, span), span));
                case "INSERTMANY":
                    return InsertDatabaseRows(db, (string)args[0]!, args[1], ReadDatabaseMap(args, 2, span), span);
                case "INSERTRETURNING":
                    if (!connection.SupportsReturning)
                        throw new BasicException(span, "This database driver does not support returning rows from an insert.");
                    var columns = DatabaseColumns(args[2], span);
                    var map = ReadDatabaseMap(args, 3, span);
                    var returned = connection.InsertReturning((string)args[0]!, ReadDatabaseWriteValues(args[1], map, span), columns);
                    var returnMap = target == DatabaseBindings.RowType || DatabaseBindings.IsScalarType(target!, enums.ContainsKey)
                        ? null
                        : map?.Where(pair => columns.Contains(pair.Key, StringComparer.OrdinalIgnoreCase))
                        .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.OrdinalIgnoreCase);
                    return ProjectSingleDatabaseRow(returned, target!, returnMap is { Count: > 0 } ? returnMap : null, span);
                case "UPDATE":
                    return connection.Update(RequireDatabaseWriteQuery(connection, args[0], span), ReadDatabaseWriteValues(args[1], ReadDatabaseMap(args, 2, span), span));
                case "DELETE":
                    return connection.Delete(RequireDatabaseWriteQuery(connection, args[0], span));
                case "QUERYSQL":
                    return ProjectDatabaseRows(QuerySqlDatabaseRows(connection, (string)args[0]!, ReadSqlParameters(args, span),
                            target is null ? null : DatabaseBindings.SequenceElementType(target)),
                        target ?? DatabaseBindings.RowsType, null, span);
                case "EXECUTESQL":
                    return connection.ExecuteSql((string)args[0]!, ReadSqlParameters(args, span));
                case "TABLES":
                    return BasicArray.FromValues("String", connection.Tables(), span);
                case "COLUMNS":
                    return BasicArray.FromValues("String", connection.Columns((string)args[0]!), span);
                case "MIGRATE":
                    return MigrateDatabase(db, RequireSchemaValue<DatabaseMigration>(args[0], span), span);
                case "SCHEMAVERSION":
                    return DatabaseSchemaVersion(db, span);
                case "TABLEEXISTS":
                    return DatabaseTableExists(connection, (string)args[0]!);
                case "RECALCULATE":
                case "CREATEWORKSHEET":
                case "FORMATRANGE":
                case "SETSHAREDFORMULA":
                case "SETARRAYFORMULA":
                case "CLEARARRAYFORMULA":
                    if (connection is not ISpreadsheetDatabaseConnection spreadsheet)
                        throw new BasicException(span, "The connected database does not support spreadsheet operations.");
                    switch (method)
                    {
                        case "RECALCULATE": spreadsheet.Recalculate(); break;
                        case "CREATEWORKSHEET":
                            spreadsheet.CreateWorksheet((string)args[0]!, args.Length == 2 ? DatabaseColumns(args[1], span) : Array.Empty<string>());
                            break;
                        case "FORMATRANGE":
                            spreadsheet.FormatRange((string)args[0]!, (string)args[1]!, ReadSpreadsheetFormatting(args[2], span));
                            break;
                        case "SETSHAREDFORMULA": spreadsheet.SetSharedFormula((string)args[0]!, (string)args[1]!, (string)args[2]!); break;
                        case "SETARRAYFORMULA": spreadsheet.SetArrayFormula((string)args[0]!, (string)args[1]!, (string)args[2]!); break;
                        case "CLEARARRAYFORMULA": spreadsheet.ClearArrayFormula((string)args[0]!, (string)args[1]!); break;
                    }
                    return null;
                default:
                    throw new BasicException(span, $"Unknown database method '{method}'.");
            }
        }

        private static DatabaseQuery RequireDatabaseQuery(object? value, SourceSpan span) =>
            value as DatabaseQuery ?? throw new BasicException(span, "The database query is Nothing.");

        private static DatabaseQuery RequireDatabaseReadQuery(IDatabaseConnection connection, object? value, SourceSpan span)
        {
            var query = RequireDatabaseQuery(value, span);
            if (query.RequiresJoinedQuerySupport && !connection.SupportsJoinedQueries)
                throw new BasicException(span, "The selected database driver does not support joined queries or aliases.");
            if (query.RequiresAdvancedQuerySupport && !connection.SupportsAdvancedQueries)
                throw new BasicException(span, "The selected database driver does not support advanced queries.");
            if (query.RequiresAnalyticQuerySupport && !connection.SupportsAnalyticQueries)
                throw new BasicException(span, "The selected database driver does not support CTEs, window functions or set operations.");
            return query;
        }

        private static DatabaseQuery RequireDatabaseWriteQuery(IDatabaseConnection connection, object? value, SourceSpan span)
        {
            var query = RequireDatabaseQuery(value, span);
            if (query.HasWriteIncompatibleShape)
                throw new BasicException(span, "Update and Delete do not accept table aliases, joins, projections, grouping, ordering, limits, subqueries, CTEs or set operations.");
            if (query.RequiresAdvancedQuerySupport && !connection.SupportsAdvancedQueries)
                throw new BasicException(span, "The selected database driver does not support advanced queries.");
            return query;
        }

        private static IReadOnlyList<string> DatabaseColumns(object? value, SourceSpan span)
        {
            if (value is not BasicArray array || array.ElementType != "String")
                throw new BasicException(span, "Database columns must be a String[] array.");
            return array.Values.Select(element => element as string ??
                throw new BasicException(span, "A database column cannot be Nothing.")).ToArray();
        }

        private static Dictionary<string, string>? ReadDatabaseMap(object?[] args, int index, SourceSpan span)
        {
            if (args.Length <= index)
                return null;
            if (args[index] is not BasicDictionary dictionary)
                throw new BasicException(span, "The database mapping is Nothing.");
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var members = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in dictionary.Entries)
            {
                if (entry.Key is not string column || entry.Value.Value is not string member ||
                    string.IsNullOrWhiteSpace(column) || string.IsNullOrWhiteSpace(member))
                    throw new BasicException(span, "Database mappings require named columns and members.");
                if (!map.TryAdd(column, member) || !members.Add(member))
                    throw new BasicException(span, "A database mapping contains duplicate column or member names.");
            }
            return map;
        }

        private static Dictionary<string, string> ReadSpreadsheetFormatting(object? value, SourceSpan span)
        {
            if (value is not BasicDictionary dictionary)
                throw new BasicException(span, "Spreadsheet formatting is Nothing.");
            var options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in dictionary.Entries)
            {
                if (entry.Key is not string name || entry.Value.Value is not string setting ||
                    !options.TryAdd(name, setting))
                    throw new BasicException(span, "Spreadsheet formatting requires unique named string options.");
            }
            return options;
        }

        private static IReadOnlyDictionary<string, DatabaseValue> ReadSqlParameters(object?[] args, SourceSpan span) =>
            args.Length == 1 ? new Dictionary<string, DatabaseValue>() : ReadDatabaseDictionary(args[1], span);

        private static IReadOnlyDictionary<string, DatabaseValue> ReadDatabaseDictionary(object? value, SourceSpan span)
        {
            if (value is not BasicDictionary dictionary)
                throw new BasicException(span, "The database values dictionary is Nothing.");
            return dictionary.CaptureDatabaseValues(span);
        }

        private IReadOnlyDictionary<string, DatabaseValue> ReadDatabaseWriteValues(object? value,
            Dictionary<string, string>? map, SourceSpan span)
        {
            if (value is BasicDictionary)
                return ReadDatabaseDictionary(value, span);

            var members = new Dictionary<string, (string Type, Func<object?> Read)>(StringComparer.OrdinalIgnoreCase);
            if (value is BasicRecord record)
            {
                foreach (var field in record.Fields)
                    members.Add(field.Key, (field.Value.TypeName, () => field.Value.Value));
            }
            else if (value is ObjectInstance instance)
            {
                foreach (var member in JsonPublicMembers(classes[instance.TypeName]))
                {
                    string type = member is FieldDecl field ? field.TypeName : ((PropertyDecl)member).TypeName;
                    members.Add(member.Name, (type, () => ReadMember(instance, member.Name, false, new Scope(), span, span)));
                }
            }
            else
                throw new BasicException(span, "Database writes require a row dictionary, a class instance or a record.");

            var mapping = map ?? members.Keys.ToDictionary(name => name, name => name, StringComparer.OrdinalIgnoreCase);
            var values = new Dictionary<string, DatabaseValue>(StringComparer.OrdinalIgnoreCase);
            foreach (var (column, member) in mapping)
            {
                if (!members.TryGetValue(member, out var binding))
                    throw new BasicException(span, $"Database mapping refers to unknown public member '{member}'.");
                if (!DatabaseBindings.IsScalarType(CanonicalTypeName(binding.Type), enums.ContainsKey))
                    throw new BasicException(span, $"Database member '{member}' has unsupported type '{binding.Type}'. Supply a scalar mapping.");
                values.Add(column, CreateDatabaseValue(binding.Read(), span));
            }
            return values;
        }

        private long InsertDatabaseRows(BasicDatabase db, string table, object? values, Dictionary<string, string>? map, SourceSpan span)
        {
            IEnumerable<object?> sequence = values switch
            {
                BasicArray array => array.Values,
                BasicList list => list.Values,
                _ => throw new BasicException(span, "InsertMany requires a non-null array or List.")
            };
            var rows = sequence.Select(value => ReadDatabaseWriteValues(value, map, span)).ToArray();
            if (rows.Length == 0)
                return 0L;
            var connection = db.Connection;
            if (!connection.SupportsTransactions || InTransaction && !connection.SupportsSavepoints)
                throw new BasicException(span, "InsertMany requires atomic transaction support, including savepoints inside Transaction.");
            bool nested = InTransaction;
            string savepoint = "geobasic_batch_" + Guid.NewGuid().ToString("N")[..16];
            bool started = false;
            bool committing = false;
            try
            {
                if (nested) connection.Savepoint(savepoint);
                else connection.BeginTransaction();
                started = true;
                if (ReadDatabaseState(connection) != DatabaseTransactionState.Active)
                    throw new InvalidOperationException("The database did not establish an active transaction.");
                long affected = 0;
                if (connection is IDatabaseBatchInsertConnection batch)
                {
                    CheckAsyncCancellation();
                    affected = batch.InsertMany(table, rows, ActiveCancellation);
                }
                else
                {
                    foreach (var row in rows)
                    {
                        CheckAsyncCancellation();
                        affected = checked(affected + connection.Insert(table, row));
                    }
                }
                CheckAsyncCancellation();
                committing = true;
                if (nested) connection.ReleaseSavepoint(savepoint);
                else connection.CommitTransaction();
                if (ReadDatabaseState(connection) != (nested ? DatabaseTransactionState.Active : DatabaseTransactionState.Inactive))
                    throw new InvalidOperationException("The database did not confirm the expected state after InsertMany.");
                return affected;
            }
            catch (Exception error)
            {
                try
                {
                    if (nested && (!started || committing) && transactionDatabase is not null)
                        transactionDatabase.Failure = "InsertMany savepoint creation or release failed.";
                    if (nested && started)
                    {
                        connection.RollbackToSavepoint(savepoint);
                        connection.ReleaseSavepoint(savepoint);
                    }
                    else if (!nested)
                    {
                        var state = ReadDatabaseState(connection);
                        if (committing && state != DatabaseTransactionState.Active &&
                            !(error is DatabaseCommitRolledBackException && state == DatabaseTransactionState.Inactive))
                            throw new InvalidOperationException("The database did not confirm its commit outcome.");
                        connection.RollbackTransaction();
                        if (ReadDatabaseState(connection) != DatabaseTransactionState.Inactive)
                            throw new InvalidOperationException("The database did not confirm rollback.");
                    }
                }
                catch (Exception rollbackError)
                {
                    if (nested && transactionDatabase is not null)
                        transactionDatabase.Failure = $"InsertMany savepoint rollback failed: {rollbackError.Message}";
                    else
                        InvalidateDatabase(db);
                    throw new BasicException(span, $"InsertMany rollback failed: {rollbackError.Message}");
                }
                throw;
            }
        }

        private readonly record struct DatabaseRowShape(IReadOnlyList<string>? Columns,
            (string Name, string Type)[]? Members, ClassProjectionShape? Class = null,
            RecordProjectionShape? Record = null);

        private sealed record ClassProjectionShape(ObjectLayout Layout, BoundMember[] Bindings,
            object?[] Pending, bool ImplicitRootConstructor, int[]? ColumnAtSlot);

        private sealed record RecordProjectionShape(RecordDecl Declaration, int[] ColumnAtField, object?[] Pending);

        private IReadOnlyList<DatabaseRow> SelectDatabaseRows(IDatabaseConnection connection, DatabaseQuery query, string? target) =>
            connection is SqliteDatabaseConnection sqlite && IsDatabaseEntity(target)
                ? sqlite.SelectForProjection(query)
                : connection.Select(query);

        private IReadOnlyList<DatabaseRow> QuerySqlDatabaseRows(IDatabaseConnection connection, string sql,
            IReadOnlyDictionary<string, DatabaseValue> parameters, string? target) =>
            connection is SqliteDatabaseConnection sqlite && IsDatabaseEntity(target)
                ? sqlite.QuerySqlForProjection(sql, parameters)
                : connection.QuerySql(sql, parameters);

        private bool IsDatabaseEntity(string? target) => target is not null &&
            (classes.ContainsKey(target) || records.ContainsKey(target));

        private object ProjectDatabaseRows(IReadOnlyList<DatabaseRow> rows, string target,
            Dictionary<string, string>? map, SourceSpan span)
        {
            string element = DatabaseBindings.SequenceElementType(target)!;
            if (rows.Count > BasicArray.MaxLength)
                throw new BasicException(span, "Database result exceeds the collection length limit.");
            DatabaseRowShape shape = default;
            bool asArray = target.EndsWith("[]", StringComparison.Ordinal);
            bool repeated = rows.Count > 1;
            if (asArray && classes.ContainsKey(element))
            {
                var array = BasicArray.CreateObjectDefaultArray(element, rows.Count, span);
                for (int i = 0; i < rows.Count; i++)
                    array.WriteObjectAt(i, (ObjectInstance)ProjectDatabaseRow(rows[i], element, map, span, ref shape, repeated)!);
                return array;
            }
            var values = new object?[rows.Count];
            for (int i = 0; i < values.Length; i++)
                values[i] = ProjectDatabaseRow(rows[i], element, map, span, ref shape, repeated);
            if (asArray)
                return records.ContainsKey(element)
                    ? BasicArray.FromOwnedRecords(element, values, span)
                    : BasicArray.FromValues(element, values, span);
            var list = new BasicList(element);
            foreach (var value in values)
                list.Invoke("Add", [value], span);
            return list;
        }

        private object? ProjectSingleDatabaseRow(IReadOnlyList<DatabaseRow> rows, string target,
            Dictionary<string, string>? map, SourceSpan span)
        {
            if (rows.Count != 1)
                throw new BasicException(span, $"Expected exactly one database row, but received {rows.Count}.");
            DatabaseRowShape shape = default;
            return ProjectDatabaseRow(rows[0], target, map, span, ref shape, repeated: false);
        }

        private object? ProjectDatabaseRow(DatabaseRow row, string target, Dictionary<string, string>? map, SourceSpan span,
            ref DatabaseRowShape shape, bool repeated)
        {
            // A successful row established the shape for this projection only.
            // Native result rows share an immutable column list. Other adapters
            // may return distinct lists and must pass the same validation again.
            bool knownShape = ReferenceEquals(shape.Columns, row.Columns);
            if (knownShape && shape.Record is { } recordShape)
            {
                // A successful row already resolved every field. Convert in
                // column order, then initialize the fresh cells in declaration
                // order (which is also their JSON and database write order).
                var pendingValues = recordShape.Pending;
                for (int i = 0; i < pendingValues.Length; i++)
                    pendingValues[i] = ConvertDatabaseValue(row, i, shape.Members![i].Type, span);
                var recordDeclaration = recordShape.Declaration;
                var projected = new BasicRecord(recordDeclaration.Name, recordDeclaration.Fields.Count);
                for (int i = 0; i < recordShape.ColumnAtField.Length; i++)
                {
                    var field = recordDeclaration.Fields[i];
                    projected.Fields.Add(field.Name, new Cell(field.TypeName, pendingValues[recordShape.ColumnAtField[i]]));
                }
                return projected;
            }
            if (knownShape && shape.Class is { ColumnAtSlot: { } columnAtSlot } classShape && CanRunNativeBlock)
            {
                // Only verified implicit root constructors with every storage
                // slot projected directly can bypass default field creation.
                for (int i = 0; i < classShape.Pending.Length; i++)
                    classShape.Pending[i] = ConvertDatabaseValue(row, i, shape.Members![i].Type, span);
                EnterRoutine(span);
                try { return new ObjectInstance(classShape.Layout, classShape.Pending, columnAtSlot); }
                finally { routineDepth--; }
            }
            if (!knownShape && row.Columns.Distinct(StringComparer.OrdinalIgnoreCase).Count() != row.Columns.Count)
                throw new BasicException(span, "Database result has duplicate column names. Use distinct column aliases.");
            if (target == DatabaseBindings.RowType)
            {
                if (map is not null)
                    throw new BasicException(span, "A row dictionary cannot use a column-to-member mapping.");
                var dictionary = new BasicDictionary("String", DatabaseBindings.ValueType);
                for (int i = 0; i < row.Columns.Count; i++)
                    dictionary.Set(row.Columns[i], row.Values[i], span);
                if (!knownShape) shape = new DatabaseRowShape(row.Columns, null);
                return dictionary;
            }
            if (DatabaseBindings.IsScalarType(target, enums.ContainsKey))
            {
                if (map is not null || row.Columns.Count != 1)
                    throw new BasicException(span, "A scalar database projection requires exactly one column and no mapping.");
                var scalar = ConvertDatabaseValue(row, 0, target, span);
                if (!knownShape) shape = new DatabaseRowShape(row.Columns, null);
                return scalar;
            }

            if (!knownShape && map is not null && map.Keys.Any(column => !row.Columns.Contains(column, StringComparer.OrdinalIgnoreCase)))
                throw new BasicException(span, "Database mapping refers to a column missing from the result.");
            var members = knownShape ? shape.Members! : new (string Name, string Type)[row.Columns.Count];
            var assigned = knownShape ? null : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string MemberName(string column)
            {
                string member = map?.GetValueOrDefault(column) ?? column;
                if (!assigned!.Add(member))
                    throw new BasicException(span, $"Multiple database columns refer to member '{member}'.");
                return member;
            }
            if (records.TryGetValue(target, out var declaration))
            {
                var record = CreateRecord(declaration);
                for (int i = 0; i < row.Columns.Count; i++)
                {
                    var name = knownShape ? members[i].Name : MemberName(row.Columns[i]);
                    if (!record.Fields.TryGetValue(name, out var field))
                        throw new BasicException(span, $"Database column '{row.Columns[i]}' has no matching member '{name}' in '{target}'.");
                    if (!knownShape) members[i] = (name, CanonicalTypeName(field.TypeName));
                    field.Assign(ConvertDatabaseValue(row, i, members[i].Type, span));
                }
                if (!knownShape)
                {
                    // Partial projections still initialize every default value,
                    // including independent nested records. The full projection
                    // has assigned every field of this otherwise unexposed row.
                    RecordProjectionShape? recordProjection = null;
                    if (repeated && members.Length == declaration.Fields.Count)
                    {
                        var columns = members.Select((member, index) => (member.Name, index))
                            .ToDictionary(entry => entry.Name, entry => entry.index, StringComparer.OrdinalIgnoreCase);
                        recordProjection = new RecordProjectionShape(declaration,
                            declaration.Fields.Select(field => columns[field.Name]).ToArray(), new object?[members.Length]);
                    }
                    shape = new DatabaseRowShape(row.Columns, members, Record: recordProjection);
                }
                return record;
            }
            Dictionary<string, MemberDecl>? writable = null;
            bool implicitRoot = knownShape && shape.Class!.ImplicitRootConstructor;
            if (!knownShape)
            {
                var type = classes[target];
                var constructor = FindConstructor(type);
                if (type.IsAbstract || constructor is not null && (constructor.Access != Access.Public || constructor.Parameters.Count != 0))
                    throw new BasicException(span, $"Database projection requires a concrete class '{target}' with a public parameterless constructor.");
                implicitRoot = constructor is null && type.BaseTypeName is null && !type.IsNativeApi;
                writable = JsonPublicMembers(type).Where(member => member is not PropertyDecl { IsReadOnly: true })
                    .ToDictionary(member => member.Name, StringComparer.OrdinalIgnoreCase);
            }
            var pending = knownShape ? shape.Class!.Pending : new object?[row.Columns.Count];
            for (int i = 0; i < row.Columns.Count; i++)
            {
                if (!knownShape)
                {
                    string name = MemberName(row.Columns[i]);
                    if (!writable!.TryGetValue(name, out var member))
                        throw new BasicException(span, $"Database column '{row.Columns[i]}' has no matching writable public member '{name}' in '{target}'.");
                    string memberType = member is FieldDecl field ? field.TypeName : ((PropertyDecl)member).TypeName;
                    members[i] = (member.Name, CanonicalTypeName(memberType));
                }
                // Resolve and convert each column in order. In particular, a
                // conversion fault precedes this row's constructor and setters.
                pending[i] = ConvertDatabaseValue(row, i, members[i].Type, span);
            }
            // The VM's verified implicit root constructor path retains the
            // routine-depth guard and falls back for debugger/cancellation.
            var instance = (ObjectInstance)(implicitRoot ? CreateInstanceVm(target, [], span) : CreateInstance(target, [], span));
            bool knownLayout = knownShape && ReferenceEquals(shape.Class!.Layout, instance.Layout);
            var bindings = knownLayout ? shape.Class!.Bindings : new BoundMember[pending.Length];
            var scope = knownLayout ? null : new Scope();
            for (int i = 0; i < pending.Length; i++)
            {
                // Resolve the member only at the original assignment point,
                // after construction and in column order. Cache it only for
                // a subsequent row with the same concrete layout.
                var bound = knownLayout ? bindings[i] : ResolveMember(instance, members[i].Name, false, scope!, span);
                if (!knownLayout) bindings[i] = bound;
                if (bound.StorageSlot >= 0 && bound.Declaration is not PropertyDecl { Setter: not null })
                    instance.AssignFieldVm(bound.StorageSlot, VmValue.FromObject(pending[i]));
                else
                    Store(ObjectMemberAddress(instance, bound, span), pending[i]);
            }
            if (!knownLayout)
            {
                // The first row confirmed member resolution and assignment in
                // the ordinary order. A complete, direct-storage projection
                // needs no default cells if there is no constructor code.
                int[]? columnsBySlot = null;
                if (repeated && implicitRoot && bindings.Length == instance.Layout.Storage.Length &&
                    bindings.All(bound => bound.StorageSlot >= 0 && bound.Declaration is not PropertyDecl { Setter: not null }) &&
                    bindings.Select(bound => bound.StorageSlot).Distinct().Count() == bindings.Length)
                {
                    columnsBySlot = new int[bindings.Length];
                    for (int i = 0; i < bindings.Length; i++)
                        columnsBySlot[bindings[i].StorageSlot] = i;
                }
                shape = new DatabaseRowShape(row.Columns, members,
                    new ClassProjectionShape(instance.Layout, bindings, pending, implicitRoot, columnsBySlot));
            }
            return instance;
        }

        private object? ConvertDatabaseValue(DatabaseRow row, int column, string target, SourceSpan span) =>
            target == DatabaseBindings.ValueType ? row.Values[column] : ConvertRawDatabaseValue(row.ReadScalar(column), target, span);

        private object? ConvertDatabaseValue(DatabaseValue value, string target, SourceSpan span) =>
            target == DatabaseBindings.ValueType ? value : ConvertRawDatabaseValue(value.Value, target, span);

        private object? ConvertRawDatabaseValue(object? raw, string target, SourceSpan span)
        {
            if (raw is null && target is "String?" or "Integer?" or "Integer[]")
                return null;
            switch (target, raw)
            {
                case ("Integer" or "Integer?", long integer): return integer;
                case ("Double", double number): return number;
                case ("Double", long integer) when ExactlyRepresentableAsDouble(integer): return (double)integer;
                case ("String" or "String?", string text): return text;
                case ("Boolean", bool boolean): return boolean;
                case ("Boolean", long integer) when integer is 0 or 1: return integer == 1;
                case ("DateTime", DateTimeOffset date): return date;
                case ("DateTime", string text) when DateTimeOffset.TryParseExact(text, "O", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var date): return date;
                case ("Duration", TimeSpan duration): return duration;
                case ("Duration", string text) when TimeSpan.TryParseExact(text, "c", CultureInfo.InvariantCulture, out var duration): return duration;
                case ("Integer[]", byte[] bytes):
                    return BasicArray.FromValues("Integer", bytes.Select(number => (object?)(long)number).ToArray(), span);
                default:
                    if (raw is long enumNumber && enums.TryGetValue(target, out var enumeration) &&
                        enumeration.Members.FirstOrDefault(member => member.Value == enumNumber) is { } defined)
                        return EnumValue(enumeration, defined);
                    throw new BasicException(span, $"Cannot convert database value of kind '{DatabaseValue.KindOf(raw)}' to '{target}'.");
            }
        }

        private static bool ExactlyRepresentableAsDouble(long value)
        {
            try { return checked((long)(double)value) == value; }
            catch (OverflowException) { return false; }
        }
    }
}
