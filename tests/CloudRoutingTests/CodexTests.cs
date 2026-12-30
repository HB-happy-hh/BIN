using QuickTranslate;
using System.IO;
using System.Text;
using System.Text.Json;
using static QuickTranslate.CodexInstallation;

internal static class CodexTests
{
    internal static async Task Run(string dir, Action<bool, string> check, CancellationToken token)
    {
        var older = CliVersion("0.156.1");
        var newer = CliVersion("codex-cli 0.200.0-alpha.3+win32\r\n");
        check(older == new Version(0, 156, 1) && newer == new Version(0, 200, 0) &&
            CliVersion(null) == null && CliVersion("codex-cli unknown") == null, "CLI version parsing");
        check(PreferNewer("desktop", newer, "npm", older).SequenceEqual(["desktop", "npm"]) &&
            PreferNewer("desktop", older, "npm", newer).SequenceEqual(["npm", "desktop"]), "prefer the newer CLI");
        check(PreferNewer("desktop", null, null, null).SequenceEqual(["desktop"]) &&
            PreferNewer(null, null, "npm", null).SequenceEqual(["npm"]) &&
            !PreferNewer(null, null, null, null).Any(), "single or missing CLI");
        check(PreferNewer("desktop", null, "npm", newer).SequenceEqual(["desktop", "npm"]) &&
            PreferNewer("desktop", older, "npm", null).SequenceEqual(["desktop", "npm"]) &&
            PreferNewer("desktop", newer, "npm", newer).SequenceEqual(["desktop", "npm"]), "unknown or tied CLI versions");

        var mock = new Transcript();
        var http = new MockProvider();
        using var provider = new TranslationEngines(new ApiKeyStore(Path.Combine(dir, "not-configured")),
            new DeepSeekClient(http), codex: new CodexClient((_, blocked) =>
            {
                mock.Blocked = blocked;
                return mock;
            }));
        var prefs = new TranslationPreferences(ModelNames.Pro, ThinkingLevel.High, true);
        check(!prefs.CodexApproved && !provider.CodexReady && mock.Requests.Count == 0, "implicit Codex connection");
        await provider.ConnectCodexAsync(token);
        check(mock.Blocked.SequenceEqual(["demo"]) && mock.Methods.Count(m => m == "initialize") == 2, "MCP isolation");
        check(provider.CodexReady && !provider.Configured && provider.CodexModels.Length == 2 &&
            provider.CodexDefault == "codex:gpt-demo" && !mock.Methods.Contains("turn/start"), "catalog only");
        var cx = prefs.SelectModel(provider.CodexDefault);
        check(cx.CodexApproved && cx.IsCodex && cx.Thinking == ThinkingLevel.Medium &&
            !cx.ReadContext && ModelNames.Full(cx.Model) == "GPT Demo", "Codex defaults or context leak");
        check(ModelNames.Levels(cx.Model).Length == 5 && ModelNames.Levels(provider.CodexModels[1]).Length == 7 &&
            cx.WithThinking(ThinkingLevel.Ultra) == cx, "capability-driven options");
        var second = cx.WithThinking(ThinkingLevel.XHigh).SelectModel(provider.CodexModels[1]).WithThinking(ThinkingLevel.Ultra);
        var ds = second.SelectModel(second.RememberedModel(false));
        check(ds.Model == ModelNames.Pro && ds.ReadContext && ds.Thinking == ThinkingLevel.High &&
            !ds.IsCodex && ds.CodexApproved, "DeepSeek preferences lost on engine switch");
        var path = Path.Combine(dir, "codex-pref-test.txt");
        check(ds.Save(path) && TranslationPreferences.Load(path) == ds, "both engines did not roundtrip");
        var restored = TranslationPreferences.Load(path);
        check(restored.SelectModel(restored.RememberedModel(true)) == second &&
            second.SelectModel(cx.Model).Thinking == ThinkingLevel.XHigh, "model history lost");
        check(!second.WithoutDeepSeekContext().SelectModel(ModelNames.Pro).ReadContext,
            "DeepSeek rekey retained old cloud consent");
        check(cx.Save(path) && TranslationPreferences.Load(path) == cx, "active Codex choice lost on restart");
        File.WriteAllText(path, "models-v2\nFalse\ncodex:gpt-demo Medium\nend\n");
        check(!TranslationPreferences.Load(path).CodexApproved, "v2 file must not authorize Codex");

        async Task<string> Translate(TranslationPreferences opt, CancellationToken ct)
        {
            string source = "bank";
            var output = new StringBuilder();
            var context = TranslationStrategy.Reference(source, opt, "the river bank");
            await provider.TranslateAsync(opt, new TranslationPlan(Context: context), source,
                value => output.Append(value), _ => {}, ct);
            return output.ToString();
        }
        check(await Translate(cx, token) == "河岸" && mock.LastText == "bank", "stream leaked reasoning or context");
        check(mock.Methods.Count(m => m == "thread/start") == 1 && mock.Methods.Last() == "thread/unsubscribe" &&
            mock.ThreadSafe && mock.Effort == "medium", "thread isolation or effort selection");
        mock.Mode = "unphased";
        check(await Translate(cx with { CloudContext = true }, token) == "河岸" &&
            JsonDocument.Parse(mock.LastText).RootElement.GetProperty("context").GetString() == "the river bank" &&
            mock.Methods.Count(m => m == "thread/start") == 2, "legacy message phase or reference routing");
        foreach (var mode in new[] { "apiKey", "unsafe", "project", "tool", "quota", "partial", "empty" })
        {
            mock.Mode = mode;
            int before = mock.Methods.Count(m => m == "turn/start");
            try { await Translate(cx, token); throw new Exception("unsafe Codex result: " + mode); }
            catch (InvalidOperationException ex)
            {
                check(!ex.Message.Contains("private") && (mode != "quota" || ex.Message.Contains("额度")),
                    "provider details leaked or wrong error");
            }
            check(mock.Methods.Count(m => m == "turn/start") - before ==
                (mode is "apiKey" or "unsafe" or "project" ? 0 : 1), "unexpected source submission: " + mode);
        }
        mock.Mode = "pending";
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(token);
        Task pending = Translate(cx, cancel.Token);
        await mock.Waiting.Task.WaitAsync(token);
        cancel.Cancel();
        try { await pending; throw new Exception("uncancelled Codex response"); }
        catch (OperationCanceledException) { check(mock.Methods.Last() == "turn/interrupt", "missing interrupt"); }

        // Only a newly started transport can see the CLI upgrade.
        const string original = "codex:gpt-6-astra", added = "codex:gpt-6.3-astra";
        var previous = mock = new Transcript { Catalog = [("gpt-6-astra", "GPT-6")] };
        await provider.ConnectCodexAsync(token, interactive: false);
        check(provider.CodexModels.SequenceEqual([original]) && ModelNames.Full(original) == "GPT-6",
            "the old catalog must not advertise GPT-6.3");
        mock = new Transcript { Catalog = [("gpt-6-astra", "GPT-6"), ("gpt-6.3-astra", "GPT-6.3")] };
        await provider.ConnectCodexAsync(token, interactive: false);
        check(previous.Disposed && mock.Methods.Count(m => m == "initialize") == 1 &&
            !mock.Methods.Contains("turn/start") && provider.CodexModels.SequenceEqual([original, added]) &&
            ModelNames.Full(original) == "GPT-6" && ModelNames.Full(added) == "GPT-6.3",
            "refresh must restart the server and show both model identities");
        foreach (string id in new[] { added, original })
        {
            var result = await Translate(prefs.SelectModel(id), token);
            var thread = mock.Requests.Last(r => r.GetProperty("method").ValueEquals("thread/start"));
            check(result == "河岸" && thread.GetProperty("params").GetProperty("model").GetString() == id["codex:".Length..],
                "wrong model sent to thread/start for " + id);
        }
        check(http.Calls.Count == 0, "Codex fell back to DeepSeek");

        // A startup reconnect is never allowed to launch a browser. A manual
        // connection after consent can start only the managed ChatGPT flow.
        int opened = 0;
        var login = new Transcript { Mode = "login" };
        using var interactive = new CodexClient((_, servers) =>
        {
            login.Blocked = servers;
            return login;
        }, uri => { check(uri.Host == "auth.openai.com", "unexpected login host"); opened++; });
        try { await interactive.ConnectAsync(token, false); throw new Exception("signed-out background connection"); }
        catch (CodexFailure) { check(!login.Methods.Contains("account/login/start") && opened == 0, "background login"); }
        login.Mode = "invalidUrl";
        try { await interactive.ConnectAsync(token, true); throw new Exception("untrusted login URL accepted"); }
        catch (CodexFailure) { check(opened == 0, "opened untrusted authorization URL"); }
        login.Mode = "login";
        var available = await interactive.ConnectAsync(token, true);
        check(opened == 1 && available.Length == 2 && !login.Methods.Contains("turn/start"),
            "login must finish without a model request");
    }

