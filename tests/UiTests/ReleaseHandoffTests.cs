using QuickTranslate;
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

internal static partial class Program
{
    static void CheckReleaseHandoff()
    {
        using var engines = new TranslationEngines(
            new ApiKeyStore(Path.Combine(AppContext.BaseDirectory, Guid.NewGuid()+".test-key")), new DeepSeekClient(new SampleApi()));
        var home = new Home(engines) { ClosingApp = true };
        var setup = new DeepSeekSettings(engines, null);
        try
        {
            Check(setup.CanReload(new(), false), "unmodified settings should not block a release");
            setup.KeyEntry.Password = "unsaved-test-key";
            Check(!setup.CanReload(new(), false), "key entry must defer the update");
            setup.KeyEntry.Clear();
            setup.SelectionOption.IsChecked = false;
            Check(!setup.CanReload(new(), false), "unconfirmed preferences must defer the update");
            home.Entry.Text = new string('词', 8000) + "\n 🪟 \r\nready\ncommit";
            var state = new DesktopReload(home.CaptureReload(), null, null, null, false);
            Task<bool> Send(Func<DesktopReload?> capture, string? id = null)
                => ReleaseHandoff.SendAsync(id ?? ReleaseHandoff.BuildId, capture, CancellationToken.None);
            Task<bool> transfer = null!;
            int calls = 0;
            Until(() => transfer = Send(() => { calls++; return state; }), () => transfer.IsCompleted);
            Check(transfer.GetAwaiter().GetResult() && calls == 2, "new process must accept the full draft before committing");
            calls = 0;
            Until(() => transfer = Send(() => ++calls == 1 ? state : state with { Paused = true }), () => transfer.IsCompleted);
            Check(!transfer.GetAwaiter().GetResult() && calls == 2, "a late change should cancel the handoff");
            Until(() => transfer = Send(() => throw new Exception("sent data to the wrong build"), Guid.NewGuid().ToString("N")),
                () => transfer.IsCompleted);
            Check(transfer.Exception?.InnerException is InvalidDataException, "unexpected build accepted the session");
            Until(() => transfer = ReleaseHandoff.SendAsync(ReleaseHandoff.BuildId, () => state,
                CancellationToken.None, "test-receipt"), () => transfer.IsCompleted);
            Check(transfer.GetAwaiter().GetResult(), "new release could not read the receipt and anonymous session");
            Until(() => transfer = ReleaseHandoff.SendAsync(ReleaseHandoff.BuildId, () => state,
                CancellationToken.None, "rejected-receipt"), () => transfer.IsCompleted);
            Check(transfer.Exception?.InnerException is InvalidDataException, "a failed child preflight must not commit");
        }
        finally { setup.Close(); home.Close(); }
    }
}
