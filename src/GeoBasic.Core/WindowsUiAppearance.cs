using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace GeoBasic.Core;

/// <summary>System metrics and common-control visual styles scoped to a native UI thread.</summary>
[SupportedOSPlatform("windows")]
internal sealed class WindowsUiAppearance : IDisposable
{
    private const string CommonControlsManifest = """
        <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
        <assembly xmlns="urn:schemas-microsoft-com:asm.v1" manifestVersion="1.0">
          <assemblyIdentity name="GeoBasic.NativeUI" version="1.0.0.0" processorArchitecture="*" type="win32" />
          <dependency>
            <dependentAssembly>
              <assemblyIdentity type="win32" name="Microsoft.Windows.Common-Controls" version="6.0.0.0"
                processorArchitecture="*" publicKeyToken="6595b64144ccf1df" language="*" />
            </dependentAssembly>
          </dependency>
        </assembly>
        """;
    private readonly string manifestPath = Path.Combine(Path.GetTempPath(), $"GeoBasic-{Guid.NewGuid():N}.manifest");
    private nint context = -1;
    private nuint cookie;
    private nint previousDpiContext, createdFont;

    internal int Dpi { get; } = 96;
    internal nint Font => createdFont == 0 ? GetStockObject(17) : createdFont;

    internal WindowsUiAppearance()
    {
        try
        {
            // System-aware native controls use the monitor's system DPI and
            // Windows supplies scaling when the window moves across monitors.
            previousDpiContext = SetThreadDpiAwarenessContext(-2);
            Dpi = Math.Max(96, (int)GetDpiForSystem());
            File.WriteAllText(manifestPath, CommonControlsManifest);
            var manifest = new ActivationContext { Size = (uint)Marshal.SizeOf<ActivationContext>(), Source = manifestPath };
            context = CreateActCtxW(ref manifest);
            if (context == -1 || !ActivateActCtx(context, out cookie))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Cannot activate Windows common-control visual styles.");
            createdFont = CreateSystemFont();
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    internal int Scale(int value) => (int)Math.Round((double)value * Dpi / 96);
    internal int Unscale(int value) => (int)Math.Round((double)value * 96 / Dpi);

    internal nint ReplaceFont()
    {
        nint previous = createdFont;
        createdFont = CreateSystemFont();
        return previous;
    }

    internal static void ReleaseFont(nint font)
    {
        if (font != 0) DeleteObject(font);
    }

    private static nint CreateSystemFont()
    {
        var metrics = new NonClientMetrics { Size = (uint)Marshal.SizeOf<NonClientMetrics>() };
        return SystemParametersInfoW(0x0029, metrics.Size, ref metrics, 0) // SPI_GETNONCLIENTMETRICS
            ? CreateFontIndirectW(ref metrics.MessageFont) : 0;
    }

    public void Dispose()
    {
        ReleaseFont(createdFont);
        createdFont = 0;
        if (cookie != 0) { DeactivateActCtx(0, cookie); cookie = 0; }
        if (context != -1) { ReleaseActCtx(context); context = -1; }
        if (previousDpiContext != 0)
        {
            SetThreadDpiAwarenessContext(previousDpiContext);
            previousDpiContext = 0;
        }
        try { File.Delete(manifestPath); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ActivationContext
    {
        public uint Size, Flags;
        public string Source;
        public ushort ProcessorArchitecture, Language;
        public string? AssemblyDirectory;
        public string? ResourceName;
        public string? ApplicationName;
        public nint Module;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct LogFont
    {
        public int Height, Width, Escapement, Orientation, Weight;
        public byte Italic, Underline, StrikeOut, CharacterSet, OutPrecision, ClipPrecision, Quality, PitchAndFamily;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string FaceName;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NonClientMetrics
    {
        public uint Size;
        public int BorderWidth, ScrollWidth, ScrollHeight, CaptionWidth, CaptionHeight;
        public LogFont CaptionFont;
        public int SmallCaptionWidth, SmallCaptionHeight;
        public LogFont SmallCaptionFont;
        public int MenuWidth, MenuHeight;
        public LogFont MenuFont, StatusFont, MessageFont;
        public int PaddedBorderWidth;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateActCtxW(ref ActivationContext activationContext);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool ActivateActCtx(nint context, out nuint cookie);
    [DllImport("kernel32.dll")] private static extern bool DeactivateActCtx(uint flags, nuint cookie);
    [DllImport("kernel32.dll")] private static extern void ReleaseActCtx(nint context);
    [DllImport("user32.dll")] private static extern nint SetThreadDpiAwarenessContext(nint context);
    [DllImport("user32.dll")] private static extern uint GetDpiForSystem();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool SystemParametersInfoW(uint action, uint size, ref NonClientMetrics metrics, uint flags);
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] private static extern nint CreateFontIndirectW(ref LogFont font);
    [DllImport("gdi32.dll")] private static extern nint GetStockObject(int index);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint obj);
}
