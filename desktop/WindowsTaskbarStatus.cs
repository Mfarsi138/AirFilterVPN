#if WINDOWS
using System.Runtime.InteropServices;
using Drawing = System.Drawing;
using System.Drawing.Drawing2D;

namespace AirFilter;

sealed class WindowsTaskbarStatus : IDisposable
{
    private readonly nint hwnd;
    private readonly Drawing.Icon badge;
    private ITaskbarList3? taskbar;

    public WindowsTaskbarStatus(nint hwnd)
    {
        this.hwnd = hwnd;
        using var bitmap = new Drawing.Bitmap(16, 16);
        using var graphics = Drawing.Graphics.FromImage(bitmap);
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var green = new Drawing.SolidBrush(Drawing.Color.FromArgb(0, 170, 80));
        using var outline = new Drawing.Pen(Drawing.Color.White, 1);
        using var check = new Drawing.Pen(Drawing.Color.White, 2) { StartCap = System.Drawing.Drawing2D.LineCap.Round, EndCap = System.Drawing.Drawing2D.LineCap.Round };
        graphics.FillEllipse(green, 1, 1, 14, 14);
        graphics.DrawEllipse(outline, 1, 1, 14, 14);
        graphics.DrawLines(check, [new Drawing.Point(4, 8), new Drawing.Point(7, 11), new Drawing.Point(12, 5)]);
        var handle = bitmap.GetHicon();
        try { badge = (Drawing.Icon)Drawing.Icon.FromHandle(handle).Clone(); }
        finally { DestroyIcon(handle); }
    }

    public void Set(bool connected)
    {
        try
        {
            if (taskbar is null)
            {
                var type = Type.GetTypeFromCLSID(new Guid("56FDF344-FD6D-11D0-958A-006097C9A090"), throwOnError: true)!;
                taskbar = (ITaskbarList3)Activator.CreateInstance(type)!;
                taskbar.HrInit();
            }
            taskbar.SetOverlayIcon(hwnd, connected ? badge.Handle : nint.Zero, connected ? "AirFilter connected" : "");
        }
        catch (COMException) { }
    }

    public void Dispose()
    {
        Set(false);
        if (taskbar is not null) Marshal.FinalReleaseComObject(taskbar);
        badge.Dispose();
    }

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(nint icon);

    // COM method order follows the native ITaskbarList, ITaskbarList2 and ITaskbarList3 vtables.
    [ComImport, Guid("EA1AFB91-9E28-4B86-90E9-9E9F8A5EEFAF"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ITaskbarList3
    {
        void HrInit();
        void AddTab(nint hwnd);
        void DeleteTab(nint hwnd);
        void ActivateTab(nint hwnd);
        void SetActiveAlt(nint hwnd);
        void MarkFullscreenWindow(nint hwnd, [MarshalAs(UnmanagedType.Bool)] bool fullscreen);
        void SetProgressValue(nint hwnd, ulong completed, ulong total);
        void SetProgressState(nint hwnd, uint flags);
        void RegisterTab(nint tab, nint owner);
        void UnregisterTab(nint tab);
        void SetTabOrder(nint tab, nint before);
        void SetTabActive(nint tab, nint owner, uint reserved);
        void ThumbBarAddButtons(nint hwnd, uint count, nint buttons);
        void ThumbBarUpdateButtons(nint hwnd, uint count, nint buttons);
        void ThumbBarSetImageList(nint hwnd, nint imageList);
        void SetOverlayIcon(nint hwnd, nint icon, [MarshalAs(UnmanagedType.LPWStr)] string description);
    }
}
#endif