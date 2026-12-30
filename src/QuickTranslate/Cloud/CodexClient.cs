using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace QuickTranslate;

// One client owns one stdio session. The UI has a single active translation;
// queue model refreshes behind it rather than mixing two readers on the pipe.
internal sealed class CodexClient : ICodexClient
{
    private readonly string workspace;
    private readonly Func<string, string[], ICodexTransport> start;
    private readonly Action<Uri> openLogin;
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly CancellationTokenSource shutdown = new();
    private ICodexTransport? transport;
    private int id;
    private bool hasAccount;
    private string? account;
    private string[] blocked = [];

    internal CodexClient(Func<string, string[], ICodexTransport>? start = null,
        Action<Uri>? openLogin = null, string? workspace = null)
    {
        this.workspace = workspace ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "QuickTranslate", "CodexWorkspace");
        this.start = start ?? ((cwd, servers) => new CodexProcess(cwd, servers));
        this.openLogin = openLogin ?? (uri =>
        {
            using var browser = Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
        });
    }

    internal static string? Str(JsonElement obj, string key) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(key, out var v)
            && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    internal static JsonElement Field(JsonElement obj, string key) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(key, out var v) ? v : default;

    private static CodexFailure Unsupported() =>
        new("本机 Codex 无法建立隔离的翻译会话，请更新 Codex CLI 后重试。");

    private async Task<T> Run<T>(Func<CancellationToken, Task<T>> action, int seconds,
        CancellationToken token, bool login = false, bool refresh = false)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token, shutdown.Token);
        var ct = timeout.Token;
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            timeout.CancelAfter(TimeSpan.FromSeconds(seconds));
            return await Task.Run(async () =>
            {
                // Refreshing the catalog must also pick up newly installed CLI builds.
                // The gate guarantees there is no active translation to interrupt.
                if (refresh) Close();
                await PrepareAsync(ct, login);
                return await action(ct);
            }, ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Close();
            token.ThrowIfCancellationRequested();
            shutdown.Token.ThrowIfCancellationRequested();
            // Never propagate protocol messages, paths, tool arguments or provider error bodies to the UI.
            if (ct.IsCancellationRequested)
                throw new InvalidOperationException("Codex 响应超时，请稍后重试。");
            if (e is CodexFailure) throw;
            throw new InvalidOperationException("无法连接本机 Codex，请检查安装、登录和网络后重试。");
        }
        finally
        {
            if (shutdown.IsCancellationRequested) Close();
            gate.Release();
        }
    }

    private async Task SendAsync(object message, CancellationToken ct) =>
        await transport!.SendAsync(JsonSerializer.Serialize(message), ct).ConfigureAwait(false);

    private async Task<JsonElement> ReceiveAsync(CancellationToken ct)
    {
        var line = await transport!.ReceiveAsync(ct).ConfigureAwait(false);
        if (line.Length > 4 * 1024 * 1024) throw Unsupported();
        var msg = JsonSerializer.Deserialize<JsonElement>(line);
        if (msg.TryGetProperty("method", out _) && msg.TryGetProperty("id", out _))
            throw new CodexFailure("翻译会话请求了外部工具，已停止本次翻译。");
        return msg;
    }

    private async Task<JsonElement> CallAsync(string method, object parameters, CancellationToken ct,
        Action<JsonElement>? notification = null)
    {
        int expected = ++id;
        await SendAsync(new { id = expected, method, @params = parameters }, ct);
        while (true)
        {
            var msg = await ReceiveAsync(ct);
            if (msg.TryGetProperty("id", out var reply))
            {
                if (reply.GetInt32() != expected) throw Unsupported();
                if (msg.TryGetProperty("error", out var error))
                    throw method == "thread/start" ? Unsupported() : Failure(error);
                return msg.GetProperty("result");
            }
            notification?.Invoke(msg);
        }
    }

    private static string[] EnabledMcp(JsonElement config)
    {
        var servers = Field(config, "mcp_servers");
        if (servers.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined) return [];
        return servers.EnumerateObject().Where(p => Field(p.Value, "enabled").ValueKind != JsonValueKind.False)
            .Select(p => p.Name).ToArray();
    }

    private async Task PrepareAsync(CancellationToken ct, bool login)
    {
        if (transport?.Exited == true) Close();
        for (var attempt = 0; attempt < 2; attempt++)
        {
            if (transport == null)
            {
                transport = start(workspace, blocked);
                await CallAsync("initialize", new
                {
                    clientInfo = new { name = "bin_translate", title = "BIN", version = typeof(CodexClient).Assembly.GetName().Version!.ToString(3) },
                    capabilities = new { experimentalApi = true }
                }, ct);
                await SendAsync(new { method = "initialized", @params = new { } }, ct);
            }
            var config = (await CallAsync("config/read", new { cwd = workspace, includeLayers = false }, ct))
                .GetProperty("config");
            var servers = EnabledMcp(config);
            if (servers.Length != 0)
            {
                if (attempt != 0 || servers.Length > 128) throw Unsupported();
                blocked = blocked.Union(servers).ToArray();
                Close();
                continue;
            }
            var features = Field(config, "features");
            if (Str(config, "model_provider") != "openai" || Str(config, "sandbox_mode") != "read-only" ||
                Str(config, "web_search") != "disabled" || Str(config, "approval_policy") != "never" ||
                CodexProcess.Disabled.Any(f => Field(features, f).ValueKind == JsonValueKind.True) ||
                Field(features, "shell_tool").ValueKind != JsonValueKind.False ||
                Field(features, "hooks").ValueKind != JsonValueKind.False ||
                Field(features, "plugins").ValueKind != JsonValueKind.False ||
                Field(config, "notify") is { ValueKind: JsonValueKind.Array } notify && notify.GetArrayLength() != 0)
                throw Unsupported();
            await CheckAccount(ct, login);
            return;
        }
        throw Unsupported();
    }

    private async Task CheckAccount(CancellationToken ct, bool login = false)
    {
        var result = await CallAsync("account/read", new { refreshToken = false }, ct);
        var user = Field(result, "account");
        if (Str(user, "type") == "apiKey")
            throw new CodexFailure("Codex 当前使用 API Key。请先在 Codex CLI 中改用 ChatGPT 登录。", reconnect: true);
        if (login && user.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            await LoginAsync(ct);
            await CheckAccount(ct);
            return;
        }
        if (Str(user, "type") != "chatgpt")
            throw new CodexFailure("请打开设置，重新选择 Codex 并完成 ChatGPT 登录。", reconnect: true);
        var identity = Str(user, "email");
        if (hasAccount && identity != account)
        {
            hasAccount = false;
            throw new CodexFailure("Codex 账号已更换，请重新连接后再翻译。", reconnect: true);
        }
        account = identity;
        hasAccount = true;
    }

    private async Task LoginAsync(CancellationToken ct)
    {
        var flow = await CallAsync("account/login/start", new { type = "chatgpt" }, ct);
        var loginId = Str(flow, "loginId") ?? throw Unsupported();
        if (Str(flow, "type") != "chatgpt" ||
            !Uri.TryCreate(Str(flow, "authUrl"), UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort || uri.UserInfo.Length != 0 ||
            uri.IdnHost is not ("auth.openai.com" or "chatgpt.com"))
            throw new CodexFailure("Codex 登录地址无效，已取消连接。");
        ct.ThrowIfCancellationRequested();
        openLogin(uri);
        while (true)
        {
            var notice = await ReceiveAsync(ct);
            var data = Field(notice, "params");
            if (Str(notice, "method") != "account/login/completed" || Str(data, "loginId") != loginId) continue;
            if (Field(data, "success").ValueKind != JsonValueKind.True)
                throw new CodexFailure("未完成 ChatGPT 登录，请重新选择 Codex。");
            return;
        }
    }

    public Task<CodexModel[]> ConnectAsync(CancellationToken token, bool interactive) =>
        Run(async ct =>
        {
            var models = new Dictionary<string, CodexModel>(StringComparer.Ordinal);
            string? cursor = null;
            for (int page = 0; page < 16; page++)
            {
                var listing = await CallAsync("model/list", new { cursor, limit = 100, includeHidden = false }, ct);
                foreach (var item in listing.GetProperty("data").EnumerateArray())
                {
                    string? slug = Str(item, "model") ?? Str(item, "id");
                    string key = ModelNames.CodexPrefix + slug;
                    if (!ModelNames.IsCodexId(key) || Field(item, "hidden").ValueKind == JsonValueKind.True ||
                        Field(item, "inputModalities") is { ValueKind: JsonValueKind.Array } inputs &&
                            !inputs.EnumerateArray().Any(x => x.ValueEquals("text"))) continue;
                    var levels = new List<ThinkingLevel>();
                    foreach (var effort in item.GetProperty("supportedReasoningEfforts").EnumerateArray())
                        if (ModelNames.TryEffort(Str(effort, "reasoningEffort"), out var value) && !levels.Contains(value))
                            levels.Add(value);
                    if (levels.Count == 0) continue;
                    if (!ModelNames.TryEffort(Str(item, "defaultReasoningEffort"), out var preferred) ||
                        !levels.Contains(preferred)) preferred = levels[0];
                    var label = Str(item, "displayName");
                    if (string.IsNullOrWhiteSpace(label) || label.Length > 96 || label.Any(char.IsControl))
                        label = slug!;
                    models.TryAdd(key, new(key, label, levels.ToArray(), preferred,
                        Field(item, "isDefault").ValueKind == JsonValueKind.True));
                }
                cursor = Str(listing, "nextCursor");
                if (string.IsNullOrEmpty(cursor)) return models.Values.ToArray();
            }
            throw Unsupported();
        }, interactive ? 180 : 35, token, interactive, refresh: true);

    public Task TranslateAsync(string model, ThinkingLevel level, string instructions, string source,
        Action<string> delta, CancellationToken token)
    {
        if (!ModelNames.IsCodexId(model) || !ModelNames.Levels(model).Contains(level) ||
            string.IsNullOrWhiteSpace(source) || source.Length > 16384)
            throw new CodexFailure("请检查 Codex 模型、思考强度和原文。");
        return Run(async ct =>
        {
            string slug = model[ModelNames.CodexPrefix.Length..];
            var opened = await CallAsync("thread/start", new
            {
                model = slug, modelProvider = "openai", allowProviderModelFallback = false,
                cwd = workspace, ephemeral = true, approvalPolicy = "never", sandbox = "read-only",
                runtimeWorkspaceRoots = new[] { workspace }, environments = Array.Empty<object>(),
                baseInstructions = "You are a translation engine. Return only the translation. Never call tools.",
                developerInstructions = instructions
            }, ct);
            var sandbox = Field(opened, "sandbox");
            var thread = Field(opened, "thread");
            if (Str(opened, "modelProvider") != "openai" || Str(opened, "model") != slug ||
                Str(opened, "approvalPolicy") != "never" || Str(sandbox, "type") != "readOnly" ||
                Field(sandbox, "networkAccess").ValueKind == JsonValueKind.True ||
                Field(thread, "ephemeral").ValueKind != JsonValueKind.True ||
                !string.Equals(Str(opened, "cwd"), workspace, StringComparison.OrdinalIgnoreCase) ||
                Field(opened, "instructionSources") is not { ValueKind: JsonValueKind.Array } sources ||
                sources.GetArrayLength() != 0) throw Unsupported();

            // Final check immediately before handing over the selection. No implicit retries.
            await CheckAccount(ct);
            var threadId = Str(thread, "id") ?? throw Unsupported();
            var reader = new CodexTurn(threadId, delta);
            string? turnId = null;
            try
            {
                var started = await CallAsync("turn/start", new
                {
                    threadId, input = new[] { new { type = "text", text = source } },
                    effort = ModelNames.EffortName(level), environments = Array.Empty<object>(),
                    sandboxPolicy = new { type = "readOnly", networkAccess = false },
                    runtimeWorkspaceRoots = new[] { workspace }
                }, ct, reader.Accept);
                turnId = Str(Field(started, "turn"), "id") ?? throw Unsupported();
                reader.SetTurn(turnId);
                while (!reader.Done) reader.Accept(await ReceiveAsync(ct));
                reader.Finish();
            }
            catch
            {
                if (turnId != null && !reader.Done)
                {
                    try
                    {
                        using var stop = new CancellationTokenSource(TimeSpan.FromMilliseconds(750));
                        await SendAsync(new { id = ++id, method = "turn/interrupt", @params = new { threadId, turnId } }, stop.Token);
                    }
                    catch (Exception e) when (e is not OutOfMemoryException) { }
                }
                throw;
            }
            // Unsubscribe cannot turn a successfully completed translation into a failed request.
            try
            {
                using var release = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                await CallAsync("thread/unsubscribe", new { threadId }, release.Token);
            }
            catch (Exception e) when (e is not OutOfMemoryException) { Close(); }
            return true;
        }, 150, token);
    }

    internal static CodexFailure Failure(JsonElement error)
    {
        var info = Field(error, "codexErrorInfo");
        var reason = info.ValueKind == JsonValueKind.String ? info.GetString() : "";
        return new CodexFailure(reason switch
        {
            "usageLimitExceeded" => "Codex 额度已用尽，请等额度恢复后再试。",
            "unauthorized" => "请在设置中重新选择 Codex，完成 ChatGPT 登录。",
            "contextWindowExceeded" => "原文过长，请分段翻译。",
            "modelNotFound" => "模型不可用，请在设置中刷新模型。",
            _ => "Codex 未能完成请求，请检查连接和账号额度后重试。"
        }, reconnect: reason is "unauthorized" or "modelNotFound");
    }

    private void Close()
    {
        transport?.Dispose();
        transport = null;
    }

    public void Dispose()
    {
        shutdown.Cancel();
        if (!gate.Wait(0)) return;
        try { Close(); }
        finally { gate.Release(); }
    }
}

internal sealed class CodexFailure(string message, bool reconnect = false) : InvalidOperationException(message)
{
    internal bool Reconnect { get; } = reconnect;
}