    private sealed class Transcript : ICodexTransport
    {
        private readonly Queue<string> replies = new();
        internal List<JsonElement> Requests { get; } = [];
        internal IEnumerable<string> Methods => Requests.Select(r => r.GetProperty("method").GetString()!);
        internal string[] Blocked = [];
        internal (string Slug, string Name)[]? Catalog;
        internal string Mode = "normal", LastText = "", Effort = "";
        internal bool ThreadSafe, Disposed;
        internal TaskCompletionSource Waiting { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Exited => false;
        public void Dispose() { Disposed = true; replies.Clear(); }
        public async Task<string> ReceiveAsync(CancellationToken ct)
        {
            if (replies.TryDequeue(out var response)) return response;
            if (Mode != "pending") throw new EndOfStreamException();
            Waiting.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
            throw new OperationCanceledException(ct);
        }

        public Task SendAsync(string line, CancellationToken ct)
        {
            var request = JsonSerializer.Deserialize<JsonElement>(line);
            Requests.Add(request);
            var p = request.GetProperty("params");
            void Reply(object result) => replies.Enqueue(JsonSerializer.Serialize(new { id = request.GetProperty("id"), result }));
            void Emit(string method, object parameters) => replies.Enqueue(JsonSerializer.Serialize(new { method, @params = parameters }));
            switch (Methods.Last())
            {
                case "initialize": Reply(new { }); break;
                case "initialized": break;
                case "config/read":
                    Reply(new { config = new
                    {
                        model_provider = "openai", approval_policy = "never", sandbox_mode = "read-only",
                        web_search = "disabled", features = new { shell_tool = false, hooks = false, plugins = false },
                        mcp_servers = new { demo = new { enabled = Blocked.Length == 0 } }
                    } });
                    break;
                case "account/read":
                    if (Mode is "login" or "invalidUrl") Reply(new { account = (string?)null });
                    else Reply(new { account = new { type = Mode == "apiKey" ? "apiKey" : "chatgpt" } });
                    break;
                case "account/login/start":
                    Reply(new { type = "chatgpt", loginId = "test",
                        authUrl = Mode == "login" ? "https://auth.openai.com/oauth/authorize" : "https://other.invalid/" });
                    Mode = "normal";
                    Emit("account/login/completed", new { loginId = "test", success = true });
                    break;
                case "model/list":
                    bool second = p.GetProperty("cursor").ValueKind == JsonValueKind.String;
                    object Model(string slug, string[] levels, bool hidden = false, string name = "GPT Demo") => new
                    {
                        model = slug, displayName = name, hidden, isDefault = !second,
                        inputModalities = new[] { "text" }, defaultReasoningEffort = "medium",
                        supportedReasoningEfforts = levels.Select(reasoningEffort => new { reasoningEffort })
                    };
                    string[] standard = ["low", "medium", "high", "xhigh", "max"];
                    if (Catalog != null)
                    {
                        Reply(new { data = Catalog.Select(m => Model(m.Slug, standard, name: m.Name)) });
                        break;
                    }
                    object[] data = second ? [Model("gpt-extra", [..standard, "ultra", "persistent"])] :
                        [Model("gpt-demo", standard), Model("hide", standard, true), Model("../bad", standard)];
                    Reply(new { data, nextCursor = second ? null : "page2" });
                    break;
                case "thread/start":
                    ThreadSafe = p.GetProperty("ephemeral").GetBoolean() && p.GetProperty("sandbox").GetString() == "read-only" &&
                        p.GetProperty("environments").GetArrayLength() == 0 &&
                        !p.GetProperty("developerInstructions").GetString()!.Contains("bank");
                    Reply(new
                    {
                        thread = new { id = "thread", ephemeral = true }, cwd = p.GetProperty("cwd"),
                        model = p.GetProperty("model"), modelProvider = "openai", approvalPolicy = "never",
                        sandbox = new { type = "readOnly", networkAccess = Mode == "unsafe" },
                        instructionSources = Mode == "project" ? new[] { "private" } : []
                    });
                    break;
                case "turn/start":
                    LastText = p.GetProperty("input")[0].GetProperty("text").GetString()!;
                    Effort = p.GetProperty("effort").GetString()!;
                    ThreadSafe &= p.GetProperty("environments").GetArrayLength() == 0;
                    Reply(new { turn = new { id = "turn" } });
                    if (Mode == "pending") break;
                    if (Mode == "quota")
                    {
                        Emit("error", new { threadId = "thread", turnId = "turn",
                            error = new { message = "private", codexErrorInfo = "usageLimitExceeded" } });
                        break;
                    }
                    string? phase = Mode == "unphased" ? null : "final_answer";
                    Emit("item/completed", new { threadId = "thread", turnId = "turn",
                        item = new { type = "agentMessage", id = "prior", phase = "commentary", text = "private" } });
                    Emit("item/started", new { threadId = "thread", turnId = "turn",
                        item = new { type = Mode == "tool" ? "commandExecution" : "agentMessage", id = "answer", phase } });
                    Emit("item/agentMessage/delta", new { threadId = "other", turnId = "t", itemId = "answer", delta = "private" });
                    Emit("item/agentMessage/delta", new { threadId = "thread", turnId = "turn", itemId = "answer", delta = "河" });
                    if (Mode != "partial")
                        Emit("item/completed", new { threadId = "thread", turnId = "turn",
                            item = new { type = "agentMessage", id = "answer", phase, text = Mode == "empty" ? "" : "河岸" } });
                    Emit("turn/completed", new { threadId = "thread", turn = new { id = "turn", status = "completed" } });
                    break;
                case "thread/unsubscribe": Reply(new { status = "unsubscribed" }); break;
                case "turn/interrupt": break;
                default: throw new Exception("unexpected RPC");
            }
            return Task.CompletedTask;
        }
    }
}
