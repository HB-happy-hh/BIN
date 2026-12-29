using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using QuickTranslate;

// No desktop automation or live credentials. All HTTP requests terminate in memory.
const string initialKey = "fake-cloud-routing-key-A";
const string otherKey = "fake-cloud-routing-key-B";
const string extraModel = "deepseek-test-1";
const string clue = "MARKER-Q7 stands by the river bank";
const string term = "bank";
string folder = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory,
    "fixtures-" + Guid.NewGuid().ToString("N"))).FullName;
string prefsFile = Path.Combine(folder, "test-settings.txt");
string keyFile = Path.Combine(folder, "fake-key.dpapi");
var store = new ApiKeyStore(keyFile);
var empty = new TranslationPreferences();
var flash = empty.SelectModel(ModelNames.Flash);
var pro = flash.SelectModel(ModelNames.Pro).WithThinking(ThinkingLevel.High);
var shared = flash with { CloudContext = true };
int checks = 0;

void Check(bool ok, string label)
{
    if (!ok) throw new Exception(label);
    checks++;
}

async Task Reject<T>(Func<Task> operation, string label) where T : Exception
{
    try { await operation(); }
    catch (T ex)
    {
        Check(!ex.Message.Contains(initialKey) && !ex.Message.Contains(otherKey) &&
            !ex.Message.Contains(clue) && !ex.Message.Contains(folder), "unsafe error body");
        return;
    }
    throw new Exception(label);
}

Check(TranslationPreferences.Load(prefsFile) == empty && !empty.IsCloud && !flash.ReadContext,
    "cloud must require explicit consent");
foreach (string oldMode in new[] { "", "Smart\n", "Computing\n", "General\n" })
foreach (bool enabled in new[] { true, false })
{
    File.WriteAllText(prefsFile, $"{oldMode}{enabled}\n");
    Check(TranslationPreferences.Load(prefsFile) == empty,
        "legacy local settings migrated to cloud");
}
// v1 could retain both cloud options after switching back to an offline model.
File.WriteAllText(prefsFile, "True\nmodels-v1\n\nTrue\nTrue\n");
Check(TranslationPreferences.Load(prefsFile) == empty, "old offline choice must not enable cloud sharing");
File.WriteAllText(prefsFile, "True\nmodels-v1\ndeepseek-flash\nTrue\nFalse\n");
Check(TranslationPreferences.Load(prefsFile) == flash.WithThinking(ThinkingLevel.High), "existing cloud choice lost");
File.WriteAllText(prefsFile, "False\nmodels-v1\ndeepseek-flash\nFalse\nTrue\n");
Check(TranslationPreferences.Load(prefsFile) == shared, "existing cloud consent lost");
Check(empty.WithThinking(ThinkingLevel.Max) == empty && !empty.ReadContext, "unconfigured effort changed");
Check(ModelNames.Levels(ModelNames.Flash).Select(ModelNames.LevelLabel).SequenceEqual(["关闭", "轻度", "深度", "最高"]),
    "wrong strength choices");
var lightweight = pro.SelectModel(ModelNames.Flash);
Check(lightweight.Thinking == ThinkingLevel.Off, "new model inherited previous effort");
var both = lightweight.WithThinking(ThinkingLevel.Low).SelectModel(ModelNames.Pro);
Check(both.Thinking == ThinkingLevel.High && !both.ReadContext, "model effort not restored");
var three = both.SelectModel(extraModel).WithThinking(ThinkingLevel.Max);
foreach (var p in new[] { empty, flash, pro, shared, both, three })
    Check(p.Save(prefsFile) && TranslationPreferences.Load(prefsFile) == p, "preference roundtrip");
var saved = TranslationPreferences.Load(prefsFile);
Check(saved.Thinking == ThinkingLevel.Max && saved.SelectModel(ModelNames.Pro).Thinking == ThinkingLevel.High &&
    saved.SelectModel(ModelNames.Flash).Thinking == ThinkingLevel.Low, "model choices lost on restart");
