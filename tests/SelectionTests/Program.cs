using System;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using QuickTranslate;

internal static class Program
{
    private static int checks;
    private const string Sample = "The sensor records pressure at sea level.";
    [DllImport("user32.dll")] private static extern bool SetProcessDpiAwarenessContext(nint context);

    [STAThread]
    private static int Main(string[] args)
    {
        SetProcessDpiAwarenessContext(-4);
        if (args.Length == 4 && args[0] == "--chrome-drag")
            return Task.Run(() => ChromeDragProbe.Run((nint)long.Parse(args[1]), int.Parse(args[2]), args[3]))
                .GetAwaiter().GetResult();
        if (args.Length == 3 && args[0] == "--chrome-probe")
            return Task.Run(() => ChromeProbe.Read((nint)long.Parse(args[1]), int.Parse(args[2]))).GetAwaiter().GetResult();
        if (Array.IndexOf(args, "--fixture") >= 0) return Fixture();
        CheckText();
        CheckGeometry();
        CheckContext();
        if (Array.IndexOf(args, "--ui") >= 0)
        {
            try { CheckForeground().GetAwaiter().GetResult(); }
            catch (Exception e) { Console.Error.WriteLine(e); return 1; }
        }
        Console.WriteLine($"Passed {checks} selection checks.");
        return 0;
    }

    private static void Check(bool condition, string label)
    {
        if (!condition) throw new InvalidOperationException(label);
        checks++;
    }

    private static void CheckText()
    {
        string[] yes = ["A", "I", "RGB", "C++", "6-DoF", "Allow 30 ms.", "point cloud registration",
                        "RGB features improve recall by 3%", "The new method 中文", "cross-\nmodal"];
        string[] no = ["", "\t\r\n", "123", "1.5%", "[12]", "纯中文", "使用 RGB 特征", "https://example.org/a",
                       "www.example.org", "reader@example.org", @"D:\Example Folder\paper.pdf",
                       @"\\server\share\text", "example.org", "/tmp/file", "src/sub/hello.cs"];
        foreach (var text in yes) Check(SelectionReader.IsEnglishCandidate(text), "English missed");
        foreach (var text in no) Check(!SelectionReader.IsEnglishCandidate(text), "Excluded input accepted");
        Check(SelectionText.Prepare("cross-\r\nmodal\r\nfeature fusion", true) == "cross-modal feature fusion",
            "PDF soft wraps");
        Check(SelectionText.Prepare("cross-\r\nmodal", false) == "cross-\nmodal", "non-PDF line breaks");
        Check(SelectionText.Prepare("Section 1\n\n[12] See Eq.\ny = x\nnext\n2. New", true)
              == "Section 1\n\n[12] See Eq.\ny = x\nnext\n2. New", "PDF equations and paragraphs");
    }

    private static void CheckGeometry()
    {
        Rect a = new(-500, 100, 130, 20), b = new(-500, 125, 75, 20);
        var point = new Point(-440, 140);
        SelectionSnapshot? Make(string text, params Rect[] lines)
            => SelectionText.Create(0, 8, "fixture", text, true, lines, point, 1);
        var sample = Make("cross-\nmodal", a, b)!;
        Check(sample.Anchor == b && sample.Bounds == Rect.Union(a, b), "negative display coordinates");
        Check(sample.RawText == "cross-\nmodal" && sample.PreparedText == "cross-modal", "raw preservation");
        Check(Make(Sample, Rect.Empty) == null, "empty rect");
        Check(Make(Sample, new Rect(100, 20, 50, 20)) == null, "stale distant selection");
        Check(Make(Sample, b, a) is { Warning: not null, PreparedText: "" }, "vertical jump");
        Check(Make(Sample, b, new Rect(-300, 125, 120, 20))?.Warning != null, "adjacent columns");
        Check(Make(new string('a', 8192), b)?.RawText.Length == 8192, "exact character limit");
        Check(Make(new string('a', 8193), b) is { Warning: not null, RawText: "", PreparedText: "" }, "over limit");
        Check(!SelectionReader.Same(sample, sample with { Identity = "new document" }), "different identity");
        Check(!SelectionReader.Same(sample, sample with { ProcessId = 42 }), "different process");
        Check(!SelectionReader.Same(sample, sample with { RawText = "new text" }), "different contents");
        Check(SelectionReader.Same(sample, sample with { Anchor = Rect.Offset(b, 4, 3) }), "allowed rounding");
        Check(!SelectionReader.Same(sample, sample with { Anchor = Rect.Offset(b, 5, 0) }), "movement");
    }

