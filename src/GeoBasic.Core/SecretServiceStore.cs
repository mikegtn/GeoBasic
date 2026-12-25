using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace GeoBasic.Core;

/// <summary>The Secret Service of a Linux desktop, such as GNOME Keyring or KWallet, through libsecret.</summary>
[SupportedOSPlatform("linux")]
internal sealed class SecretServiceStore : ICredentialStore
{
    private const string Secret = "libsecret-1.so.0";
    private const string GLib = "libglib-2.0.so.0";
    private const string GObject = "libgobject-2.0.so.0";
    private const string Gio = "libgio-2.0.so.0";
    private const string Advice = "Unlock it by signing in to the desktop, or use an environment variable instead.";

    // SecretSchema: name, flags, 32 attributes of name and type, and reserved space.
    private const int SchemaSize = 8 + 8 + 32 * 16 + 8 + 7 * 8;
    private const int SchemaFlagsOffset = 8;
    private const int SchemaAttributesOffset = 16;

    // GNOME Keyring cannot match the schema's name while it is locked, so a search that includes the name
    // reports a locked entry as missing. The attribute's own name is distinctive enough without it.
    private const int DoNotMatchSchemaName = 2;
    private const string NameAttribute = "geobasic-credential";

    // The schema holds only fixed names, and lives as long as the process.
    private static readonly Lazy<nint> Schema = new(CreateSchema);

    public string Description => "the Linux Secret Service";

    public string? Read(string name, CancellationToken cancellation) => WithEntry(name, cancellation, (attributes, cancel) =>
    {
        nint found = secret_password_lookupv_sync(Schema.Value, attributes, cancel, out nint error);
        Check(error, cancellation);
        if (found == 0)
        {
            RequireAbsent(attributes, cancel, cancellation);
            return null;
        }
        try { return Marshal.PtrToStringUTF8(found); }
        finally { secret_password_free(found); }
    });

    public void Save(string name, string secret, CancellationToken cancellation) => WithEntry(name, cancellation, (attributes, cancel) =>
    {
        nint label = Marshal.StringToCoTaskMemUTF8("GeoBasic: " + name);
        nint value = Marshal.StringToCoTaskMemUTF8(secret);
        try
        {
            // A null collection means the user's default one.
            int saved = secret_password_storev_sync(Schema.Value, attributes, 0, label, value, cancel, out nint error);
            Check(error, cancellation);
            return saved != 0 ? true : throw Locked();
        }
        finally
        {
            Marshal.FreeCoTaskMem(label);
            Marshal.ZeroFreeCoTaskMemUTF8(value);
        }
    });

    public bool Remove(string name, CancellationToken cancellation) => WithEntry(name, cancellation, (attributes, cancel) =>
    {
        int removed = secret_password_clearv_sync(Schema.Value, attributes, cancel, out nint error);
        Check(error, cancellation);
        if (removed == 0) RequireAbsent(attributes, cancel, cancellation);
        return removed != 0;
    });

    /// <summary>
    /// A locked store answers a lookup as if the entry did not exist. A search still finds a locked entry,
    /// so it separates "nothing saved" from "cannot read what is saved".
    /// </summary>
    private static void RequireAbsent(nint attributes, nint cancel, CancellationToken cancellation)
    {
        nint entries = secret_password_searchv_sync(Schema.Value, attributes, 0, cancel, out nint error);
        Check(error, cancellation);
        if (entries == 0) return;
        g_list_free_full(entries, NativeLibrary.GetExport(NativeLibrary.Load(GObject), "g_object_unref"));
        throw Locked();
    }

    private static CredentialStoreException Locked() => new($"The Linux Secret Service is locked. {Advice}");

    private static T WithEntry<T>(string name, CancellationToken cancellation, Func<nint, nint, T> action)
    {
        cancellation.ThrowIfCancellationRequested();
        nint key = 0, value = 0, attributes = 0, cancel = 0;
        try
        {
            nint glib = NativeLibrary.Load(GLib);
            attributes = g_hash_table_new(NativeLibrary.GetExport(glib, "g_str_hash"), NativeLibrary.GetExport(glib, "g_str_equal"));
            key = Marshal.StringToCoTaskMemUTF8(NameAttribute);
            // Windows ignores the case of a name, so this store does too.
            value = Marshal.StringToCoTaskMemUTF8(name.ToLowerInvariant());
            g_hash_table_insert(attributes, key, value);

            // The desktop may ask the user to unlock the store, which can take any length of time.
            nint cancellable = cancel = g_cancellable_new();
            using var registration = cancellation.Register(() => g_cancellable_cancel(cancellable));
            return action(attributes, cancel);
        }
        catch (DllNotFoundException)
        {
            throw new CredentialStoreException("This computer has no credential store that GeoBasic can use. " +
                "Install libsecret and a Secret Service such as GNOME Keyring, or use an environment variable instead.");
        }
        finally
        {
            if (attributes != 0) g_hash_table_unref(attributes);
            if (cancel != 0) g_object_unref(cancel);
            Marshal.FreeCoTaskMem(key);
            Marshal.FreeCoTaskMem(value);
        }
    }

    private static void Check(nint error, CancellationToken cancellation)
    {
        if (error == 0) return;
        // GError: domain and code, then the message.
        string message = Marshal.PtrToStringUTF8(Marshal.ReadIntPtr(error, 8)) ?? "Unknown error";
        g_error_free(error);
        cancellation.ThrowIfCancellationRequested();
        throw new CredentialStoreException($"The Linux Secret Service isn't available ({message.TrimEnd('.', ' ')}). {Advice}");
    }

    private static nint CreateSchema()
    {
        nint schema = Marshal.AllocHGlobal(SchemaSize);
        for (int offset = 0; offset < SchemaSize; offset += 8) Marshal.WriteInt64(schema, offset, 0);
        Marshal.WriteIntPtr(schema, Marshal.StringToCoTaskMemUTF8("uk.geoshade.GeoBasic"));
        Marshal.WriteInt32(schema, SchemaFlagsOffset, DoNotMatchSchemaName);
        Marshal.WriteIntPtr(schema, SchemaAttributesOffset, Marshal.StringToCoTaskMemUTF8(NameAttribute));
        return schema;
    }

    [DllImport(Secret)] private static extern nint secret_password_lookupv_sync(nint schema, nint attributes, nint cancel, out nint error);
    [DllImport(Secret)] private static extern int secret_password_storev_sync(nint schema, nint attributes, nint collection, nint label, nint password, nint cancel, out nint error);
    [DllImport(Secret)] private static extern int secret_password_clearv_sync(nint schema, nint attributes, nint cancel, out nint error);
    [DllImport(Secret)] private static extern nint secret_password_searchv_sync(nint schema, nint attributes, int flags, nint cancel, out nint error);
    [DllImport(Secret)] private static extern void secret_password_free(nint password);
    [DllImport(GLib)] private static extern nint g_hash_table_new(nint hash, nint equal);
    [DllImport(GLib)] private static extern int g_hash_table_insert(nint table, nint key, nint value);
    [DllImport(GLib)] private static extern void g_hash_table_unref(nint table);
    [DllImport(GLib)] private static extern void g_list_free_full(nint list, nint free);
    [DllImport(GLib)] private static extern void g_error_free(nint error);
    [DllImport(GObject)] private static extern void g_object_unref(nint value);
    [DllImport(Gio)] private static extern nint g_cancellable_new();
    [DllImport(Gio)] private static extern void g_cancellable_cancel(nint cancel);
}
