using System.Globalization;

namespace GeoBasic.Core;

internal sealed partial class BasicUiElement
{
    private sealed class FormField(BasicUiElement control, string output, DatabaseColumn column, bool enabled)
    {
        internal BasicUiElement Control { get; } = control;
        internal string Output { get; } = output;
        internal DatabaseColumn Column { get; } = column;
        internal bool InitiallyEnabled { get; } = enabled;
        internal bool Writable { get; set; }
        internal object? Baseline { get; set; }

        internal object Current => Control.Kind == "CheckBox" ? Control.isChecked : Control.text;
        internal bool Changed => Writable && !Equals(Current, Baseline);
    }

    private sealed class RecordFormBinding(BasicUiElement master, QueryBinding binding, FormField[] fields)
    {
        internal BasicUiElement Master { get; } = master;
        internal QueryBinding Binding { get; } = binding;
        internal object Token { get; } = binding.RecordToken;
        internal FormField[] Fields { get; } = fields;
        internal DatabaseRow? Original { get; set; }
        internal DatabaseUiRecordProposal? Insertion { get; set; }
        internal string Mode => Insertion is not null ? "Insert" : Original is not null ? "Edit" : "Empty";
        internal bool Dirty => Insertion is not null || Fields.Any(control => control.Changed);
    }

    private RecordFormBinding? recordForm;
    private bool IsFormDirty => recordForm?.Dirty == true;
    private string FormMode => recordForm?.Mode ?? "Empty";

    internal void BindForm(BasicUiElement master, IReadOnlyDictionary<string, string> fields,
        IUiBindingContext context, SourceSpan span)
    {
        BasicUiWindow? owner;
        lock (TreeGate)
        {
            if (!IsLayoutContainer || master.Kind != "DataGrid" || master.queryBinding is not { Editing: not null } binding)
                throw new BasicException(span, "BindForm requires a layout container and an editable DataGrid.");
            if (!ReferenceEquals(TreeRoot(), master.TreeRoot()))
                throw new BasicException(span, "The form and DataGrid must belong to the same UI tree.");
            if (fields.Count == 0) throw new BasicException(span, "BindForm requires at least one field mapping.");
            var mappings = new List<FormField>();
            var outputs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var controls = new HashSet<BasicUiElement>();
            foreach (var (name, output) in fields)
            {
                var control = Find(name);
                if (control is null || ReferenceEquals(control, this) || control.Kind is not ("TextBox" or "CheckBox" or "Label"))
                    throw new BasicException(span, $"Form field '{name}' must name a TextBox, CheckBox or Label in the form.");
                if (!controls.Add(control) || !outputs.Add(output))
                    throw new BasicException(span, "Form controls and projected output names must be distinct.");
                if (TreeRoot().Descendants().Any(element => !ReferenceEquals(element, this) &&
                    element.recordForm?.Fields.Any(field => ReferenceEquals(field.Control, control)) == true))
                    throw new BasicException(span, $"Form control '{name}' is already bound to another database form.");
                var column = binding.Editing.ColumnForOutput(output, span);
                if (control.Kind == "CheckBox" && (column.Type != "Boolean" || column.Nullable))
                    throw new BasicException(span, "A database form CheckBox requires a non-nullable Boolean column. Use a TextBox for nullable values.");
                bool enabled = recordForm?.Fields.FirstOrDefault(field => ReferenceEquals(field.Control, control))?.InitiallyEnabled ?? control.enabled;
                mappings.Add(new FormField(control, output, column, enabled));
            }
            RestoreFormControls();
            foreach (var field in mappings)
            {
                field.Control.bindings.Remove(field.Control.Kind == "CheckBox" ? "Checked" : "Text");
                field.Control.bindings.Remove("Enabled");
            }
            recordForm = new RecordFormBinding(master, binding, mappings.ToArray());
            LoadRecordForm(recordForm, span, forceGeneration: true);
            owner = Owner;
        }
        owner?.PushSnapshot(span);
    }

