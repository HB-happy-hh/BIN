using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace QuickTranslate;

internal sealed record SettingsReload(double Width, double Height, bool Active);
internal sealed record DesktopReload(HomeReload Home, OverlayReload? Overlay, TranslationReload? Current,
    SettingsReload? Settings, bool Paused);

// Use only the anonymous standard streams inherited by the new BIN. The command line,
// update marker and filesystem never carry user text, credentials or a selectable path.
internal static class ReleaseHandoff
{
    internal static string BuildId => typeof(App).Module.ModuleVersionId.ToString("N");
    private const int MaxLength = 4 * 1024 * 1024;
    private static readonly Encoding Utf8 = new UTF8Encoding(false);

    internal const string CleanupVariable = "BIN_UPDATE_BACKUP";

    internal static DesktopReload? Receive(Func<DesktopReload, bool>? prepare = null)
    {
        if (!Console.IsInputRedirected || !Console.IsOutputRedirected) return null;
        try
        {
            using var fromParent = new StreamReader(Console.OpenStandardInput(), Utf8);
            using var toParent = new StreamWriter(Console.OpenStandardOutput(), Utf8) { AutoFlush = true };
            toParent.WriteLine(BuildId);
            if (!int.TryParse(fromParent.ReadLine(), out int length) || length is <= 0 or > MaxLength) return null;
            var buffer = new char[length];
            if (fromParent.ReadBlock(buffer, 0, length) != length) return null;
            string data = new(buffer);
            var state = JsonSerializer.Deserialize<DesktopReload>(data);
            // A new layout must be able to represent the entire previous session before we commit.
            if (state?.Home == null || (state.Overlay == null) != (state.Current == null) ||
                JsonSerializer.Serialize(state) != data) return null;
            if (prepare != null && !prepare(state)) return null;
            toParent.WriteLine("ready");
            return fromParent.ReadLine() == "commit" ? state : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException or NotSupportedException) { return null; }
    }

    // False means the user is still working. Closing stdin makes an uncommitted child exit.
    internal static async Task<bool> SendAsync(string expectedBuild, Func<DesktopReload?> capture,
        CancellationToken cancellation, string? cleanupToken = null)
    {
        var start = new ProcessStartInfo(Environment.ProcessPath!)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true,
            StandardInputEncoding = Utf8, StandardOutputEncoding = Utf8
        };
        start.ArgumentList.Add(cleanupToken == null ? "--live-reload" : "--release-update");
        if (cleanupToken != null) start.Environment[CleanupVariable] = cleanupToken;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        var token = timeout.Token;
        using var child = Process.Start(start) ?? throw new InvalidOperationException();
        using var input = child.StandardInput;
        using var output = child.StandardOutput;
        input.AutoFlush = true;
        if (await output.ReadLineAsync().WaitAsync(token) != expectedBuild) throw new InvalidDataException();
        var state = capture();
        if (state == null) return false;
        string data = JsonSerializer.Serialize(state);
        if (data.Length > MaxLength) throw new InvalidDataException();
        await input.WriteLineAsync(data.Length.ToString()).WaitAsync(token);
        await input.WriteAsync(data).WaitAsync(token);
        if (await output.ReadLineAsync().WaitAsync(token) != "ready") throw new InvalidDataException();
        token.ThrowIfCancellationRequested();
        // Run this final check and commit on the dispatcher with no intervening edit.
        if (state != capture()) return false;
        input.WriteLine("commit");
        return true;
    }
}
