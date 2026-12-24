using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using QuickTranslate;

internal static class ChromeDragProbe
{
    [DllImport("kernel32")] private static extern uint GetCurrentThreadId();
    [DllImport("user32")] private static extern nint GetThreadDesktop(uint id);
    [DllImport("user32", CharSet = CharSet.Unicode)]
    private static extern bool GetUserObjectInformation(nint desktop, int index, StringBuilder name, int bytes, out int needed);
    [DllImport("user32", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(nint hwnd, StringBuilder name, int units);

    public static int Run(nint hwnd, int pid, string name)
    {
        const string prefix = "QT_SYNTHETIC_CONTEXT_";
        var desk = new StringBuilder(128);
        if (!name.StartsWith(prefix, StringComparison.Ordinal) || !Guid.TryParseExact(name[prefix.Length..], "N", out _) ||
            !GetUserObjectInformation(GetThreadDesktop(GetCurrentThreadId()), 2, desk, 256, out _) ||
            desk.ToString() != name || NativeSelection.Pid(hwnd) != pid) return 21;
        var title = new StringBuilder(160);
        if (GetWindowText(hwnd, title, title.Capacity) == 0 || !title.ToString().StartsWith(name, StringComparison.Ordinal))
            return 22;
        using var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.CurrentUserOnly | PipeOptions.Asynchronous);
        using var wait = new CancellationTokenSource(10000);
        server.WaitForConnectionAsync(wait.Token).GetAwaiter().GetResult();
        using var input = new StreamReader(server, Encoding.ASCII, false, leaveOpen:true);
        using var output = new StreamWriter(server, Encoding.ASCII, leaveOpen:true) {AutoFlush=true};
        using var reader = new SelectionReader();
        while (input.ReadLine() is string command && command != "quit")
        {
            if (NativeSelection.Pid(hwnd) != pid) return 23;
            try
            {
                var fields = command.Split(' ');
                var point = new Point(int.Parse(fields[0]), int.Parse(fields[1]));
                var start = new Point(int.Parse(fields[3]), int.Parse(fields[4]));
                output.WriteLine(Inspect(reader, hwnd, pid, point, fields[2], start));
            }
            catch (Exception e) { output.WriteLine("error=" + e.GetType().Name); }
        }
        return 0;
    }

    private static string Digest(string text)
    {
        string normalized = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)));
    }

    private static string Inspect(SelectionReader reader, nint hwnd, int pid, Point point, string expected, Point start)
    {
        bool Valid() => NativeSelection.Pid(hwnd) == pid;
        bool Matches(SelectionSnapshot? value) => value != null && Digest(value.RawText) == expected;
        string Flag(SelectionSnapshot? value) => value == null ? "none" : Matches(value) ? "ok" : "different";
        bool foreground = NativeSelection.IsForeground(hwnd, pid);
        bool ownPoint = NativeSelection.Root(NativeSelection.WindowAt(point)) == hwnd;
        var watch = Stopwatch.StartNew();
        var direct = foreground && ownPoint
            ? reader.ReadAsync(hwnd, point, CancellationToken.None, dragStart: start).GetAwaiter().GetResult() : null;
        string meta = $"fg={foreground} ownPoint={ownPoint} reader={(foreground && ownPoint ? Flag(direct) : "n/a")} ms={watch.ElapsedMilliseconds}";
        var cache = SelectionProvider.Metadata();
        using var activation = cache.Activate();
        var root = AutomationElement.FromHandle(hwnd);
        var focused = foreground ? AutomationElement.FocusedElement :
            root.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.HasKeyboardFocusProperty, true));
        var hit = ownPoint ? AutomationElement.FromPoint(point) : null;
        if (focused?.Current.ProcessId != pid) focused = null;
        if (hit?.Current.ProcessId != pid) hit = null;
        meta += $" focus={focused?.Cached.ControlType.ProgrammaticName.Replace("ControlType.","") ?? "n/a"}" +
            $" hit={hit?.Cached.ControlType.ProgrammaticName.Replace("ControlType.","") ?? "n/a"}";
        if (focused != null && hit != null)
        {
            var early = SelectionProvider.ReadTargets(hwnd, pid, point, "chrome", Valid, cache,
                focused, hit, out bool again, dragStart:start);
            meta += $" actual={Flag(early)} retry={again} firstMs={watch.ElapsedMilliseconds}";
            // The private desktop cannot be foreground. Replay the new-gesture retry schedule
            // on the same selection, reacquiring both the focused control and the hit target.
            for (int i = 1; early == null && again && i <= 3 && ownPoint; ++i)
            {
                Thread.Sleep(45*i);
                var nextFocus = foreground ? AutomationElement.FocusedElement : root.FindFirst(TreeScope.Descendants,
                    new PropertyCondition(AutomationElement.HasKeyboardFocusProperty, true));
                var nextHit = AutomationElement.FromPoint(point);
                if (nextFocus?.Current.ProcessId != pid || nextHit?.Current.ProcessId != pid) break;
                focused = nextFocus;
                hit = nextHit;
                early = SelectionProvider.ReadTargets(hwnd, pid, point, "chrome", Valid, cache,
                    focused, hit, out again, dragStart:start);
                meta += $" repeat{i}={Flag(early)} hit{i}={hit.Cached.ControlType.ProgrammaticName.Replace("ControlType.","")} elapsed{i}={watch.ElapsedMilliseconds}";
            }
            meta += $" resolved={Flag(early)}";
        }
        var docs = root.FindAll(TreeScope.Descendants,
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Document));
        meta += $" docs={docs.Count}";
        foreach (AutomationElement doc in docs)
        {
            if (!doc.TryGetCurrentPattern(TextPattern.Pattern, out var pattern)) continue;
            var ranges = ((TextPattern)pattern).GetSelection();
            if (ranges is not {Length:1}) continue;
            var text = ranges[0].GetText(8193);
            var rects = ranges[0].GetBoundingRectangles().Where(r => r.Width > 0 && r.Height > 0).ToArray();
            meta += $" uiaMatch={Digest(text)==expected} rects={rects.Length}";
            if (rects.Length == 0) continue;
            static double Dist(Rect r, Point p)
            {
                double x = Math.Max(0, Math.Max(r.Left - p.X, p.X - r.Right));
                double y = Math.Max(0, Math.Max(r.Top - p.Y, p.Y - r.Bottom));
                return Math.Sqrt(x*x + y*y);
            }
            double scale = NativeSelection.Scale(hwnd);
            var near = rects.MinBy(r => Dist(r, point));
            var first = rects[0];
            var last = rects[^1];
            var mid = new Point(near.Left + near.Width / 2, near.Top + near.Height / 2);
            var probe = SelectionProvider.ReadTargets(hwnd, pid, point, "chrome", Valid, cache,
                focused ?? doc, hit ?? doc, out _, dragStart:start);
            var offset = SelectionProvider.ReadTargets(hwnd, pid, point, "chrome", Valid, cache,
                focused ?? doc, hit ?? doc, out _, dragStart:new Point(start.X, first.Top - 160 * scale));
            var legacy = SelectionProvider.ReadTargets(hwnd, pid, point, "chrome", Valid, cache,
                focused ?? doc, hit ?? doc, out _);
            var midpoint = SelectionProvider.ReadTargets(hwnd, pid, mid, "chrome", Valid, cache,
                focused ?? doc, hit ?? doc, out _, dragStart:start);
            var rerun = SelectionProvider.ReadTargets(hwnd, pid, point, "chrome", Valid, cache, doc, doc, out _, dragStart:start);
            int Index(SelectionSnapshot? result) => result == null ? -1 : Array.IndexOf(rects,result.Anchor);
            return meta + $" dip={Dist(near,point)/scale:F1} targets={Flag(probe)} anchor={Index(probe)} " +
                $" noStart={Index(legacy)} wrongStart={Index(offset)} middle={Flag(midpoint)} doc={Flag(rerun)}" +
                $" endDx={(point.X-last.Right)/scale:F1} endDy={(point.Y-last.Y-last.Height/2)/scale:F1}";
        }
        return meta + " targets=no-range";
    }
}
