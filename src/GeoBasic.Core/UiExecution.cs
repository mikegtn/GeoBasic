namespace GeoBasic.Core;

public static partial class Interpreter
{
    internal sealed partial class Execution : IUiBindingContext
    {
        private object CreateUiInstance(string typeName, object?[] arguments, SourceSpan span)
        {
            if (InTransaction)
                RejectTransactionEffect("creating " + typeName, span);
            if (UiBindings.CanonicalType(typeName) == UiBindings.CanvasType)
#if GEOBASIC_BROWSER
                throw BrowserHost.Unavailable(span);
#else
                return nativeLifetime.Track(new BasicUiCanvas((long)arguments[0]!, (long)arguments[1]!, span));
#endif
            string first = (string)arguments[0]!;
            string? second = arguments.Length > 1 ? (string)arguments[1]! : null;
            return UiBindings.CanonicalType(typeName) switch
            {
                UiBindings.WindowType => nativeLifetime.Track(new BasicUiWindow(first, second ?? "Native", span)),
                UiBindings.ElementType => new BasicUiElement(first, second ?? string.Empty, span),
                _ => throw new BasicException(span, $"Cannot create a '{typeName}' directly.")
            };
        }

        private object? CallUiWindowMethod(BasicUiWindow window, string name, object?[] arguments, SourceSpan span)
        {
            CheckAsyncCancellation();
            if (InTransaction && !name.Equals("Find", StringComparison.OrdinalIgnoreCase))
                RejectTransactionEffect("UIWindow." + name, span);
            switch (name.ToUpperInvariant())
            {
                case "ADD": window.Root.Add((BasicUiElement?)arguments[0], span); return null;
                case "FIND": return window.Root.Find((string)arguments[0]!);
                case "LOADXML": window.LoadXml((string)arguments[0]!, span); return null;
                case "SHOW": window.Show(this, span); return null;
                case "CLOSE": window.Close(span); return null;
                case "REFRESH": window.Refresh(this, span); return null;
#if GEOBASIC_BROWSER
                case "NEXTEVENT":
                    return window.PollBrowserEvent(UiEventTimeout(arguments, span), ActiveCancellation, this, span);
                default: throw BrowserHost.Unavailable(span);
#else
                case "LOADFILE": window.LoadFile((string)arguments[0]!, span); return null;
                case "SHOWTOOLTIP": window.ShowTooltip((BasicUiEvent?)arguments[0], (string)arguments[1]!, span); return null;
                case "SHOWDIALOG":
                    string kind = ((string)arguments[0]!).ToUpperInvariant();
                    if (kind is "PASSWORD" or "SECRET" or "MFA")
                    {
                        bool mfa = kind == "MFA";
                        return window.ShowSecret((string)arguments[1]!, arguments.Length > 2 ? (string)arguments[2]! : "",
                            arguments.Length > 3 ? (string)arguments[3]! : mfa ? "######" : "",
                            arguments.Length > 4 ? (bool)arguments[4]! : mfa,
                            arguments.Length > 5 ? (bool)arguments[5]! : !mfa, ActiveCancellation, span) ?? "";
                    }
                    if (arguments.Length > 3) throw new BasicException(span, "Mask and cell options are only available for secret dialogs.");
                    return window.ShowDialog((string)arguments[0]!, (string)arguments[1]!,
                        arguments.Length == 3 ? (string)arguments[2]! : string.Empty, ActiveCancellation, span);
                case "SHOWSECRET":
                    return window.ShowSecret((string)arguments[0]!, (string)arguments[1]!,
                        arguments.Length > 2 ? (string)arguments[2]! : "",
                        arguments.Length > 3 && (bool)arguments[3]!, arguments.Length <= 4 || (bool)arguments[4]!, ActiveCancellation, span);
                case "NEXTEVENT":
                    return window.NextEvent(UiEventTimeout(arguments, span), ActiveCancellation, this, span, () =>
                    {
                        CheckDebugWait();
                        bool ready = !dispatchingAsync && pendingAsync.Any(work => work.IsReady);
                        AsyncStatementBoundary();
                        if (ready) window.Refresh(this, span, skipBusyQueries: true);
                    });
                default: throw new BasicException(span, $"UIWindow has no method '{name}'.");
#endif
            }
        }

#if !GEOBASIC_BROWSER
        private object? CallUiCanvasMethod(BasicUiCanvas canvas, string name, object?[] arguments, SourceSpan span)
        {
            CheckAsyncCancellation();
            if (InTransaction && !name.Equals("GetPixel", StringComparison.OrdinalIgnoreCase))
                RejectTransactionEffect("UICanvas." + name, span);
            var result = canvas.CallMethod(name, arguments, span);
            if (result is BasicUiCanvas clone) nativeLifetime.Track(clone);
            CheckAsyncCancellation();
            return result;
        }

#endif
        private object? CallUiElementMethod(BasicUiElement element, string name, object?[] arguments, SourceSpan span)
        {
            CheckAsyncCancellation();
            string member = name.ToUpperInvariant();
            if (InTransaction && member is not ("FIND" or "PROPOSEEDIT" or "COMMITEDIT" or "PROPOSEINSERT" or
                "PROPOSEDELETE" or "INSERTRECORD" or "DELETERECORD" or "COMMITFORM"))
                RejectTransactionEffect("UIElement." + name, span);
            switch (member)
            {
                case "ADD": element.Add((BasicUiElement?)arguments[0], span); return null;
                case "REMOVE": return element.Remove((BasicUiElement?)arguments[0], span);
                case "FIND": return element.Find((string)arguments[0]!);
                case "BIND": BindUiElement(element, arguments, span); return null;
                case "BINDROWS":
                    if (arguments[0] is not ObjectInstance rowsTarget)
                        throw new BasicException(span, "UI binding requires an existing class instance.");
                    element.BindRows(rowsTarget, (string)arguments[1]!, this, span);
                    return null;
                case "BINDITEMS":
                    if (arguments[0] is not ObjectInstance itemsTarget)
                        throw new BasicException(span, "UI binding requires an existing class instance.");
                    element.BindItems(itemsTarget, (string)arguments[1]!, (string)arguments[2]!, this, span);
                    return null;
                case "UNBIND": return element.Unbind((string)arguments[0]!, span);
#if GEOBASIC_BROWSER
                default: throw BrowserHost.Unavailable(span);
#else
                case "BINDQUERY":
                    if (arguments[0] is not BasicDatabase database || arguments[1] is not DatabaseQuery query)
                        throw new BasicException(span, "BindQuery requires an existing Database and DBQuery.");
                    element.BindQuery(database, query, UiQueryPollInterval(arguments, 2, span), this, span);
                    return null;
                case "BINDEDITABLEQUERY":
                    if (arguments[0] is not BasicDatabase editableDatabase || arguments[1] is not DatabaseQuery editableQuery ||
                        arguments[2] is not DatabaseTable schema)
                        throw new BasicException(span, "BindEditableQuery requires an existing Database, DBQuery and DBTable.");
                    var plan = new DatabaseUiEditBinding(editableQuery, schema, DatabaseColumns(arguments[3], span), span);
                    element.BindQuery(editableDatabase, editableQuery, UiQueryPollInterval(arguments, 4, span), this, span, plan);
                    return null;
                case "PROPOSEEDIT":
                    return element.ProposeEdit((long)arguments[0]!, (long)arguments[1]!, (string)arguments[2]!, span);
                case "COMMITEDIT":
                    if (arguments[0] is not BasicUiEvent edit || arguments.Length == 2 && arguments[1] is not DatabaseValue)
                        throw new BasicException(span, "CommitEdit requires a UIEvent and an optional existing DBValue.");
                    return element.CommitEdit(edit, arguments.Length == 2 ? (DatabaseValue)arguments[1]! : null, this, span);
                case "BINDDETAIL":
                    if (arguments[0] is not BasicUiElement parent)
                        throw new BasicException(span, "BindDetail requires an existing master UIElement.");
                    element.BindDetail(parent, DatabaseColumns(arguments[1], span).ToArray(),
                        DatabaseColumns(arguments[2], span).ToArray(), this, span);
                    return null;
                case "BINDFORM":
                    if (arguments[0] is not BasicUiElement grid)
                        throw new BasicException(span, "BindForm requires an existing editable DataGrid.");
                    element.BindForm(grid, ReadDatabaseMap(arguments, 1, span)!, this, span);
                    return null;
                case "RELOADFORM": element.ReloadForm(span); return null;
                case "BEGININSERT":
                    element.BeginInsert(RequireRecordEvent(arguments[0], span), span);
                    return null;
                case "COMMITFORM": return element.CommitForm(this, span);
                case "PROPOSEINSERT": return element.ProposeInsert(span);
                case "PROPOSEDELETE": return element.ProposeDelete((long)arguments[0]!, span);
                case "INSERTRECORD":
                    return element.InsertRecord(RequireRecordEvent(arguments[0], span), ReadDatabaseDictionary(arguments[1], span), this, span);
                case "DELETERECORD": return element.DeleteRecord(RequireRecordEvent(arguments[0], span), this, span);
                default: throw new BasicException(span, $"UIElement has no method '{name}'.");
#endif
            }
        }

#if !GEOBASIC_BROWSER
        private static BasicUiEvent RequireRecordEvent(object? value, SourceSpan span) => value as BasicUiEvent ??
            throw new BasicException(span, "A record operation requires an existing UIEvent proposal.");

#endif
        private static TimeSpan UiEventTimeout(object?[] arguments, SourceSpan span)
        {
            double seconds = arguments.Length == 0 ? DefaultWaitSeconds : arguments[0] switch
            {
                TimeSpan duration => duration.TotalSeconds,
                long number => number,
                double number => number,
                _ => double.NaN
            };
            if (!double.IsFinite(seconds) || seconds < 0 || seconds > int.MaxValue / 1000d)
                throw new BasicException(span, "UI event timeout must be a non-negative finite Duration or number of seconds within the supported range.");
            return TimeSpan.FromSeconds(seconds);
        }

#if !GEOBASIC_BROWSER
        private static TimeSpan UiQueryPollInterval(object?[] arguments, int index, SourceSpan span)
        {
            double seconds = arguments.Length == index ? 1d : arguments[index] switch
            {
                TimeSpan duration => duration.TotalSeconds,
                long number => number,
                double number => number,
                _ => double.NaN
            };
            if (!double.IsFinite(seconds) || seconds < 0 || seconds > int.MaxValue / 1000d)
                throw new BasicException(span, "BindQuery interval must be a non-negative finite Duration or number of seconds within the supported range.");
            return TimeSpan.FromSeconds(seconds);
        }

#endif
        private void BindUiElement(BasicUiElement element, object?[] arguments, SourceSpan span)
        {
            if (arguments[0] is not ObjectInstance target)
                throw new BasicException(span, "UI binding requires an existing class instance.");
            string member = (string)arguments[1]!;
            string property = arguments.Length > 2 && arguments[2] is string namedProperty ? namedProperty : "Text";
            bool twoWay = arguments.Length > 2 && arguments[^1] is bool flag && flag;
            var publicMember = PublicBindingMember(target, member, span);
            string memberType = CanonicalTypeName(publicMember.Declaration switch
            {
                FieldDecl field => field.TypeName,
                PropertyDecl declaration => declaration.TypeName,
                _ => throw new InvalidOperationException("Unresolved binding member.")
            });
            string? propertyType = BasicUiElement.PropertyType(property);
            if (propertyType is null) throw new BasicException(span, $"UI property '{property}' cannot be bound.");
            bool stringList = propertyType == "String[]" && memberType == GenericTypeNames.Format("List", ["String"]);
            if (memberType != propertyType && !stringList)
                throw new BasicException(span, $"UI property '{property}' requires a public member of type '{propertyType}', but '{member}' is '{memberType}'.");
            if (twoWay && publicMember.Declaration is PropertyDecl { IsReadOnly: true })
                throw new BasicException(span, $"Two-way binding requires a writable member; '{member}' is read-only.");
            element.Bind(property, target, publicMember.Declaration.Name, twoWay, this, span);
        }

