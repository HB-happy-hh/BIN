using System.Net;
using System.Text;
using System.Text.Json;
using QuickTranslate;

// Mock responses only. No network access, real keys or document text.
const string key = "DEMO_CREDENTIAL";
const string selection = "DEMO_SELECTION\n3 < 5, \"文\"";
const string policy = "DEMO_POLICY\n仅翻译选区。";
const string flash = "deepseek-flash", pro = "deepseek-v4-pro";
const string secret = "DEMO_CREDENTIAL DEMO_SELECTION DEMO_POLICY";
const string begin = "data: {\"choices\":[{\"index\":0,\"delta\":{\"role\":\"assistant\",\"content\":\"\"},\"finish_reason\":null}]}\r\n\r\n";
const string thought = "data: {\"choices\":[{\"delta\":{\"reasoning_content\":\"DEMO_INTERNAL\",\"content\":null}}]}\n\n";
const string part = "data: {\"choices\":[{\"delta\":{\"content\":\"草稿🌍\"}}]}\n\n";
const string latest = "data:{\"choices\":[{\"delta\":{\"content\":\"，收到。\"},\"finish_reason\":\"stop\"}],\"usage\":{}}\r\n\r\n";
const string end = "data: [DONE]\n\n";
int checks = 0;
void Assert(bool ok, string test)
{
    if (!ok) throw new Exception("Failed: " + test);
    checks++;
}

HttpResponseMessage Events(string value) => new(HttpStatusCode.OK)
{
    Content = new StreamContent(new TinyStream(Encoding.UTF8.GetBytes(value)))
};

async Task ExpectFailure(Func<Task> action, string message)
{
    try { await action(); }
    catch (InvalidOperationException ex)
    {
        Assert(ex.Message.Contains(message, StringComparison.Ordinal), "safe message " + message);
        Assert(ex.InnerException == null && !ex.ToString().Contains("DEMO_"), "redacted error");
        return;
    }
    throw new Exception("Expected failure: " + message);
}

async Task ExpectCancellation(Func<Task> action, CancellationToken token)
{
    try { await action(); }
    catch (OperationCanceledException ex)
    {
        Assert(ex.CancellationToken == token && !ex.ToString().Contains("DEMO_"), "caller cancellation");
        return;
    }
    throw new Exception("Cancellation lost");
}

async Task Translate(DeepSeekClient client, Action<string> delta, ThinkingLevel level = ThinkingLevel.Off, CancellationToken ct = default)
    => await client.TranslateAsync(key, flash, level, policy, selection, delta, ct);

var modelStub = new Fake(async (request, token) =>
{
    Assert(request.Method == HttpMethod.Get && request.RequestUri!.AbsoluteUri == "https://api.deepseek.com/models", "model route");
    Assert(request.Headers.Authorization?.Scheme == "Bearer" && request.Headers.Authorization.Parameter == key, "list key");
    Assert(request.Content == null && request.Headers.Accept.Single().MediaType == "application/json", "no selection sent with list");
    await Task.Yield();
    return new HttpResponseMessage(HttpStatusCode.OK)
    {
        Content = new StringContent("""
        {"object":"list","data":[
          {"id":"deepseek-flash","input_modalities":["text","image"],"output_modalities":["text"]},
          {"id":"deepseek-v4-pro","input_modalities":["text"]},
          {"id":"deepseek-v4-flash"},{"id":"deepseek-v4-flash-vision-exp"},
          {"id":"deepseek-reasoner"},{"id":"deepseek-chat"},{"id":"deepseek-flash"},
          {"id":"deepseek-future-5.1_beta"},{"id":"deepseek-bad\nid"},{"id":"deepseek-?"},{"id":null},
          {"id":"deepseek-image","output_modalities":["image"]},{"id":"deepseek-audio","input_modalities":["audio"]}
        ]}
        """)
    };
});
using (var client = new DeepSeekClient(modelStub))
{
    var names = await client.ListModelsAsync(" " + key + " ", default);
    Assert(names.SequenceEqual([flash, pro, "deepseek-future-5.1_beta"]), "list preserves new text models, excludes aliases");
    foreach (string bad in new[] { "", " \n", "key with spaces", "line\r\nkey", new string('s',4097), "令牌" })
        await ExpectFailure(() => client.ListModelsAsync(bad, default), "API Key");
    foreach (string bad in new[] { "local", "deepseek-", "deepseek-💬", "deepseek-v4-pro/../", "deepseek-chat",
        "deepseek-reasoner", "deepseek-v4-flash", "deepseek-v4-pro\n", "deepseek-" + new string('x',88) })
        await ExpectFailure(() => client.TranslateAsync(key, bad, ThinkingLevel.Off, policy, selection, _ => {}, default), "模型");
    await ExpectFailure(() => client.TranslateAsync(key, flash, ThinkingLevel.Off, policy, " ", _ => {}, default), "英文");
    await ExpectFailure(() => client.TranslateAsync(key, pro, ThinkingLevel.Off, policy, new string('x',8193), _ => {}, default), "过长");
    await ExpectFailure(() => Translate(client, _ => {}, (ThinkingLevel)99), "思考强度");
    using var canceled = new CancellationTokenSource();
    canceled.Cancel();
    await ExpectCancellation(() => Translate(client, _=>{}, ct: canceled.Token), canceled.Token);
    await ExpectCancellation(() => client.ListModelsAsync(key, canceled.Token), canceled.Token);
    Assert(modelStub.Calls == 1, "invalid inputs or cancellation caused a request");
}

