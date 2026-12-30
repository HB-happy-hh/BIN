using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace QuickTranslate;

internal enum UpdatePhase { Idle, Checking, Current, Available, Downloading, Verifying, Waiting, Installing, Installed, Failed }

// Owned by the UI dispatcher. Only the explicit update action can call ApplyAsync.
internal sealed class ReleaseUpdater(ReleaseClient client, CancellationToken lifetime,
    Version? currentVersion = null, bool justUpdated = false) : IDisposable
{
    internal static readonly Version Current = Version.Parse(typeof(ReleaseUpdater).Assembly.GetName().Version!.ToString(3));
    internal UpdatePhase Phase { get; private set; } = justUpdated ? UpdatePhase.Current : UpdatePhase.Idle;
    internal BinRelease? Available { get; private set; }
    internal BinRelease? FailedInstall { get; private set; }
    internal string? Error { get; private set; }
    internal double Progress { get; private set; }
    internal event Action? Changed;
    private CancellationTokenSource? operation;
    internal bool Applying => operation != null;
    internal bool Busy => Applying || Phase == UpdatePhase.Checking;

    private void Set(UpdatePhase phase)
    {
        Phase = phase;
        Changed?.Invoke();
    }

    internal async Task CheckAsync()
    {
        if (Busy || lifetime.IsCancellationRequested) return;
        Error = null;
        FailedInstall = null;
        Set(UpdatePhase.Checking);
        try
        {
            Available = await client.CheckAsync(currentVersion ?? Current, lifetime);
            Set(Available == null ? UpdatePhase.Current : UpdatePhase.Available);
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Error = ex is InvalidOperationException ? ex.Message : "暂时无法连接 GitHub，请稍后重试。";
            Set(UpdatePhase.Failed);
        }
    }

    internal void Cancel() => operation?.Cancel();

    internal async Task<bool> ApplyAsync(string target, Func<bool> canSwitch,
        Func<string, string, CancellationToken, Task<bool>> handoff)
    {
        if (Busy || Phase != UpdatePhase.Available || Available is not { } release) return false;
        var candidate = Path.Combine(Path.GetDirectoryName(target)!, $".BIN-{Guid.NewGuid():N}.exe");
        using var work = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        var token = work.Token;
        operation = work;
        bool downloaded = false;
        try
        {
            Progress = 0;
            Set(UpdatePhase.Downloading);
            var meter = new Progress<double>(value =>
            {
                if (operation != work || Phase != UpdatePhase.Downloading || value <= Progress) return;
                Progress = value;
                Changed?.Invoke();
            });
            await client.DownloadAsync(release, candidate, meter, token);
            downloaded = true;
            Set(UpdatePhase.Verifying);
            string id = await ReleaseInstaller.PrepareAsync(candidate, release.Version, token, release.Sha256);
            while (true)
            {
                Set(UpdatePhase.Waiting);
                while (!canSwitch()) await Task.Delay(750, token);
                token.ThrowIfCancellationRequested();
                Set(UpdatePhase.Installing);
                if (await ReleaseInstaller.InstallAsync(candidate, target,
                    key => handoff(id, key, token), token, release.Sha256))
                {
                    downloaded = false; // Now installed at the original path.
                    Set(UpdatePhase.Installed);
                    return true;
                }
                // The user began editing between the two snapshots. The old
                // file is back in place and the verified download is reusable.
                await Task.Delay(1000, token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            Set(UpdatePhase.Available);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            FailedInstall = release;
            Error = ex switch
            {
                InvalidOperationException => ex.Message,
                UnauthorizedAccessException => "程序目录不可写。请将 BIN 放到个人文件夹后重试。",
                _ => "更新未完成，请检查网络和程序目录的写入权限后重试。"
            };
            Set(UpdatePhase.Failed);
        }
        finally
        {
            operation = null;
            if (downloaded)
            {
                try { File.Delete(candidate); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
        }
        return false;
    }

    public void Dispose()
    {
        Cancel();
        client.Dispose();
    }
}