    private static void CheckContext()
    {
        string[] shortPhrases = ["bank", " monitor ", "TCP congestion window", "6-DoF",
            "C++", "object's monitor", "one two three four five", new string('a', 64)];
        string[] excluded = ["", "123", "使用 RGB", "HTTP://localhost", "name@example.org", "bank.",
            "hello\nthere", "hello\tthere", "one two three four five six", new string('a', 65)];
        foreach (var phrase in shortPhrases) Check(SelectionContext.IsShortPhrase(phrase), "eligible phrase");
        foreach (var input in excluded) Check(!SelectionContext.IsShortPhrase(input), "ineligible phrase");

        Check(SelectionContext.AllowsControl(ControlType.Document, false, "Document"), "document");
        Check(!SelectionContext.AllowsControl(ControlType.Document, true, "Document"), "protected");
        Check(!SelectionContext.AllowsControl(ControlType.Document, AutomationElement.NotSupported, null),
            "unknown protection");
        Check(!SelectionContext.AllowsControl(ControlType.Edit, false, "Edit"), "edit");
        Check(!SelectionContext.AllowsControl(ControlType.ComboBox, false, null), "combo");
        Check(!SelectionContext.AllowsControl(ControlType.Custom, false, "HTMLInputElement"), "custom input");
        Check(!SelectionContext.AllowsControl(ControlType.Custom, false, "TextBox"), "custom edit");
        Check(!SelectionContext.AllowsControl(ControlType.Document, false, "contenteditable"), "editable document");
        Check(SelectionContext.AllowsRange(true, false, 0), "read-only plain text");
        Check(!SelectionContext.AllowsRange(true, false, 1), "embedded field");
        Check(!SelectionContext.AllowsRange(false, false, 0), "writeable");
        Check(!SelectionContext.AllowsRange(true, true, 0), "hidden field");
        Check(!SelectionContext.AllowsRange(AutomationElement.NotSupported, false, 0), "unknown mode");
        Check(!SelectionContext.AllowsRange(TextPattern.MixedAttributeValue, false, 0), "mixed mode");

        static string? Context(string before, string after)
            => SelectionContext.Extract(before, "window", after, before + "window" + after);
        Check(Context("Other sentence. The TCP ", " shrank! New sentence.") == "The TCP window shrank",
            "only current sentence");
        Check(Context("Header\r\nThe ", " was open.\nNext") == "The window was open", "line breaks");
        Check(Context("Other\u2029Last ", " closes\u2028More") == "Last window closes", "paragraph break");
        Check(Context("A window near the ", " frame") == "A window near the window frame", "repeated word");
        Check(Context("The ", "") == "The window", "right document edge");
        Check(Context("", " size") == "window size", "left document edge");
        Check(Context("", "") == null, "no additional context");
        Check(Context("Before. ", "? Other.") == null, "adjacent sentence excluded");
        Check(Context("Password: ", " text") == null, "sensitive label");
        foreach (var label in new[] { "passcode", "OTP", "one-time code", "Verification code", "security code", "access token" })
            Check(Context("The ", " shows the " + label + " 123456") == null, "sensitive reference: " + label);
        Check(Context("name@example.com ", " text") == null, "email");
        Check(Context(new string('a', 100), new string('b', 100))?.Length == 206, "context limit");
        Check(Context(new string('a', 101), "") == null, "left overflow");
        Check(Context("", new string('b', 101)) == null, "right overflow");
        Check(SelectionContext.Extract("The ", "window", " size", "The window pane") == null, "stale range");
        Check(SelectionContext.Extract("The ", "window", " size", "The packet size") == null, "missing selection");
        var bounds = new Rect(0, 0, 80, 20);
        var sample = SelectionText.Create(0, 20, "fixture", "window", false, [bounds], new Point(0, 0), 1)!;
        var enriched = sample with { Context = Context("TCP ", " size") };
        Check(sample.Context == null && enriched.Context == "TCP window size", "context is optional");
        Check(enriched.RawText == "window" && enriched.PreparedText == "window", "translation payload");
        Check(SelectionReader.Same(sample, enriched), "ignore context when comparing snapshots");
        using var reader = new SelectionReader();
        Check(reader.ReadWithContextAsync(0, new Point(), CancellationToken.None).GetAwaiter().GetResult() == null,
            "no source window");
    }