foreach (string model in new[] { flash, pro })
foreach (var (level, effort) in new[] { (ThinkingLevel.Off, ""), (ThinkingLevel.Low, "low"),
    (ThinkingLevel.High, "high"), (ThinkingLevel.Max, "max") })
{
    bool thinking = level != ThinkingLevel.Off;
    var streamStub = new Fake(async (request, token) =>
    {
        Assert(request.Method == HttpMethod.Post &&
            request.RequestUri!.AbsoluteUri == "https://api.deepseek.com/chat/completions", "translation route");
        Assert(request.Headers.Authorization?.Scheme == "Bearer" && request.Headers.Authorization.Parameter == key, "translation key");
        Assert(request.Content!.Headers.ContentType?.MediaType == "application/json" &&
            request.Headers.Accept.Single().MediaType == "text/event-stream", "media types");
        string body = await request.Content.ReadAsStringAsync(token);
        Assert(!body.Contains(key), "key in request body");
        using var json = JsonDocument.Parse(body);
        var root = json.RootElement;
        Assert(root.GetProperty("model").GetString() == model && root.GetProperty("stream").GetBoolean(), "model/stream");
        Assert(root.GetProperty("thinking").GetProperty("type").GetString() == (thinking ? "enabled" : "disabled"), "thinking");
        Assert(root.TryGetProperty("temperature",out _) != thinking, "temperature and thinking");
        Assert(thinking ? root.GetProperty("reasoning_effort").GetString() == effort
            : !root.TryGetProperty("reasoning_effort", out _), "effort or off");
        Assert(root.GetProperty("max_tokens").GetInt32() > 0 && !root.TryGetProperty("tools", out _), "bounded text translation");
        var messages = root.GetProperty("messages");
        Assert(messages.GetArrayLength() == 2 && messages[0].GetProperty("role").GetString() == "system" &&
            messages[0].GetProperty("content").GetString() == policy, "system prompt");
        Assert(messages[1].GetProperty("role").GetString() == "user" &&
            messages[1].GetProperty("content").GetString() == selection, "source preserved");
        return Events("\ufeff: keep-alive\r\n\r\n" + begin + thought + part + ": ping\n\n" + latest + end);
    });
    using var client = new DeepSeekClient(streamStub);
    var output = new List<string>();
    await client.TranslateAsync(key, model, level, policy, selection, output.Add, default);
    Assert(output.SequenceEqual(["草稿🌍","，收到。"]) && streamStub.Calls == 1, "stream fragments or reasoning leaked");
}

using (var client = new DeepSeekClient(new Fake((_,_)=>Task.FromResult(Events(
    "event: message\ndata: {\"choices\":[\ndata: {\"delta\":{\"content\":\"两行\"}}]}\n\n" +
    "data: {\"choices\":[{\"delta\":null,\"finish_reason\":\"stop\"}]}\n\n" +
    "data: {\"choices\":[],\"usage\":{}}\n\ndata: [DONE]")))))
{
    var output = new StringBuilder();
    await Translate(client, p => output.Append(p));
    Assert(output.ToString()=="两行", "multi-line SSE data, usage, no final newline");
}