    internal void ReloadForm(SourceSpan span)
    {
        BasicUiWindow? owner;
        lock (TreeGate)
        {
            if (recordForm is null) throw new BasicException(span, "The container does not have a database form binding.");
            LoadRecordForm(recordForm, span, forceGeneration: true);
            owner = Owner;
        }
        owner?.PushSnapshot(span);
    }

    internal void BeginInsert(BasicUiEvent item, SourceSpan span)
    {
        BasicUiWindow? owner;
        lock (TreeGate)
        {
            var form = recordForm ?? throw new BasicException(span, "The container does not have a database form binding.");
            CheckFormBinding(form, span);
            var proposal = form.Master.CheckRecordProposal(item, DatabaseRecordAction.Insert, span);
            form.Original = null;
            form.Insertion = proposal;
            foreach (var field in form.Fields)
            {
                bool fixedValue = proposal.FixedValues.TryGetValue(field.Output, out var relationshipValue);
                var value = fixedValue ? relationshipValue : field.Column.DefaultValue;
                bool writable = field.Control.Kind != "Label" && !fixedValue &&
                    form.Binding.Editing!.IsInsertableOutput(field.Output);
                SetFormField(field, value, writable, newGeneration: true);
            }
            owner = Owner;
        }
        owner?.PushSnapshot(span);
    }

    internal bool CommitForm(IUiBindingContext context, SourceSpan span)
    {
        RecordFormBinding form;
        DatabaseRow? original;
        DatabaseUiRecordProposal? insertion;
        var values = new Dictionary<string, DatabaseValue>(StringComparer.OrdinalIgnoreCase);
        lock (TreeGate)
        {
            form = recordForm ?? throw new BasicException(span, "The container does not have a database form binding.");
            CheckFormBinding(form, span);
            original = form.Original;
            insertion = form.Insertion;
            if (original is null && insertion is null)
                throw new BasicException(span, "Select a database record or begin an insert before saving the form.");
            foreach (var field in form.Fields)
            {
                if (!field.Writable || !field.InitiallyEnabled) continue;
                if (insertion is null && !field.Changed) continue;
                // Unmodified optional insert fields use the database default,
                // or SQL NULL when the column is nullable and has no default.
                if (insertion is not null && !field.Changed && (field.Column.HasDefault || field.Column.Nullable)) continue;
                var value = field.Control.Kind == "CheckBox"
                    ? new DatabaseValue(field.Control.isChecked)
                    : form.Binding.Editing!.ParseOutputValue(field.Output, field.Control.text, span);
                values.Add(field.Output, value);
            }
            if (insertion is null && values.Count == 0) return false;
        }

        // The form is only a draft. Do not change field values or its original
        // row upon a save, which may still be part of an uncommitted transaction.
        // ReloadForm after a window refresh accepts committed data and releases
        // the draft. A rollback leaves the original available for a retry.
        if (insertion is not null)
            return context.CommitDatabaseUiRecord(form.Binding.Database, form.Binding.Connection!, form.Binding.Editing!,
                null, DatabaseRecordAction.Insert, MergeInsertValues(values, insertion, form.Binding.Editing!, span), span);
        return context.CommitDatabaseUiRecord(form.Binding.Database, form.Binding.Connection!, form.Binding.Editing!,
            original, DatabaseRecordAction.Update, values, span);
    }

    private void CheckFormBinding(RecordFormBinding form, SourceSpan span)
    {
        if (!FormBindingAttached(form))
            throw new BasicException(span, "The database form's Grid binding or fields changed. Bind the form again.");
    }

    private bool FormBindingAttached(RecordFormBinding form) =>
        ReferenceEquals(TreeRoot(), form.Master.TreeRoot()) && ReferenceEquals(form.Master.queryBinding, form.Binding) &&
        ReferenceEquals(form.Binding.RecordToken, form.Token) &&
        form.Fields.All(field => Descendants().Contains(field.Control));