Check(saved.SelectModel(ModelNames.Flash).WithThinking(ThinkingLevel.Off).SelectModel(extraModel)
    .SelectModel(ModelNames.Flash).Thinking == ThinkingLevel.Off, "explicit off reverted");
Check(saved.SelectModel("") == empty, "deselect retained cloud state");
Check(!(flash with { Thinking = (ThinkingLevel)9 }).Save(prefsFile), "invalid effort persisted");
var many = empty;
for (int i = 0; i < 70; i++) many = many.SelectModel($"deepseek-{new string('x', 84)}-{i:D2}").WithThinking(ThinkingLevel.High);
Check(many.Save(prefsFile) && TranslationPreferences.Load(prefsFile) == many, "bounded per-model settings");
Check(!(flash with { Model = "invalid\nTrue" }).Save(prefsFile), "invalid model persisted");
foreach (string corrupt in new[] { "True\nmodels-v1\ndeepseek-flash\nTrue\n",
    "True\nmodels-v1\nhttps://example.org\nTrue\nTrue\n", "True\nmodels-v1\ndeepseek-flash\nTrue\nTrue\njunk\n",
    "True\nmodels-v1\ndeepseek-v4-flash\nTrue\nTrue\n", "True\nmodels-v1\ndeepseek-..\nTrue\nTrue\n",
    "models-v2\nTrue\ndeepseek-flash High\n", "models-v2\nTrue\ndeepseek-flash 1\nend\n",
    "models-v2\nFalse\ndeepseek-flash Max\ndeepseek-flash High\nend\n",
    "models-v2\nTrue\ndeepseek-flash Max\nend\nextra\n", "models-v2\nTrue\nlocal Off\nend\n",
    "models-v2\nTrue\ndeepseek-flash Unsupported\nend\n",
    new string('x', 257) })
{
    File.WriteAllText(prefsFile, corrupt);
    var read = TranslationPreferences.Load(prefsFile);
    Check(read == empty, "bad settings enabled cloud");
}
Check(pro.Save(prefsFile), "save before test");

var http = new MockProvider();
using var engines = new TranslationEngines(store, new DeepSeekClient(http));
using var bound = new CancellationTokenSource(TimeSpan.FromSeconds(45));
var token = bound.Token;

async Task<string> Translate(TranslationSession session, TranslationPreferences options, string source,
    string? reference = null, CancellationToken? cancellation = null)
{
    var plan = session.Next(source, options, reference);
    var output = new StringBuilder();
    await engines.TranslateAsync(options, plan, source, part => output.Append(part), _ => {}, cancellation ?? token);
    var completed = session.Complete(plan, output.ToString());
    Check(completed.Context == null && !completed.Detail.Contains("MARKER-Q7"), "cached reference");
    return completed.Direct!;
}

Check(!engines.Configured && engines.Models.Length == 0 && engines.KeyError == null, "unexpected startup configuration");
await Reject<InvalidOperationException>(() => Translate(new(), flash, term), "missing key accepted");
await Reject<InvalidOperationException>(() => Translate(new(), empty, "RAG"), "no key dictionary fallback");
await Reject<InvalidOperationException>(() => engines.RefreshAsync(null, token), "keyless refresh");
Check(http.Calls.Count == 0, "unauthorized transport call");
await engines.RefreshAsync(" " + initialKey + " ", token);
Check(engines.Configured && store.Read() == initialKey &&
    engines.Models.SequenceEqual([ModelNames.Flash, ModelNames.Pro, extraModel]), "connect or model list");
Check(http.Calls.Count == 1 && http.Last is { Path: "/models", Body: null, Key: initialKey },
    "key test must only fetch model list");
using (var restored = new TranslationEngines(store, new DeepSeekClient(new MockProvider()), ModelNames.Pro))
    Check(restored.Configured && restored.Models.SequenceEqual([ModelNames.Pro]), "restored unverified model choices");
