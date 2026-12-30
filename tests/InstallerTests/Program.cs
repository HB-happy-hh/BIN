using QuickTranslate;
using System.Diagnostics;
using System.Security.Cryptography;

// A copy of this apphost is our only executable fixture. No desktop app, network
// account or user settings are used, even for the running-image replacement test.
const string Id = "eff451e72d514ff0a77d3d2ab4fec3b3";
if (args is ["--self-test", "--build-id"])
{
    if (Environment.ProcessPath!.Contains("slow-check-")) { await Task.Delay(2000); return; }
    Console.WriteLine(Environment.ProcessPath!.Contains("bad-id-") ? "invalid" : Id);
    return;
}
if (args is ["--wait"])
{
    Console.WriteLine("ready");
    Console.ReadLine();
    return;
}
if (args is ["--refuse"])
{
    Console.WriteLine("ready");
    await Task.Delay(300);
    return;
}

int checks = 0;
void Check(bool ok, string message)
{
    if (!ok) throw new Exception(message);
    checks++;
}
async Task Reject<T>(Func<Task> run) where T : Exception
{
    try { await run(); }
    catch (T) { checks++; return; }
    throw new Exception($"Expected {typeof(T).Name}");
}

static string Digest(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
static string Temp(string role) => Path.Combine(AppContext.BaseDirectory, $"{role}-{Guid.NewGuid():N}.exe");
static string Backup(string receipt) => Path.Combine(AppContext.BaseDirectory, $".BIN-{receipt[..32]}.previous");

var self = Path.Combine(AppContext.BaseDirectory, "InstallerTests.exe");
var version = new Version(1, 2, 3);
var token = CancellationToken.None;
var target = Temp("running");
var candidate = Temp("update");
var invalid = Temp("bad-id");
var slow = Temp("slow-check");
File.Copy(self, candidate);
File.Copy(self, invalid);
File.Copy(self, slow);
File.Copy(self, target);
var sha = Digest(candidate);
Check(await ReleaseInstaller.PrepareAsync(candidate, version, token, sha.ToLowerInvariant()) == Id, "self-test ID");
await Reject<InvalidOperationException>(() => ReleaseInstaller.PrepareAsync(candidate, new Version(1, 2, 4), token, sha));
await Reject<InvalidOperationException>(() => ReleaseInstaller.PrepareAsync(candidate, version, token, new string('0', 64)));
await Reject<InvalidOperationException>(() => ReleaseInstaller.PrepareAsync(invalid, version, token, sha));
await Reject<OperationCanceledException>(() => ReleaseInstaller.PrepareAsync(candidate, version, new CancellationToken(true), sha));
using (var timeout = new CancellationTokenSource(300))
{
    await Reject<OperationCanceledException>(() => ReleaseInstaller.PrepareAsync(slow, version, timeout.Token, sha)
        .WaitAsync(TimeSpan.FromMilliseconds(1600)));
}

// Distinguish the mapped original from the update using a harmless PE overlay.
File.AppendAllText(target, "original");
var original = Digest(target);
using var running = Process.Start(new ProcessStartInfo(target, "--wait")
{
    CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden, UseShellExecute = false,
    RedirectStandardInput = true, RedirectStandardOutput = true
})!;
string receipt = "";
try
{
    Check(await running.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(8)) == "ready", "fixture startup");
    bool Restored() => Digest(target) == original && Digest(candidate) == sha && !running.HasExited;
    Task<bool> Defer(string value)
    {
        receipt = value;
        Check(Digest(target) == sha && Digest(Backup(value)) == original, "atomic replacement");
        return Task.FromResult(false);
    }
    await Reject<InvalidOperationException>(() => ReleaseInstaller.InstallAsync(target, target, Defer, token, original));
    await Reject<InvalidOperationException>(() => ReleaseInstaller.InstallAsync(candidate, target, Defer, token, original));
    Check(receipt.Length == 0 && Restored(), "digest mismatch must not attempt handoff");
    Check(!await ReleaseInstaller.InstallAsync(candidate, target, Defer, token, sha), "busy session should defer");
    Check(Restored() && !File.Exists(Backup(receipt)), "deferral retained the old program and staged download");
    Check(!await ReleaseInstaller.InstallAsync(candidate, target, async _ =>
    {
        using var refusing = Process.Start(new ProcessStartInfo(target, "--refuse")
        {
            CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden, UseShellExecute = false,
            RedirectStandardOutput = true
        })!;
        Check(await refusing.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(8)) == "ready" &&
            !refusing.HasExited && !running.HasExited, "both images should be mapped during handoff");
        return false;
    }, token, sha) && Restored(), "rollback should tolerate the child still releasing its image");
    await Reject<InvalidOperationException>(() => ReleaseInstaller.InstallAsync(candidate, target,
        _ => throw new IOException("simulated child exit"), token, sha));
    Check(Restored(), "failed handoff did not roll back");
    using var cancel = new CancellationTokenSource();
    await Reject<OperationCanceledException>(() => ReleaseInstaller.InstallAsync(candidate, target, _ =>
    {
        cancel.Cancel();
        return Task.FromCanceled<bool>(cancel.Token);
    }, cancel.Token, sha));
    Check(Restored(), "cancellation did not roll back");
    Check(await ReleaseInstaller.InstallAsync(candidate, target, value =>
    {
        receipt = value;
        return Task.FromResult(true);
    }, token, sha), "valid handoff");
    Check(Digest(target) == sha && Digest(Backup(receipt)) == original &&
        !File.Exists(candidate) && !running.HasExited, "successful handoff must keep the mapped backup");
}
finally
{
    running.StandardInput.Close();
    await running.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(8));
}
await ReleaseInstaller.CleanupPreviousAsync(target, null);
await ReleaseInstaller.CleanupPreviousAsync(target, "../" + receipt[3..]);
await ReleaseInstaller.CleanupPreviousAsync(target, receipt[..33] + new string('0', 64));
Check(File.Exists(Backup(receipt)) && Digest(target) == sha, "invalid receipt removed an unrelated file");
await ReleaseInstaller.CleanupPreviousAsync(target, receipt);
Check(!File.Exists(Backup(receipt)) && Digest(target) == sha, "cleanup did not remove only the named backup");
await WorkflowTests.RunAsync(self, target, Id, Check);
Console.WriteLine($"Installer checks passed: {checks}. Only test apphost copies were launched.");