foreach (var (code, expected) in new[] {
    (302,"302"), (400,"参数"), (401,"API Key"), (402,"余额"), (403,"权限"), (404,"模型"), (422,"参数"),
    (429,"过于频繁"), (500,"服务暂时"), (503,"服务暂时") })
{
    var handler = new Fake((_,_) => Task.FromResult(new HttpResponseMessage((HttpStatusCode)code)
        { Content = new StringContent(secret), Headers = { Location = new Uri("https://example.org/") }}));
    using var client = new DeepSeekClient(handler);
    await ExpectFailure(()=>Translate(client,_=>{}),expected);
    Assert(handler.Calls == 1, "no automatic translation retry");
}

foreach (var (data, expected) in new[] {
    (thought + latest.Replace("，收到。","") + end, "未返回译文"),
    (part + end, "不完整"), (part + latest, "不完整"), (part + latest + latest + end, "不完整"),
    (part + "data: {\"error\":{\"message\":\"" + secret + "\"}}\n\n" + end,"翻译未完成"),
    ("data: " + secret + "\n\n", "格式异常"),
    (part + latest.Replace("stop","length") + end, "截断"),
    (part + latest.Replace("stop","content_filter") + end, "未能返回"),
    (part + latest.Replace("stop","insufficient_system_resource") + end, "生成中断"),
    (part + latest.Replace("stop","tool_calls") + end, "生成中断"),
    (part + latest.Replace("stop","aborted") + end, "生成中断"),
    (part + "data: " + new string('x',65537) + "\n\n" + end, "过长") })
{
    using var client = new DeepSeekClient(new Fake((_,_)=>Task.FromResult(Events(data))));
    var output=new StringBuilder();
    await ExpectFailure(()=>Translate(client,p=>output.Append(p)),expected);
    Assert(!output.ToString().Contains("DEMO_"),"sensitive content in error output");
}

foreach (string content in new[] { "{\"data\":[]}", "{\"data\":[{\"id\":\"other\"}]}" })
{
    using var client = new DeepSeekClient(new Fake((_,_)=>Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        { Content=new StringContent(content) })));
    await ExpectFailure(()=>client.ListModelsAsync(key,default),"未返回");
}
using (var client=new DeepSeekClient(new Fake((_,_)=>throw new HttpRequestException(secret))))
    await ExpectFailure(()=>client.ListModelsAsync(key, default),"网络");
using (var client=new DeepSeekClient(new Fake((_,_)=>throw new TaskCanceledException(secret))))
    await ExpectFailure(()=>Translate(client,_=>{}),"超时");
using (var cts=new CancellationTokenSource())
using (var client=new DeepSeekClient(new Fake((_,_)=>Task.FromResult(Events(part + latest + end)))))
{
    int count=0;
    await ExpectCancellation(()=>Translate(client, _=>{ count++; cts.Cancel(); }, ct:cts.Token),cts.Token);
    Assert(count==1,"output continued after cancellation");
}
using (var blocked = new BlockingStream(Encoding.UTF8.GetBytes(thought + part)))
using (var client = new DeepSeekClient(new Fake((_,_)=>Task.FromResult(
    new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(blocked) }))))
using (var cts = new CancellationTokenSource())
{
    var output = new StringBuilder();
    var pending = Translate(client, piece => output.Append(piece), ThinkingLevel.High, cts.Token);
    await blocked.Waiting.Task.WaitAsync(TimeSpan.FromSeconds(3));
    Assert(!pending.IsCompleted && output.ToString() == "草稿🌍", "content streamed before EOF");
    cts.Cancel();
    await ExpectCancellation(() => pending.WaitAsync(TimeSpan.FromSeconds(3)), cts.Token);
    Assert(!blocked.CanRead, "canceled stream is still open");
}
Console.WriteLine($"DeepSeek protocol: {checks} checks passed (mock HTTP, no credentials or network).");

sealed class Fake(Func<HttpRequestMessage,CancellationToken,Task<HttpResponseMessage>> send) : HttpMessageHandler
{
    public int Calls;
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
    {
        Calls++;
        return send(request, token);
    }
}

sealed class TinyStream(byte[] bytes) : MemoryStream(bytes)
{
    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        => base.ReadAsync(buffer[..Math.Min(1,buffer.Length)], cancellationToken);
}

sealed class BlockingStream(byte[] bytes) : MemoryStream(bytes)
{
    public TaskCompletionSource Waiting { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (Position < Length) return await base.ReadAsync(buffer, cancellationToken);
        Waiting.TrySetResult();
        await Task.Delay(Timeout.Infinite, cancellationToken);
        return 0;
    }
}
