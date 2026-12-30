using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace QuickTranslate;

internal static class CodexInstallation
{
    // Look up the registered package for this user. The installation path changes
    // with each desktop update and need not be on PATH in a tray-launched process.
    private const string Family = "OpenAI.Codex_2p2nqsd0c76g0";
    private const int MoreData = 122;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetPackagesByPackageFamily(string family, ref uint count, [Out] nint[]? names,
        ref uint characters, nint buffer);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetPackagePathByFullName(string fullName, ref uint length, [Out] char[]? path);

    private static string? DesktopExecutable()
    {
        if (!OperatingSystem.IsWindows()) return null;
        uint count = 0, characters = 0;
        if (GetPackagesByPackageFamily(Family, ref count, null, ref characters, 0) != MoreData ||
            count is 0 or > 128 || characters is 0 or > 65536) return null;
        var names = new nint[count];
        var buffer = Marshal.AllocHGlobal((int)characters * sizeof(char));
        try
        {
            if (GetPackagesByPackageFamily(Family, ref count, names, ref characters, buffer) != 0) return null;
            for (int i = 0; i < count; i++)
            {
                if (Marshal.PtrToStringUni(names[i]) is not string name) continue;
                uint length = 0;
                if (GetPackagePathByFullName(name, ref length, null) != MoreData || length is 0 or > 32768) continue;
                var path = new char[length];
                if (GetPackagePathByFullName(name, ref length, path) != 0) continue;
                string executable = Path.Combine(new string(path).TrimEnd('\0'), @"app\resources\codex.exe");
                if (File.Exists(executable)) return executable;
            }
        }
        finally { Marshal.FreeHGlobal(buffer); }
        return null;
    }

    internal static Version? CliVersion(string? value)
    {
        const string prefix = "codex-cli ";
        if (value == null) return null;
        string version = value.Trim();
        if (version.StartsWith(prefix, StringComparison.Ordinal)) version = version[prefix.Length..];
        return Version.TryParse(version.Split('-', '+')[0], out var parsed) && parsed.Build >= 0 ? parsed : null;
    }

    private static Version? NpmVersion(string root)
    {
        try
        {
            using var file = File.OpenRead(Path.Combine(root, "package.json"));
            if (file.Length > 65536) return null;
            using var package = JsonDocument.Parse(file);
            var data = package.RootElement;
            return CodexClient.Str(data, "name") == "@openai/codex" ? CliVersion(CodexClient.Str(data, "version")) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    // The desktop package version is not a CLI version. Probe only its registered
    // native executable; never launch arbitrary PATH entries to rank candidates.
    private static Version? DesktopVersion(string executable)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo(executable, "--version")
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
                RedirectStandardError = true, WorkingDirectory = Path.GetDirectoryName(executable)!
            });
            if (process == null || !process.WaitForExit(2500) || process.ExitCode != 0) return null;
            return CliVersion(process.StandardOutput.ReadLine());
        }
        catch (Exception e) when (e is IOException or Win32Exception or InvalidOperationException) { return null; }
    }

    internal static IEnumerable<string> PreferNewer(string? desktop, Version? desktopVersion,
        string? npm, Version? npmVersion)
    {
        // Prefer the registered desktop build on a tie or inconclusive metadata.
        var (first, second) = desktopVersion != null && npmVersion > desktopVersion
            ? (npm, desktop) : (desktop, npm);
        if (first != null) yield return first;
        if (second != null) yield return second;
    }

    internal static IEnumerable<string> Candidates()
    {
        string? desktop = DesktopExecutable();
        string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            @"npm\node_modules\@openai\codex");
        var packages = new[] { Path.Combine(root, @"node_modules\@openai\codex-win32-x64"), root };
        var npm = packages.SelectMany(folder => new[] { @"bin\codex.exe", @"codex\codex.exe" }
            .Select(file => Path.Combine(folder, @"vendor\x86_64-pc-windows-msvc", file))).FirstOrDefault(File.Exists);
        var npmVersion = npm != null && desktop != null ? NpmVersion(root) : null;
        var bundledVersion = npmVersion != null ? DesktopVersion(desktop!) : null;
        foreach (var candidate in PreferNewer(desktop, bundledVersion, npm, npmVersion)) yield return candidate;
        foreach (string entry in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'))
        {
            var dir = entry.Trim(' ', '"');
            if (!Path.IsPathFullyQualified(dir)) continue;
            string executable = Path.Combine(dir, "codex.exe");
            if (File.Exists(executable)) { yield return executable; yield break; }
        }
    }
}
