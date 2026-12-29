using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace QuickTranslate;

// A private stdio child. BIN never attaches to the user's desktop server, copies
// tokens or puts a selection on the command line. EOF ends this instance only.
internal interface ICodexTransport : IDisposable
{
    Task SendAsync(string line, CancellationToken token);
    Task<string> ReceiveAsync(CancellationToken token);
    bool Exited { get; }
}

internal sealed class CodexProcess : ICodexTransport
{
    private readonly Process child;
    internal static readonly string[] Disabled =
    [
        "shell_tool", "shell_snapshot", "apps", "plugins", "hooks", "memories", "multi_agent",
        "multi_agent_v2", "remote_plugin", "view_image", "image_generation", "browser_use",
        "computer_use", "code_mode", "js_repl", "skill_mcp_dependency_install", "goals",
        "skill_search", "request_permissions_tool", "tool_suggest", "tool_search",
        "default_mode_request_user_input", "sleep_tool", "current_time_reminder"
    ];

    internal static string Executable()
    {
        // npm's codex.cmd and codex.ps1 both wrap this native executable.
        string npm = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            @"npm\node_modules\@openai\codex");
        var candidates = new List<string>();
        foreach (var folder in new[] { Path.Combine(npm, @"node_modules\@openai\codex-win32-x64"), npm })
            foreach (string suffix in new[] { @"bin\codex.exe", @"codex\codex.exe" })
                candidates.Add(Path.Combine(folder, @"vendor\x86_64-pc-windows-msvc", suffix));
        foreach (string folder in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'))
        {
            var dir = folder.Trim(' ', '"');
            if (Path.IsPathFullyQualified(dir)) candidates.Add(Path.Combine(dir, "codex.exe"));
        }
        return candidates.FirstOrDefault(File.Exists) ??
            throw new CodexFailure("未找到 Codex CLI。请安装 Codex CLI 后重新选择 Codex。");
    }

    internal static ProcessStartInfo StartInfo(string executable, string workspace, string[] mcpNames)
    {
        var start = new ProcessStartInfo(executable)
        {
            WorkingDirectory = workspace, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = new UTF8Encoding(false, true)
        };
        // In particular, do not inherit an API key, alternate endpoint or a parent Codex thread.
        foreach (string name in start.Environment.Keys.ToArray())
            if (name.StartsWith("OPENAI_", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("CHATGPT_", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("CODEX_", StringComparison.OrdinalIgnoreCase) &&
                    !name.Equals("CODEX_HOME", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("RUST_", StringComparison.OrdinalIgnoreCase))
                start.Environment.Remove(name);
        // Global AGENTS instructions are still injected with project_doc_max_bytes=0.
        // Keep Codex-managed login in a separate profile in that case. Never copy auth.json.
        string normalHome = Environment.GetEnvironmentVariable("CODEX_HOME")
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");
        string isolated = Path.Combine(workspace, "..", "CodexProfile");
        if (Directory.Exists(isolated) || !Path.IsPathFullyQualified(normalHome) ||
            File.Exists(Path.Combine(normalHome, "AGENTS.md")) ||
            File.Exists(Path.Combine(normalHome, "AGENTS.override.md")))
            start.Environment["CODEX_HOME"] = Directory.CreateDirectory(Path.GetFullPath(isolated)).FullName;
        start.ArgumentList.Add("app-server");
        start.ArgumentList.Add("--stdio");
        void Set(string pair) { start.ArgumentList.Add("-c"); start.ArgumentList.Add(pair); }
        foreach (var feature in Disabled) Set($"features.{feature}=false");
        foreach (var setting in new[]
        {
            "model_provider=\"openai\"", "web_search=\"disabled\"", "sandbox_mode=\"read-only\"",
            "approval_policy=\"never\"", "history.persistence=\"none\"", "notify=[]",
            "memories.use_memories=false", "memories.generate_memories=false",
            "project_doc_max_bytes=0", "include_environment_context=false", "include_apps_instructions=false",
            "include_permissions_instructions=false", "include_collaboration_mode_instructions=false",
            "skills.include_instructions=false", "skills.bundled.enabled=false",
            "features.skip_host_skill_discovery=true", "allow_login_shell=false",
            "shell_environment_policy.inherit=\"none\"", "analytics.enabled=false",
            "tools.experimental_request_user_input.enabled=false", "tools.update_plan.enabled=false",
            "check_for_update_on_startup=false"
        }) Set(setting);
        // Empty TOML tables merge with user config. Disable each configured server by name.
        if (mcpNames.Length > 0)
        {
            string overrides = string.Join(",", mcpNames.Select(name =>
                JsonSerializer.Serialize(name) + "={enabled=false}"));
            Set("mcp_servers={" + overrides + "}");
        }
        return start;
    }

    internal CodexProcess(string workspace, string[] disabledMcp)
        : this(StartInfo(Executable(), workspace, disabledMcp)) { }

    internal CodexProcess(ProcessStartInfo start)
    {
        Directory.CreateDirectory(start.WorkingDirectory);
        child = Process.Start(start)
            ?? throw new InvalidOperationException("无法启动本机 Codex。");
        child.StandardInput.NewLine = "\n";
        child.StandardInput.AutoFlush = true;
        // Drain diagnostics without logging user content or allowing stderr to block the child.
        _ = DrainAsync(child.StandardError.BaseStream);
    }

    private static async Task DrainAsync(Stream stream)
    {
        try { await stream.CopyToAsync(Stream.Null).ConfigureAwait(false); }
        catch (Exception e) when (e is IOException or ObjectDisposedException) { }
    }

    public bool Exited => child.HasExited;
    public Task SendAsync(string line, CancellationToken token) =>
        child.StandardInput.WriteLineAsync(line.AsMemory(), token);
    public async Task<string> ReceiveAsync(CancellationToken token) =>
        await child.StandardOutput.ReadLineAsync().WaitAsync(token).ConfigureAwait(false) ?? throw new EndOfStreamException();

    public void Dispose()
    {
        try { child.StandardInput.Close(); }
        catch (Exception e) when (e is IOException or ObjectDisposedException) { }
        child.Dispose();
    }
}