    // No global input synthesis. The child only selects text inside its own disposable WPF window.
    private static int Fixture()
    {
        var app = new Application();
        var text = new TextBox { Text = Sample, FontSize = 20, Margin = new Thickness(12) };
        var secret = new PasswordBox { Password = "fixture-only", Margin = new Thickness(12) };
        AutomationProperties.SetAutomationId(text, "test-text");
        AutomationProperties.SetAutomationId(secret, "test-secret");
        var window = new Window
        {
            Content = new StackPanel { Children = { text, secret } },
            Width = 550, Height = 175, WindowStartupLocation = WindowStartupLocation.CenterScreen,
            ShowInTaskbar = false, Title = "Selection test"
        };
        window.ContentRendered += async (_, _) =>
        {
            Console.Error.WriteLine($"Fixture activation: {window.Activate()}");
            string? command = "select";
            while (command is not null and not "quit")
            {
                if (command == "secret") { secret.Focus(); secret.SelectAll(); }
                else
                {
                    text.Focus();
                    text.Select(0, command switch { "clear" => 0, "word" => 3, _ => Sample.Length });
                }
                await Task.Delay(70);
                var p = (command == "secret" ? (UIElement)secret : text).PointToScreen(new Point(12, 12));
                Console.WriteLine(FormattableString.Invariant($"{new WindowInteropHelper(window).Handle} {p.X} {p.Y}"));
                command = await Task.Run(Console.ReadLine).WaitAsync(TimeSpan.FromSeconds(15));
            }
            window.Close();
        };
        return app.Run(window);
    }

    private static async Task CheckForeground()
    {
        using var fixture = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--fixture")
        {
            UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true,
            CreateNoWindow = true
        })!;
        using var reader = new SelectionReader();
        try
        {
            async Task<SelectionSnapshot?> Read(string? command = null)
            {
                if (command != null) await fixture.StandardInput.WriteLineAsync(command);
                var data = (await fixture.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(8)))!.Split(' ');
                nint hwnd = (nint)long.Parse(data[0], CultureInfo.InvariantCulture);
                Check(NativeSelection.Pid(hwnd) == fixture.Id, "unexpected fixture owner");
                var point = new Point(double.Parse(data[1], CultureInfo.InvariantCulture),
                                      double.Parse(data[2], CultureInfo.InvariantCulture));
                var watch = Stopwatch.StartNew();
                bool foreground = NativeSelection.IsForeground(hwnd, fixture.Id);
                var result = await reader.ReadAsync(hwnd, point, CancellationToken.None);
                if (!foreground)
                {
                    Check(result == null, "background process accepted");
                    // Windows may refuse a background console's activation request. Exercise
                    // the same reader code with only the fixture's own controls, never other windows.
                    result = await Task.Run(() =>
                    {
                        var cache = SelectionProvider.Metadata();
                        using var activation = cache.Activate();
                        var root = AutomationElement.FromHandle(hwnd);
                        var control = root.FindFirst(TreeScope.Descendants, new PropertyCondition(
                            AutomationElement.AutomationIdProperty, command == "secret" ? "test-secret" : "test-text"));
                        return SelectionProvider.ReadTargets(hwnd, fixture.Id, point, "", () => !fixture.HasExited,
                            cache, control, command == "select" ? null : control, out _);
                    });
                }
                Console.WriteLine($"UIA {(foreground ? "foreground" : "fixture-only")} {command ?? "first"}: {watch.ElapsedMilliseconds} ms");
                return result;
            }
            var first = await Read();
            Check(first?.RawText == Sample, "foreground selection");
            var again = await Read("select");
            Check(again != null && SelectionReader.Same(first!, again), "foreground recheck");
            var word = await Read("word");
            Check(word?.RawText == "The" && !SelectionReader.Same(first!, word), "changed selection");
            Check(await Read("clear") == null, "caret only");
            Check(await Read("secret") == null, "protected field");
        }
        finally
        {
            if (!fixture.HasExited) await fixture.StandardInput.WriteLineAsync("quit");
            await fixture.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        }
    }
}