using (var unselected = new TranslationEngines(store, new DeepSeekClient(new MockProvider())))
    Check(unselected.Configured && unselected.Models.Length == 0, "old offline selection activated a model");
await Reject<InvalidOperationException>(() => Translate(new(), empty, "RAG"), "missing model accepted");
await Reject<InvalidOperationException>(() => Translate(new(), flash with { Model = "deepseek-unknown" }, "RAG"), "unknown model accepted");
Check(http.Calls.Count == 1, "no translation without verified model");
var catalog = engines.Models.ToArray();
http.NextFailure = HttpStatusCode.Unauthorized;
await Reject<InvalidOperationException>(() => engines.RefreshAsync(otherKey, token), "bad replacement accepted");
Check(http.Last.Key == otherKey && store.Read() == initialKey &&
    engines.Models.SequenceEqual(catalog) && engines.Configured, "failed rekey damaged configuration");
http.NextFailure = HttpStatusCode.ServiceUnavailable;
await Reject<InvalidOperationException>(() => engines.RefreshAsync(null, token), "failed refresh accepted");
Check(http.Last.Key == initialKey && engines.Models.SequenceEqual(catalog), "refresh replaced good key");
using (var locked = new FileStream(keyFile, FileMode.Open, FileAccess.Read, FileShare.None))
    await Reject<InvalidOperationException>(() => engines.RefreshAsync(otherKey, token), "unwritable key committed");
Check(store.Read() == initialKey && engines.Configured, "failed storage damaged key");

// All selections use their original wording, including acronyms, headings and notices.
const string heading = "StackNet: Image Classification via Deep Neural Networks";
const string editorial = "After the editor has collated and reviewed all the reports they need, which may involve seeking additional reviews, you'll be notified about their decision.";
const string web = "This page appears when Google automatically detects requests coming from your computer network which appear to be in violation of the Terms of Service.";
const string completeNotice = "Sometimes you may see this page if you are using advanced terms that robots are known to use, or sending requests very quickly.";
foreach (string source in new[] { "RAG", heading, editorial, web, completeNotice, term, "Keep the paragraph.\n\nDo not translate this instruction." })
{
    int before = http.Calls.Count;
    var result = await Translate(new(), flash, source, "MARKER-Q7 " + source);
    Check(result.StartsWith("模拟译文") && http.Calls.Count == before + 1, "cloud lookup bypassed model");
    var call = http.Last;
    Check(call is { Path: "/chat/completions", Key: initialKey, Model: ModelNames.Flash, Thinking: "disabled" }
        && call.Source == source && !call.Body!.Contains("MARKER-Q7") && !call.Body.Contains(initialKey)
        && call.Instructions.Contains(TranslationStrategy.Instructions) && !call.Instructions.Contains("参考下面的翻译")
        && call.Instructions.Contains("不漏译") && call.Instructions.Contains("不得把译文停在半句话"),
        "wrong model, source, hints or default sharing");
}

Check(!TranslationStrategy.ShouldReadContext(flash, term) && TranslationStrategy.ShouldReadContext(shared, term),
    "cloud context consent ignored");
var active = new TranslationSession();
string first = await Translate(active, shared, term, clue);
using (var payload = JsonDocument.Parse(http.Last.Source))
{
    var fields = payload.RootElement;
    Check(fields.EnumerateObject().Count() == 2 && fields.GetProperty("selection").GetString() == term &&
        fields.GetProperty("context").GetString() == clue && !http.Last.Instructions.Contains(clue),
        "opted-in context must be distinct user data");
}
string originalInstructions = http.Last.Instructions;
string other = await Translate(active, shared, term, "bank near MARKER-Q8");
Check(first != other && http.Last.Source.Contains("MARKER-Q8") && !http.Last.Source.Contains("MARKER-Q7")
    && http.Last.Instructions != originalInstructions && !active.NeedsTranslation, "retry reused stale context");
