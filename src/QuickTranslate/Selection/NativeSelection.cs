using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;

namespace QuickTranslate;

internal static class NativeSelection
{
    [StructLayout(LayoutKind.Sequential)]
    private readonly struct XY(int x, int y)
    {
        public readonly int X = x;
        public readonly int Y = y;
    }

    [DllImport("user32.dll")] private static extern nint WindowFromPoint(XY point);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern nint GetAncestor(nint hwnd, uint flag);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd, out int pid);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(nint hwnd, StringBuilder name, int length);
    [DllImport("user32.dll")] private static extern int GetWindowLongW(nint hwnd, int index);
    [DllImport("oleacc.dll")]
    private static extern int AccessibleObjectFromWindow(nint hwnd, uint objectId, ref Guid iid,
        [MarshalAs(UnmanagedType.IDispatch)] out object? value);

    public static int Pid(nint window)
        => GetWindowThreadProcessId(window, out int id) == 0 ? 0 : id;
    public static bool IsForeground(nint window, int pid)
        => window != 0 && window == GetForegroundWindow() && Pid(window) == pid;
    public static nint Root(nint window) => GetAncestor(window, 2); // GA_ROOT
    public static nint WindowAt(Point point)
        => WindowFromPoint(new XY((int)Math.Round(point.X), (int)Math.Round(point.Y)));
    public static double Scale(nint window) => Math.Max(1, GetDpiForWindow(window) / 96.0);

    public static bool IsPasswordField(nint hwnd)
    {
        var buffer = new StringBuilder(128);
        if (GetClassName(hwnd, buffer, buffer.Capacity) == 0) return true;
        string name = buffer.ToString();
        return (name.Equals("Edit", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("RichEdit", StringComparison.OrdinalIgnoreCase)) &&
               (GetWindowLongW(hwnd, -16) & 0x20) != 0; // GWL_STYLE / ES_PASSWORD
    }

    // Read the exact Office window's native object model. Never attach to a global active document.
    public static SelectionSnapshot? ReadOffice(nint window, int pid, Point point, nint handle, Func<bool> live)
    {
        if (Root(handle) != window || Pid(handle) != pid || !live()) return null;
        var dispatch = new Guid("00020400-0000-0000-C000-000000000046");
        if (AccessibleObjectFromWindow(handle, 0xfffffff0, ref dispatch, out var native) != 0 || native == null)
            return null; // OBJID_NATIVEOM
        object? selection = null, range = null;
        try
        {
            dynamic office = native;
            selection = office.Selection;
            if (!live() || (int)((dynamic)selection).Type != 2) return null; // wdSelectionNormal
            range = ((dynamic)selection).Range;
            dynamic selected = range;
            int start = selected.Start, end = selected.End;
            if (end <= start || !live()) return null;
            office.GetPoint(out int x, out int y, out int width, out int height, range);
            if (width <= 0 || height <= 0 || !live()) return null;
            var bounds = new Rect(x, y, width, height);
            string id = $"office:{handle}:{start}:{end}";
            if (end - start > SelectionText.MaxUnits)
                return new SelectionSnapshot(window, pid, id, "", bounds, bounds, SelectionText.TooLong, "");
            string text = selected.Text;
            return SelectionText.Create(window, pid, id, text, false, [bounds], point, Scale(window));
        }
        finally
        {
            if (range != null && Marshal.IsComObject(range)) Marshal.ReleaseComObject(range);
            if (selection != null && Marshal.IsComObject(selection)) Marshal.ReleaseComObject(selection);
            if (Marshal.IsComObject(native)) Marshal.ReleaseComObject(native);
        }
    }
}
