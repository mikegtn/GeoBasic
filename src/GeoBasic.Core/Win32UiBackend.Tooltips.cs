using System.ComponentModel;
using System.Runtime.InteropServices;

namespace GeoBasic.Core;

internal sealed partial class Win32UiBackend
{
    private const int MouseButtonMask = 0x0073; // MK_LBUTTON, MK_RBUTTON, MK_MBUTTON, MK_XBUTTON1, MK_XBUTTON2
    private const uint TrackHover = 1, TrackLeave = 2, CancelMouseTracking = 0x80000000;
    private const uint TooltipAddTool = 0x0432, TooltipTrackActivate = 0x0411, TooltipTrackPosition = 0x0412,
        TooltipSetMaxWidth = 0x0418;

    private sealed record CanvasHover(NativeControl Canvas, Point Pixel)
    {
        public long Id { get; set; }
    }

    private CanvasHover? canvasHover;
    private long nextHoverId;
    private nint tooltipWindow, tooltipText;

    public void ShowTooltip(UiTooltipRequest request) => RunOnUiThread(() =>
    {
        if (canvasHover is not { Id: > 0 } hover || hover.Id != request.HoverId ||
            hover.Canvas.Id != request.ElementId) return;
        CloseCanvasTooltip();
        if (request.Text.Length != 0) ShowCanvasTooltip(hover, request.Text);
    }, allowClosed: true);

    private void TrackCanvasHover(NativeControl canvas, Point pixel)
    {
        if (canvasHover is { } existing && ReferenceEquals(existing.Canvas, canvas) &&
            existing.Pixel.X == pixel.X && existing.Pixel.Y == pixel.Y) return;

        CancelCanvasHover();
        var tracking = new MouseTracking
        {
            Size = (uint)Marshal.SizeOf<MouseTracking>(),
            Flags = TrackHover | TrackLeave,
            Window = canvas.Handle,
            HoverTime = 500
        };
        if (TrackMouseEvent(ref tracking)) canvasHover = new CanvasHover(canvas, pixel);
    }

    private void ReportCanvasHover(NativeControl canvas, Point pixel, nint modifiers)
    {
        if (canvasHover is not { Id: 0 } hover || !ReferenceEquals(hover.Canvas, canvas) ||
            hover.Pixel.X != pixel.X || hover.Pixel.Y != pixel.Y || canvas.PrimaryPress is not null ||
            ((long)modifiers & MouseButtonMask) != 0 || LogicalCanvasPoint(canvas, pixel) is not { } point) return;

        hover.Id = ++nextHoverId;
        QueueEvent(CanvasPointerEvent(canvas, "Hover", point, null, modifiers) with { HoverId = hover.Id });
    }

    private void CancelCanvasHover(NativeControl? canvas = null)
    {
        if (canvasHover is not { } hover || canvas is not null && !ReferenceEquals(hover.Canvas, canvas)) return;
        canvasHover = null;
        var tracking = new MouseTracking
        {
            Size = (uint)Marshal.SizeOf<MouseTracking>(),
            Flags = CancelMouseTracking | TrackHover | TrackLeave,
            Window = hover.Canvas.Handle
        };
        TrackMouseEvent(ref tracking);
        CloseCanvasTooltip();
    }

    private void ShowCanvasTooltip(CanvasHover hover, string text)
    {
        Point location = hover.Pixel;
        if (!ClientToScreen(hover.Canvas.Handle, ref location)) return;
        var owner = Volatile.Read(ref handle);
        if (owner == 0) return;

        // A native tracking tooltip has no focus and its tool forwards pointer input.
        // WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_TRANSPARENT; WS_POPUP | TTS_ALWAYSTIP | TTS_NOPREFIX.
        tooltipWindow = CreateWindowExW(0x080000a0, "tooltips_class32", "", 0x80000003, 0, 0, 0, 0,
            owner, 0, GetModuleHandleW(null), 0);
        if (tooltipWindow == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
        try
        {
            tooltipText = Marshal.StringToHGlobalUni(text);
            var tool = new TooltipTool
            {
                Size = (uint)Marshal.SizeOf<TooltipTool>(),
                Flags = 0x0121, // TTF_TRANSPARENT | TTF_TRACK | TTF_IDISHWND
                Window = owner,
                Id = (nuint)hover.Canvas.Handle,
                Text = tooltipText
            };
            if (SendTooltipTool(tooltipWindow, TooltipAddTool, 0, ref tool) == 0)
                throw new InvalidOperationException("The Windows tooltip control could not add its canvas tool.");

            SetWindowPos(tooltipWindow, -1, 0, 0, 0, 0, 0x0013); // HWND_TOPMOST, SWP_NOSIZE | NOMOVE | NOACTIVATE
            SendMessageW(tooltipWindow, TooltipSetMaxWidth, 0, Scale(360));
            // The native tooltip chooses a nearby on-screen placement from this anchor.
            nint position = unchecked((ushort)location.X | (ushort)location.Y << 16);
            SendMessageW(tooltipWindow, TooltipTrackPosition, 0, position);
            SendTooltipTool(tooltipWindow, TooltipTrackActivate, 1, ref tool);
        }
        catch
        {
            CloseCanvasTooltip();
            throw;
        }
    }

    private void CloseCanvasTooltip()
    {
        if (tooltipWindow != 0)
        {
            DestroyWindow(tooltipWindow);
            tooltipWindow = 0;
        }
        if (tooltipText != 0)
        {
            Marshal.FreeHGlobal(tooltipText);
            tooltipText = 0;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseTracking
    {
        public uint Size, Flags;
        public nint Window;
        public uint HoverTime;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TooltipTool
    {
        public uint Size, Flags;
        public nint Window;
        public nuint Id;
        public Rect Rectangle;
        public nint Instance, Text, Data, Reserved;
    }

    [DllImport("user32.dll")] private static extern bool TrackMouseEvent(ref MouseTracking tracking);
    [DllImport("user32.dll")] private static extern bool ClientToScreen(nint window, ref Point point);
    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern nint SendTooltipTool(nint window, uint message, nint wParam, ref TooltipTool tool);
}