    private bool RefreshRecordForms(SourceSpan span)
    {
        lock (TreeGate)
        {
            bool changed = false;
            foreach (var element in Descendants())
                if (element.recordForm is { Dirty: false } form)
                    changed |= element.LoadRecordForm(form, span);
            return changed;
        }
    }

    internal bool RefreshForms(SourceSpan span) => RefreshRecordForms(span);

    private bool LoadRecordForm(RecordFormBinding form, SourceSpan span, bool forceGeneration = false)
    {
        DatabaseRow? original = null;
        if (FormBindingAttached(form) && form.Master.selectedIndex >= 0 &&
            form.Master.selectedIndex < form.Binding.RawRows.Count)
            original = form.Binding.RawRows[form.Master.selectedIndex];
        bool newGeneration = forceGeneration || form.Insertion is not null ||
            (original is null ? form.Original is not null : form.Original is null || !SameRow(form.Original, original));
        form.Original = original;
        form.Insertion = null;
        bool changed = false;
        foreach (var field in form.Fields)
        {
            if (!Descendants().Contains(field.Control)) continue;
            var value = original is null ? null : form.Binding.Editing!.ReadOutputValue(original, field.Output, span);
            bool writable = original is not null && field.Control.Kind != "Label" &&
                form.Binding.Editing!.IsEditableOutput(field.Output) && !IsRelationshipField(form.Binding, field.Output);
            changed |= SetFormField(field, value, writable, newGeneration);
        }
        return changed;
    }

    private static bool SetFormField(FormField field, DatabaseValue? value, bool writable, bool newGeneration)
    {
        var control = field.Control;
        bool enabled = field.InitiallyEnabled && (control.Kind == "Label" || writable);
        bool changed = control.enabled != enabled;
        control.enabled = enabled;
        if (control.Kind == "CheckBox")
        {
            bool check = value?.Value is true;
            changed |= control.isChecked != check;
            control.isChecked = check;
        }
        else
        {
            string text = DisplayFormValue(value);
            changed |= control.text != text;
            control.text = text;
        }
        field.Writable = writable && field.InitiallyEnabled;
        field.Baseline = field.Current;
        if (newGeneration)
        {
            control.gridRevision++;
            changed = true;
        }
        return changed;
    }

    private static string DisplayFormValue(DatabaseValue? value) => value?.Value switch
    {
        null => string.Empty,
        byte[] bytes => "0x" + Convert.ToHexString(bytes),
        DateTimeOffset date => date.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
        TimeSpan duration => duration.ToString("c", CultureInfo.InvariantCulture),
        double number => number.ToString("R", CultureInfo.InvariantCulture),
        long number => number.ToString(CultureInfo.InvariantCulture),
        bool boolean => boolean.ToString(),
        string text => text,
        _ => throw new InvalidOperationException("Unsupported database value in a form.")
    };

    private void RestoreFormControls()
    {
        if (recordForm is not { } form) return;
        foreach (var field in form.Fields)
            if (Descendants().Contains(field.Control))
            {
                field.Control.enabled = field.InitiallyEnabled;
                field.Control.gridRevision++;
            }
        recordForm = null;
    }

    private FormField? BoundFormField() => TreeRoot().Descendants()
        .SelectMany(element => element.recordForm?.Fields ?? [])
        .FirstOrDefault(field => ReferenceEquals(field.Control, this));

    internal bool AcceptFieldInput(long? revision, SourceSpan span)
    {
        lock (TreeGate)
        {
            var field = BoundFormField();
            if (field is not null && !revision.HasValue)
                throw new BasicException(span, "A bound database form input event must include its snapshot revision.");
            if (revision.HasValue && revision.Value != gridRevision) return false;
            return field is null || field.Writable && enabled && visible;
        }
    }
}
