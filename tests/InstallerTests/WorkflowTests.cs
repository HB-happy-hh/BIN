using QuickTranslate;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;

internal static class WorkflowTests
{
    // The real client downloads the test executable from a strictly in-memory handler.
    private sealed class Releases(byte[] update) : HttpMessageHandler
    {
        const string Metadata = "https://api.github.com/repos/HB-happy-hh/BIN/releases/latest";
        const string Asset = "https://github.com/HB-happy-hh/BIN/releases/download/v1.2.3/BIN-win-x64.exe";
        internal int Checks, Downloads;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            HttpContent content;
            if (request.RequestUri?.AbsoluteUri == Metadata)
            {
                Checks++;
                content = JsonContent.Create(new
                {
                    draft = false, prerelease = false, tag_name = "v1.2.3",
                    assets = new[] { new { name = "BIN-win-x64.exe", state = "uploaded",
                        size = update.Length, browser_download_url = Asset,
                        digest = "sha256:" + Convert.ToHexString(SHA256.HashData(update)) } }
                });
            }
            else if (request.RequestUri?.AbsoluteUri == Asset)
            {
                Downloads++;
                content = new ByteArrayContent(update);
            }
            else throw new InvalidOperationException("unexpected update URL");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        }
    }

    internal static async Task RunAsync(string self, string target, string buildId, Action<bool, string> check)
    {
        File.AppendAllText(target, "earlier version");
        var old = File.ReadAllBytes(target);
        var next = File.ReadAllBytes(self);
        bool IsOld() => File.ReadAllBytes(target).SequenceEqual(old);
        string Backup(string key) => Path.Combine(AppContext.BaseDirectory, $".BIN-{key[..32]}.previous");
        var api = new Releases(next);
        using var updater = new ReleaseUpdater(new ReleaseClient(api), CancellationToken.None, new Version(1, 2, 2));
        int attempts = 0;
        Task<bool> Fail(string id, string receipt, CancellationToken token)
        {
            attempts++;
            throw new IOException("simulated handoff failure");
        }

        check(!await updater.ApplyAsync(target, () => true, Fail) && api.Downloads == 0, "cannot install before a check");
        await updater.CheckAsync();
        check(updater.Phase == UpdatePhase.Available && !updater.Busy &&
            updater.Available?.Version == new Version(1, 2, 3) && api.Checks == 1 && api.Downloads == 0 &&
            IsOld(), "checking alone must never download or replace BIN");

        var blocked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var waiting = updater.ApplyAsync(target, () => { blocked.TrySetResult(); return false; }, Fail);
        await blocked.Task.WaitAsync(TimeSpan.FromSeconds(12));
        check(updater.Phase == UpdatePhase.Waiting && updater.Busy && api.Downloads == 1 && attempts == 0 &&
            IsOld(), "a busy editor must keep the old executable after verification");
        await updater.CheckAsync();
        check(!await updater.ApplyAsync(target, () => true, Fail) && api.Checks == 1 && api.Downloads == 1,
            "a second check or click during installation must not start a new request");
        updater.Cancel();
        check(!await waiting && !updater.Busy && updater.Phase == UpdatePhase.Available &&
            updater.Error == null && attempts == 0 && IsOld(), "canceling the waiting state must preserve the old version");

        check(!await updater.ApplyAsync(target, () => true, Fail) && updater.Phase == UpdatePhase.Failed &&
            !string.IsNullOrEmpty(updater.Error) && !updater.Busy && attempts == 1 && api.Downloads == 2 &&
            IsOld(), "handoff exception must restore the old file and report failure");
        await updater.CheckAsync();
        int polls = 0;
        string declined = "", accepted = "";
        bool recovered = false;
        bool CanSwitch()
        {
            if (declined.Length > 0) recovered = IsOld() && !File.Exists(Backup(declined));
            return ++polls > 1;
        }
        Task<bool> Retry(string id, string receipt, CancellationToken token)
        {
            attempts++;
            if (updater.Phase != UpdatePhase.Installing || id != buildId || !File.ReadAllBytes(target).SequenceEqual(next) ||
                !File.ReadAllBytes(Backup(receipt)).SequenceEqual(old)) throw new Exception("incorrect handoff data");
            if (declined.Length == 0) { declined = receipt; return Task.FromResult(false); }
            accepted = receipt;
            return Task.FromResult(true);
        }
        bool success = await updater.ApplyAsync(target, CanSwitch, Retry).WaitAsync(TimeSpan.FromSeconds(20));
        check(success && updater.Phase == UpdatePhase.Installed && !updater.Busy && updater.Error == null &&
            attempts == 3 && polls >= 3 && recovered && api.Downloads == 3 && api.Checks == 2 &&
            File.ReadAllBytes(target).SequenceEqual(next), "a declined handoff must reuse the same download once idle");
        await ReleaseInstaller.CleanupPreviousAsync(target, accepted);
        check(!File.Exists(Backup(accepted)) && File.Exists(target), "new process cleanup should remove just its backup");
    }
}
