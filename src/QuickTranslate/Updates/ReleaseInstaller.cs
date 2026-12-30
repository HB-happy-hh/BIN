using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace QuickTranslate;

internal static class ReleaseInstaller
{
    private static FileStream ReadImage(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidOperationException("更新文件不能是链接。");
        return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 128 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
    }

    private static async Task<string> DigestAsync(FileStream image, CancellationToken token) =>
        Convert.ToHexString(await SHA256.HashDataAsync(image, token).ConfigureAwait(false));

    private static async Task VerifyAsync(FileStream image, string sha256, CancellationToken token)
    {
        if (!string.Equals(await DigestAsync(image, token).ConfigureAwait(false), sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("更新文件校验失败，请重新下载。");
    }

    internal static async Task<string> PrepareAsync(string candidate, Version expectedVersion,
        CancellationToken token, string sha256)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            // Hold a read-only handle from verification through process exit.
            using var image = ReadImage(candidate);
            await VerifyAsync(image, sha256, token).ConfigureAwait(false);
            var file = FileVersionInfo.GetVersionInfo(candidate);
            if (file.ProductName != "BIN" || file.FileMajorPart != expectedVersion.Major ||
                file.FileMinorPart != expectedVersion.Minor || file.FileBuildPart != expectedVersion.Build ||
                file.FilePrivatePart != Math.Max(expectedVersion.Revision, 0))
                throw new InvalidOperationException("更新文件的产品或版本与发布信息不符。");

            var start = new ProcessStartInfo(candidate)
            {
                UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
                RedirectStandardOutput = true, WorkingDirectory = Path.GetDirectoryName(Path.GetFullPath(candidate))!
            };
            start.ArgumentList.Add("--self-test");
            start.ArgumentList.Add("--build-id");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            token.ThrowIfCancellationRequested();
            using var child = Process.Start(start) ?? throw new InvalidOperationException("无法启动新版 BIN 自检。");
            // A build ID is exactly one GUID and an optional line ending. Bound both
            // output and execution time without terminating any running application.
            var buffer = new char[35];
            int count = await child.StandardOutput.ReadBlockAsync(buffer.AsMemory(), timeout.Token).AsTask()
                .WaitAsync(timeout.Token).ConfigureAwait(false);
            await child.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            string output = new(buffer, 0, count);
            if (child.ExitCode != 0 || count < 32 || output[32..] is not ("" or "\n" or "\r\n") ||
                !Guid.TryParseExact(output.AsSpan(0, 32), "N", out Guid id) || id == Guid.Empty)
                throw new InvalidOperationException("新版 BIN 未通过启动自检，当前版本已保留。");
            return id.ToString("N");
        }
        catch (OperationCanceledException ex) when (!token.IsCancellationRequested)
        {
            throw new InvalidOperationException("新版 BIN 启动自检超时，当前版本已保留。", ex);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception)
        {
            throw new InvalidOperationException("无法读取或运行更新文件，请检查安装目录权限。", ex);
        }
    }

    private static string BackupPath(string target, Guid id) =>
        Path.Combine(Path.GetDirectoryName(Path.GetFullPath(target))!, $".BIN-{id:N}.previous");

    private static async Task ReplaceAsync(string source, string target, string backup, CancellationToken token)
    {
        // A scanner or the uncommitted handoff process may briefly hold an image.
        for (int attempt = 0; ; attempt++)
        {
            token.ThrowIfCancellationRequested();
            if (Path.Exists(backup)) throw new IOException("备份位置已被占用。");
            try { File.Replace(source, target, backup); return; }
            catch (IOException ex) when ((ex.HResult & 0xffff) is 32 or 33 && attempt < 16)
            {
                await Task.Delay(200, token).ConfigureAwait(false);
            }
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern bool CreateHardLink(string newName, string existingName, nint securityAttributes);

    private static async Task RestoreAsync(string backup, string target, string candidate)
    {
        // The old EXE is still mapped: it can be renamed, but ReplaceFile cannot
        // reopen it as an exclusive source. Save the download under its original
        // name before the atomic rename, without copying another full executable.
        if (Path.Exists(target) && !Path.Exists(candidate) && !CreateHardLink(candidate, target, 0))
            File.Move(target, candidate); // e.g. a volume without hard links
        for (int attempt = 0; ; attempt++)
        {
            try { File.Move(backup, target, overwrite: true); return; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < 16)
            {
                await Task.Delay(200).ConfigureAwait(false);
            }
        }
    }

    internal static async Task<bool> InstallAsync(string candidate, string target, Func<string, Task<bool>> handoff,
        CancellationToken token, string sha256)
    {
        token.ThrowIfCancellationRequested();
        candidate = Path.GetFullPath(candidate);
        target = Path.GetFullPath(target);
        if (string.Equals(candidate, target, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(Path.GetDirectoryName(candidate), Path.GetDirectoryName(target), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("请将更新文件单独下载到 BIN 的安装目录。");

        Guid id = Guid.NewGuid();
        string backup = BackupPath(target, id);
        bool replaced = false, committed = false;
        try
        {
            // The user may have been busy for a while since the self-test.
            using (var staged = ReadImage(candidate)) await VerifyAsync(staged, sha256, token);
            await ReplaceAsync(candidate, target, backup, token);
            replaced = true;
            // ReplaceFile requires exclusive access to its source. Recheck the installed
            // bytes under lock before launching the child, closing that race window.
            using var installed = ReadImage(target);
            await VerifyAsync(installed, sha256, token);
            using var previous = ReadImage(backup);
            string receipt = $"{id:N}:" + await DigestAsync(previous, token);
            token.ThrowIfCancellationRequested();
            // Stay on the dispatcher for capture and the commit. Once committed, the
            // child owns the session and a late cancellation must not roll back.
            committed = await handoff(receipt);
            return committed;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            throw new InvalidOperationException(replaced ? "新版 BIN 未能接手，已恢复原版本。" :
                "无法安装新版 BIN，请检查文件校验结果和安装目录的写入权限。", ex);
        }
        finally
        {
            // ReplaceFile can move the old image to backup before returning error
            // 1177. Restore that case as well as a declined or failed handoff.
            if (!committed && (replaced || (!Path.Exists(target) && File.Exists(backup))))
            {
                try
                {
                    await RestoreAsync(backup, target, candidate);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    throw new InvalidOperationException($"自动恢复失败。请退出 BIN 后将备份“{backup}”恢复为“{target}”。", ex);
                }
            }
        }
    }

    // Only the new process knows this particular backup receipt. Never enumerate
    // the installation directory or accept a caller-supplied path for deletion.
    internal static async Task CleanupPreviousAsync(string target, string? cleanupToken)
    {
        if (cleanupToken is not { Length: 97 } || cleanupToken[32] != ':' ||
            !Guid.TryParseExact(cleanupToken.AsSpan(0, 32), "N", out Guid id) || id == Guid.Empty) return;
        try
        {
            string backup = BackupPath(target, id);
            for (int attempt = 0; attempt < 3; attempt++)
            {
                // The previous image can remain mapped briefly after the mutex is released.
                await Task.Delay(400 * (attempt + 1)).ConfigureAwait(false);
                try
                {
                    using (var image = ReadImage(backup))
                        if (await DigestAsync(image, CancellationToken.None).ConfigureAwait(false) != cleanupToken[33..]) return;
                    File.Delete(backup);
                    return;
                }
                catch (FileNotFoundException) { return; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { /* Cleanup is best effort. */ }
    }
}