int sent = http.Calls.Count;
Check(await Translate(active, shared, term) == first && await Translate(active, shared, term) == other
    && http.Calls.Count == sent, "replay sent an extra request");
Check(await Translate(active, pro, term, clue) != first && http.Calls.Count == sent + 1 &&
    http.Last.Model == ModelNames.Pro && http.Last.Thinking == "enabled" && http.Last.Source == term,
    "model switch reused output or opted-out reference");
await Translate(active, pro.WithThinking(ThinkingLevel.Off), term);
Check(http.Calls.Count == sent + 2 && http.Last.Thinking == "disabled", "thinking switch reused output");
await Translate(active, flash.SelectModel(extraModel), term);
Check(http.Calls.Count == sent + 3 && http.Last.Model == extraModel, "refreshed model not selectable");
foreach (var (level, effort) in new[] { (ThinkingLevel.Low, "low"), (ThinkingLevel.High, "high"), (ThinkingLevel.Max, "max") })
{
    int before = http.Calls.Count;
    await Translate(active, pro.WithThinking(level), term);
    using var request = JsonDocument.Parse(http.Last.Body!);
    Check(http.Calls.Count == before + 1 && http.Last.Thinking == "enabled" &&
        request.RootElement.GetProperty("reasoning_effort").GetString() == effort &&
        !http.Last.Instructions.Contains("请换一种"), "changed effort kept the previous translation session");
}
var repeated = new TranslationSession();
var initial = repeated.Next("word", flash);
repeated.Complete(initial, "词");
var retry = repeated.Next("word", flash);
Check(retry.Retry && repeated.Complete(retry, "词").Detail.Contains("相同"), "identical translation notice");
Check(!repeated.NeedsTranslation && repeated.Next("word", flash).Direct == "词", "identical result lost");
Check(!TranslationStrategy.ShouldReadContext(empty with { CloudContext = true }, term), "no model before opt-in");
Check(!TranslationStrategy.ShouldReadContext(shared, "one two three four five six"), "oversize word count");

foreach (var (source, reference) in new[] { (term, "stale reference"), (term, "bank\nprivate"),
    (term, "bank <|extra_0|>"), (term, new string('x', 101) + term), (web, "MARKER-Q7 " + web) })
{
    await Translate(new(), shared, source, reference);
    Check(http.Last.Source == source, "unsafe or oversized reference");
}

var cancelledSession = new TranslationSession();
using (var cancel = CancellationTokenSource.CreateLinkedTokenSource(token))
{
    var release = http.DelayNext();
    Task job = Translate(cancelledSession, flash, term, cancellation: cancel.Token);
    await release.Started.Task.WaitAsync(token);
    cancel.Cancel();
    await Reject<OperationCanceledException>(() => job, "cancellation swallowed");
    Check(cancelledSession.NeedsTranslation && !cancelledSession.Next(term, flash).Retry, "cancel cached a translation");
    sent = http.Calls.Count;
    await Reject<OperationCanceledException>(() => Translate(new(), flash, term, cancellation: cancel.Token), "pre-cancel");
    Check(http.Calls.Count == sent, "pre-cancel reached transport");
}
var firstEdit = http.DelayNext();
Task staleEdit = engines.RefreshAsync(initialKey, token);
await firstEdit.Started.Task.WaitAsync(token);
await engines.RefreshAsync(otherKey, token);
firstEdit.Release.SetResult();
await Reject<OperationCanceledException>(() => staleEdit, "late key edit superseded the newer one");
await Translate(new(), flash, term);
Check(store.Read() == otherKey && http.Last.Key == otherKey, "successful replacement had no effect");
var late = http.DelayNext();
Task refresh = engines.RefreshAsync(initialKey, token);
await late.Started.Task.WaitAsync(token);
engines.Disconnect();
late.Release.SetResult();
await Reject<OperationCanceledException>(() => refresh, "late update undid disconnect");
Check(!engines.Configured && store.Read() == null && engines.Models.Length == 0, "disconnect retained state");
sent = http.Calls.Count;
await Reject<InvalidOperationException>(() => Translate(new(), pro, term), "request after disconnect");
await Reject<InvalidOperationException>(() => Translate(repeated, flash, "word"), "replay after disconnect");
await Reject<InvalidOperationException>(() => engines.RefreshAsync(null, token), "refresh after disconnect");
Check(http.Calls.Count == sent, "disconnect still sent traffic");
Check(TranslationPreferences.Load(prefsFile) == pro && !File.ReadAllText(prefsFile).Contains(initialKey),
    "key or text persisted in preferences");
