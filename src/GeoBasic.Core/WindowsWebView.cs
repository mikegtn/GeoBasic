using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace GeoBasic.Core;

/// <summary>
/// A windowed Microsoft Edge WebView2 controller. All calls, including COM
/// completion callbacks, belong to the STA thread owning the parent HWND.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class WindowsWebView(nint parent, Action<Exception> reportFailure) : IDisposable
{
    private ICoreWebView2Controller? controller;
    private ICoreWebView2? webView;
    private Bounds bounds;
    private string? url, html;
    private bool started, disposed, visible;

    internal static void CheckRuntime()
    {
        try
        {
            int result = GetAvailableCoreWebView2BrowserVersionString(null, out nint version);
            try
            {
                if (result < 0 || version == 0)
                    throw new InvalidOperationException("The Microsoft Edge WebView2 Evergreen Runtime is required for Windows canvas web pages.");
            }
            finally { Marshal.FreeCoTaskMem(version); }
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            throw new InvalidOperationException("The Windows canvas web page requires a compatible WebView2Loader and Microsoft Edge WebView2 Evergreen Runtime.", error);
        }
    }

    internal void Navigate(string? nextUrl, string? nextHtml)
    {
        if (disposed) return;
        url = nextUrl;
        html = nextHtml;
        if (webView is not null) NavigateCurrentPage();
        else if (!started)
        {
            CheckRuntime();
            // The installed application directory may be read-only (e.g. MSIX).
            string dataFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "GeoBasic", "WebView2");
            Directory.CreateDirectory(dataFolder);
            Check(CreateCoreWebView2EnvironmentWithOptions(null, dataFolder, 0, new EnvironmentCompleted(this)));
            started = true;
        }
    }

    internal void Resize(int left, int top, int right, int bottom)
    {
        bounds = new Bounds(left, top, right, bottom);
        if (controller is not null) Check(controller.SetBounds(bounds));
    }

    internal void SetVisible(bool show)
    {
        visible = show;
        if (controller is not null) Check(controller.SetVisible(show ? 1 : 0));
    }

    internal void NotifyPositionChanged()
    {
        if (controller is not null) Check(controller.NotifyParentWindowPositionChanged());
    }

    internal void Focus()
    {
        if (controller is not null) Check(controller.MoveFocus(0)); // PROGRAMMATIC
    }

    private int OnEnvironment(int result, ICoreWebView2Environment? environment)
    {
        try
        {
            if (disposed) return 0;
            Check(result);
            if (environment is null) throw new InvalidOperationException("WebView2 did not return an environment.");
            Check(environment.CreateCoreWebView2Controller(parent, new ControllerCompleted(this)));
        }
        catch (Exception error) { Fail(error); }
        finally { Release(environment); }
        return 0;
    }

    private int OnController(int result, ICoreWebView2Controller? completed)
    {
        bool retained = false;
        try
        {
            if (disposed)
            {
                // The canvas was restored or destroyed before this callback arrived.
                if (completed is not null) completed.Close();
                return 0;
            }
            Check(result);
            controller = completed ?? throw new InvalidOperationException("WebView2 did not return a controller.");
            retained = true;
            Check(controller.GetCoreWebView2(out webView));
            Check(controller.SetBounds(bounds));
            Check(controller.SetVisible(visible ? 1 : 0));
            NavigateCurrentPage();
        }
        catch (Exception error) { Fail(error); }
        finally
        {
            if (!retained) Release(completed);
        }
        return 0;
    }

    private void NavigateCurrentPage()
    {
        if (webView is null) return;
        Check(url is not null ? webView.Navigate(url) : webView.NavigateToString(html ?? string.Empty));
    }

    private void Fail(Exception error)
    {
        if (disposed) return;
        Dispose();
        reportFailure(new InvalidOperationException("The Windows canvas could not initialise or navigate WebView2.", error));
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        var page = webView;
        var host = controller;
        webView = null;
        controller = null;
        try { if (host is not null) host.Close(); }
        finally
        {
            Release(page);
            Release(host);
        }
    }

    private static void Release(object? value)
    {
        if (value is not null && Marshal.IsComObject(value)) Marshal.ReleaseComObject(value);
    }

    private static void Check(int result)
    {
        if (result < 0) Marshal.ThrowExceptionForHR(result);
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct Bounds(int Left, int Top, int Right, int Bottom);

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    private sealed class EnvironmentCompleted(WindowsWebView owner) : IEnvironmentCompleted
    {
        public int Invoke(int result, ICoreWebView2Environment? environment) => owner.OnEnvironment(result, environment);
    }

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    private sealed class ControllerCompleted(WindowsWebView owner) : IControllerCompleted
    {
        public int Invoke(int result, ICoreWebView2Controller? controller) => owner.OnController(result, controller);
    }

    // Native COM interface IIDs and method order are taken from the SDK's
    // WebView2.h. Only the interface prefix required here is declared.
    [ComImport, Guid("4e8a3389-c9d8-4bd2-b6b5-124fee6cc14d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IEnvironmentCompleted
    {
        [PreserveSig] int Invoke(int result, [MarshalAs(UnmanagedType.Interface)] ICoreWebView2Environment? environment);
    }

    [ComImport, Guid("6c4819f3-c9b7-4260-8127-c9f5bde7f68c"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IControllerCompleted
    {
        [PreserveSig] int Invoke(int result, [MarshalAs(UnmanagedType.Interface)] ICoreWebView2Controller? controller);
    }

    [ComImport, Guid("b96d755e-0319-4e92-a296-23436f46a1fc"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ICoreWebView2Environment
    {
        [PreserveSig] int CreateCoreWebView2Controller(nint parent, [MarshalAs(UnmanagedType.Interface)] IControllerCompleted handler);
    }

    [ComImport, Guid("4d00c0d1-9434-4eb6-8078-8697a560334f"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ICoreWebView2Controller
    {
        [PreserveSig] int GetVisible(out int visible);
        [PreserveSig] int SetVisible(int visible);
        [PreserveSig] int GetBounds(out Bounds bounds);
        [PreserveSig] int SetBounds(Bounds bounds);
        [PreserveSig] int GetZoomFactor(out double zoom);
        [PreserveSig] int SetZoomFactor(double zoom);
        [PreserveSig] int AddZoomFactorChanged(nint handler, out long token);
        [PreserveSig] int RemoveZoomFactorChanged(long token);
        [PreserveSig] int SetBoundsAndZoomFactor(Bounds bounds, double zoom);
        [PreserveSig] int MoveFocus(int reason);
        [PreserveSig] int AddMoveFocusRequested(nint handler, out long token);
        [PreserveSig] int RemoveMoveFocusRequested(long token);
        [PreserveSig] int AddGotFocus(nint handler, out long token);
        [PreserveSig] int RemoveGotFocus(long token);
        [PreserveSig] int AddLostFocus(nint handler, out long token);
        [PreserveSig] int RemoveLostFocus(long token);
        [PreserveSig] int AddAcceleratorKeyPressed(nint handler, out long token);
        [PreserveSig] int RemoveAcceleratorKeyPressed(long token);
        [PreserveSig] int GetParentWindow(out nint parent);
        [PreserveSig] int SetParentWindow(nint parent);
        [PreserveSig] int NotifyParentWindowPositionChanged();
        [PreserveSig] int Close();
        [PreserveSig] int GetCoreWebView2([MarshalAs(UnmanagedType.Interface)] out ICoreWebView2? webView);
    }

    [ComImport, Guid("76eceacb-0462-4d94-ac83-423a6793775e"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ICoreWebView2
    {
        [PreserveSig] int GetSettings(out nint settings);
        [PreserveSig] int GetSource(out nint source);
        [PreserveSig] int Navigate([MarshalAs(UnmanagedType.LPWStr)] string url);
        [PreserveSig] int NavigateToString([MarshalAs(UnmanagedType.LPWStr)] string html);
    }

    [DllImport("WebView2Loader.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetAvailableCoreWebView2BrowserVersionString(string? browserExecutableFolder, out nint versionInfo);

    [DllImport("WebView2Loader.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int CreateCoreWebView2EnvironmentWithOptions(string? browserExecutableFolder, string userDataFolder,
        nint options, [MarshalAs(UnmanagedType.Interface)] IEnvironmentCompleted completion);
}