        private static BoundMember PublicBindingMember(ObjectInstance instance, string name, SourceSpan span)
        {
            BoundMember bound;
            try { bound = instance.FindMember(name, null); }
            catch (InvalidOperationException)
            {
                throw new BasicException(span, $"'{instance.TypeName}' has no UI binding member '{name}'.");
            }
            if (bound.Declaration.Access != Access.Public || bound.Declaration is not (FieldDecl or PropertyDecl) ||
                bound.Declaration.VirtualKind == VirtualKind.Abstract)
                throw new BasicException(span, $"UI bindings require a public readable field or property; '{name}' is not one.");
            return bound;
        }

        object? IUiBindingContext.ReadBinding(object target, string member, SourceSpan span)
        {
            CheckAsyncCancellation();
            var instance = (ObjectInstance)target;
            PublicBindingMember(instance, member, span);
            return ReadMember(instance, member, false, new Scope(), span, span);
        }

        CsvTable IUiBindingContext.ReadRows(object target, string member, string[] columns, SourceSpan span)
        {
            CheckAsyncCancellation();
            var instance = (ObjectInstance)target;
            var bound = PublicBindingMember(instance, member, span);
            string type = CanonicalTypeName(bound.Declaration switch
            {
                FieldDecl field => field.TypeName,
                PropertyDecl property => property.TypeName,
                _ => throw new InvalidOperationException("Unresolved row binding member.")
            });
            string? elementType = type.EndsWith("[]", StringComparison.Ordinal) ? type[..^2] :
                GenericTypeNames.TryParse(type, out string definition, out var arguments) &&
                    definition.Equals("List", StringComparison.OrdinalIgnoreCase) ? arguments[0] : null;
            if (elementType is null || !(classes.ContainsKey(elementType) || records.ContainsKey(elementType) ||
                interfaces.ContainsKey(elementType)))
                throw new BasicException(span, "Collection binding requires an array or List of class, interface or record values.");
            if (columns.Any(string.IsNullOrWhiteSpace))
                throw new BasicException(span, "Collection binding requires non-empty public member names.");
            object? value = ReadMember(instance, member, false, new Scope(), span, span);
            IEnumerable<object?> rows = value switch
            {
                BasicArray array => array.Values,
                BasicList list => list.Values,
                null => [],
                _ => throw new BasicException(span, "Collection binding requires an array or List.")
            };
            return CsvTable.FromRows(columns.Length, rows.Select(row => columns.Select(column =>
            {
                object? cell;
                switch (row)
                {
                    case ObjectInstance item:
                        PublicBindingMember(item, column, span);
                        cell = ReadMember(item, column, false, new Scope(), span, span);
                        break;
                    case BasicRecord record when record.Fields.TryGetValue(column, out var field):
                        cell = field.Value; break;
                    case null: cell = null; break;
                    default: throw new BasicException(span, $"DataGrid row has no readable member '{column}'.");
                }
                string text = cell is null ? string.Empty : Format(cell);
                if (text.Contains('\0')) throw new BasicException(span, "DataGrid cells cannot contain NUL characters.");
                return text;
            }).ToArray()), span);
        }

#if !GEOBASIC_BROWSER
        UiQueryResult? IUiBindingContext.ReadQuery(BasicDatabase database, DatabaseQuery query, bool skipBusy, SourceSpan span,
            DatabaseUiEditBinding? editing, IDatabaseConnection? expectedConnection)
        {
            CheckAsyncCancellation();
            RejectTransactionEffect("UI database query binding", span);
            if (Monitor.IsEntered(database.Gate) || !Monitor.TryEnter(database.Gate))
            {
                if (skipBusy) return null;
                throw new BasicException(span, "The database connection is busy with another operation.");
            }

            try
            {
                var connection = database.Connection;
                if (expectedConnection is not null && !ReferenceEquals(connection, expectedConnection))
                    throw new BasicException(span, "The editable database connection changed. Bind the DataGrid again.");
                var state = ReadDatabaseState(connection);
                if (state == DatabaseTransactionState.Active && skipBusy)
                    return null;
                if (state != DatabaseTransactionState.Inactive)
                    throw new BasicException(span, "UI database query bindings require a connection without an active or unknown transaction.");
                if (editing is not null && expectedConnection is null)
                    editing.ValidateConnection(connection, span);

                var headings = query.OutputColumns;
                if (headings.Count == 0)
                    throw new BasicException(span, "BindQuery requires explicit projected columns with stable output names.");
                var rows = connection.Select(RequireDatabaseReadQuery(connection, query, span));
                CheckAsyncCancellation();
                editing?.ValidateRows(rows, span);
                var display = CsvTable.FromRows(headings.Count, rows.Select(row =>
                {
                    if (!row.Columns.SequenceEqual(headings, StringComparer.OrdinalIgnoreCase))
                        throw new BasicException(span, "Database query result columns do not match the UI binding projection.");
                    return row.Values.Select(value => value.Value switch
                    {
                        null => string.Empty,
                        byte[] bytes => "0x" + Convert.ToHexString(bytes),
                        object scalar => Format(scalar)
                    }).ToArray();
                }), span);
                return new UiQueryResult(connection, display, rows);
            }
            catch (Exception error) when (error is not BasicException and not OperationCanceledException)
            {
                throw new BasicException(span, $"Database query binding: {error.Message}");
            }
            finally { Monitor.Exit(database.Gate); }
        }

        bool IUiBindingContext.CommitDatabaseUiEdit(BasicDatabase database, IDatabaseConnection expectedConnection,
            DatabaseUiEdit edit, DatabaseValue? overrideValue, SourceSpan span) =>
            CommitDatabaseUiEdit(database, expectedConnection, edit, overrideValue, span);

        bool IUiBindingContext.CommitDatabaseUiRecord(BasicDatabase database, IDatabaseConnection expectedConnection,
            DatabaseUiEditBinding binding, DatabaseRow? originalRow, DatabaseRecordAction action,
            IReadOnlyDictionary<string, DatabaseValue> values, SourceSpan span) =>
            CommitDatabaseUiRecord(database, expectedConnection, binding, originalRow, action, values, span);

#endif
        void IUiBindingContext.WriteBinding(object target, string member, object? value, SourceSpan span)
        {
            CheckAsyncCancellation();
            var instance = (ObjectInstance)target;
            var bound = PublicBindingMember(instance, member, span);
            if (bound.Declaration is PropertyDecl { IsReadOnly: true })
                throw new BasicException(span, $"UI binding member '{member}' is read-only.");
            Store(MemberAddress(instance, member, false, new Scope(), span, span), value);
        }
    }
}