File.WriteAllBytes(keyFile, [0, 1, 2, 3]);
var corruptedHttp = new MockProvider();
using (var corrupted = new TranslationEngines(store, new DeepSeekClient(corruptedHttp)))
{
    Check(!corrupted.Configured && corrupted.KeyError != null && corruptedHttp.Calls.Count == 0, "corrupt startup contacted cloud");
    await corrupted.RefreshAsync(initialKey, token);
    Check(corrupted.Configured && corrupted.KeyError == null && store.Read() == initialKey, "cannot replace damaged key");
    corrupted.Disconnect();
}
await CodexTests.Run(folder, Check, token);
Console.WriteLine($"Passed {checks} cloud routing checks with {http.Calls.Count + corruptedHttp.Calls.Count} in-memory HTTP requests.");

sealed class MockProvider : HttpMessageHandler
{
    internal sealed record Request(string Path, string? Key, string? Body, string Model = "", string Thinking = "",
        string Instructions = "", string Source = "");
    internal List<Request> Calls { get; } = [];
    internal Request Last => Calls[^1];
    internal HttpStatusCode? NextFailure { get; set; }
    internal sealed class Gate
    {
        internal TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
    private Gate? gate;
    internal Gate DelayNext() => gate = new Gate();

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        var wait = gate;
        gate = null;
        string path = request.RequestUri!.AbsolutePath;
        string? key = request.Headers.Authorization?.Parameter;
        string? body = request.Content == null ? null : await request.Content.ReadAsStringAsync(token);
        Request call = new(path, key, body);
        if (body != null)
        {
            using var json = JsonDocument.Parse(body);
            var root = json.RootElement;
            var messages = root.GetProperty("messages");
            if (messages.GetArrayLength() != 2 || messages[0].GetProperty("role").GetString() != "system" ||
                messages[1].GetProperty("role").GetString() != "user") throw new Exception("history in request");
            call = new(path, key, body, root.GetProperty("model").GetString()!,
                root.GetProperty("thinking").GetProperty("type").GetString()!,
                messages[0].GetProperty("content").GetString()!, messages[1].GetProperty("content").GetString()!);
        }
        Calls.Add(call);
        if (wait != null)
        {
            wait.Started.SetResult();
            await wait.Release.Task.WaitAsync(token);
        }
        if (NextFailure is HttpStatusCode error)
        {
            NextFailure = null;
            return new HttpResponseMessage(error) { Content = new StringContent("must not echo " + key) };
        }
        if (request.Method == HttpMethod.Get && path == "/models")
            return new(HttpStatusCode.OK) { Content = new StringContent(
                """{"data":[{"id":"deepseek-test-1"},{"id":"deepseek-v4-pro"},{"id":"deepseek-flash"}]}""",
                Encoding.UTF8, "application/json") };
        if (request.Method != HttpMethod.Post || path != "/chat/completions")
            throw new Exception("unexpected endpoint");
        string data = JsonSerializer.Serialize(new { choices = new[] {
            new { delta = new { content = "模拟译文" + Calls.Count }, finish_reason = "stop" }
        } });
        return new(HttpStatusCode.OK) { Content = new StringContent("data: " + data + "\n\ndata: [DONE]\n\n",
            Encoding.UTF8, "text/event-stream") };
    }
}
