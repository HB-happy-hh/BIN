using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using QuickTranslate;

// Public release protocol, no network requests, executable files, or user settings.
const string api = "https://api.github.com/repos/HB-happy-hh/BIN/releases/latest";
const string releases = "https://github.com/HB-happy-hh/BIN/releases/";
const string latest = releases + "latest/download/BIN-update.json";
const string manifest = releases + "download/v1.10.0/BIN-update.json";
const string asset = releases + "download/v1.10.0/BIN-win-x64.exe";
const string cdn = "https://release-assets.githubusercontent.com/path?signature=DEMO_SECRET";
var current = new Version(1, 9, 0, 0);
byte[] bytes = new byte[170123];
new Random(123).NextBytes(bytes);
string hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
var expected = new BinRelease(new Version(1, 10, 0), new Uri(asset), bytes.Length, hash);
int checks = 0;
void Check(bool ok, string message)
{
    if (!ok) throw new Exception(message);
    checks++;
}

async Task Failure(Func<Task> action, string? detail = null)
{
    try { await action(); }
    catch (InvalidOperationException ex)
    {
        Check(ex.InnerException == null && !ex.ToString().Contains("DEMO_SECRET") &&
            (detail == null || ex.Message.Contains(detail)), "redacted error: " + ex.Message);
        return;
    }
    throw new Exception("Expected failure");
}

async Task Cancel(Func<Task> action, CancellationToken token)
{
    try { await action(); }
    catch (OperationCanceledException ex)
    {
        Check(ex.CancellationToken == token, "caller cancellation token");
        return;
    }
    throw new Exception("Expected cancellation");
}

string Json(string tag = "v1.10.0", bool draft = false, bool prerelease = false, string url = asset,
    string? digest = null, long? size = null, string name = "BIN-win-x64.exe", string state = "uploaded",
    int copies = 1) => JsonSerializer.Serialize(new
    {
        tag_name = tag, draft, prerelease,
        assets = Enumerable.Repeat(new { name, state, browser_download_url = url,
            size = size ?? bytes.Length, digest = digest ?? "sha256:" + hash }, copies)
    });
HttpResponseMessage Ok(string json) => new(HttpStatusCode.OK) { Content = new StringContent(json) };
HttpResponseMessage Redirect(string location) => new(HttpStatusCode.Found)
    { Headers = { Location = new Uri(location, UriKind.RelativeOrAbsolute) } };
HttpResponseMessage Body(byte[] value) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(value) };
async Task<BinRelease?> Probe(string json, Version? local = null)
{
    using var client = new ReleaseClient(new Fake(path => path == api ? Ok(json) : throw new Exception("unexpected fallback")));
    return await client.CheckAsync(local ?? current, default);
}

Check(await Probe(Json()) == expected, "numerical version order and pinned download");
Check(await Probe(Json(digest: "sha256:" + hash.ToUpperInvariant())) == expected, "digest case");
foreach (var local in new[] { new Version(1, 10, 0), new Version(1, 10, 0, 0), new Version(2, 0, 0) })
    Check(await Probe(Json(), local) == null, "no downgrade or repeat");
foreach (var tag in new[] { "v2", "v2.0", "v2.0.0.1", "v2.0.0-rc", "v02.0.0", "V2.0.0", "v2.0.0 " })
    Check(await Probe(Json(tag)) == null, "nonstable tag " + tag);
foreach (string skip in new[] { Json(draft: true), Json(prerelease: true), Json(copies: 0),
    Json(name: "BIN.zip"), Json(state: "starter") })
    Check(await Probe(skip) == null, "no compatible published file");
foreach (string invalid in new[] { Json(copies: 2), Json(url: asset + "?DEMO_SECRET"),
    Json(url: "https://github.com/other/project/file"), Json(url: asset.Replace("https:", "http:")),
    Json(url: asset.Replace("v1.10.0", "v1.10.1")), Json(size: 0), Json(size: 512L * 1024 * 1024 + 1),
    Json(digest: "md5:" + hash), Json(digest: "sha256:" + new string('g', 64)),
    Json(digest: "sha256:" + hash[..63]), Json().Replace("\"digest\"", "\"missing\""),
    Json().Replace("\"draft\"", "\"draft\":true,\"draft\""), "invalid DEMO_SECRET" })
    await Failure(() => Probe(invalid));
using (var missing = new ReleaseClient(new Fake(_ => new(HttpStatusCode.NotFound))))
    Check(await missing.CheckAsync(current, default) == null, "no releases");

foreach (int status in new[] { 403, 429, 503, 0 })
{
    var handler = new Fake(path => path switch
    {
        api when status == 0 => throw new HttpRequestException("DEMO_SECRET"),
        api => new((HttpStatusCode)status),
        latest => Redirect(manifest),
        manifest => Redirect(cdn),
        cdn => Ok(Json()),
        _ => throw new Exception()
    });
    using var client = new ReleaseClient(handler);
    Check(await client.CheckAsync(current, default) == expected &&
        handler.Paths.SequenceEqual([api, latest, manifest, cdn]), "fallback with same release schema");
}
foreach (int status in new[] { 403, 503 })
{
    using var client = new ReleaseClient(new Fake(path => path == api ? new((HttpStatusCode)status) : new(HttpStatusCode.NotFound)));
    await Failure(() => client.CheckAsync(current, default), status == 403 ? "限制" : "连接");
}
foreach (var bad in new Func<HttpResponseMessage>[] { () => Redirect(manifest.Replace("BIN/", "Other/")),
    () => Redirect(asset), () => Ok(Json(digest: "missing")), () => Ok(Json() + new string(' ', 16384)) })
{
    var handler = new Fake(path => path == api ? new(HttpStatusCode.Forbidden) : bad());
    using var client = new ReleaseClient(handler);
    await Failure(() => client.CheckAsync(current, default));
    Check(handler.Paths.Count == 2, "reject invalid manifest at the boundary");
}

string target = Path.Combine(Path.GetTempPath(), $"BIN-{Guid.NewGuid():N}.test");
foreach (string redirect in new[] { "http://release-assets.githubusercontent.com/a",
    "https://release-assets.githubusercontent.com.other.example/a", "https://release-assets.githubusercontent.com:8443/a",
    "https://user@release-assets.githubusercontent.com/a", "https://example.com", "//example.com",
    "https://release-assets.githubusercontent.com/a#fragment", manifest })
{
    var handler = new Fake(_ => Redirect(redirect));
    using var client = new ReleaseClient(handler);
    await Failure(() => client.DownloadAsync(expected, target, null, default), "不受信任");
    Check(handler.Paths.Count == 1 && !File.Exists(target), "untrusted redirect was not followed");
}
using (var loop = new ReleaseClient(new Fake(_ => Redirect(cdn))))
    await Failure(() => loop.DownloadAsync(expected, target, null, default), "不受信任");

var data = new Fake(path => path == asset ? Redirect(cdn) : Body(bytes));
using (var download = new ReleaseClient(data))
{
    await Failure(() => download.DownloadAsync(expected with { Download = new Uri(cdn) }, target, null, default));
    Check(data.Paths.Count == 0, "download must start at canonical repo URL");
    using var cancelled = new CancellationTokenSource();
    cancelled.Cancel();
    await Cancel(() => download.CheckAsync(current, cancelled.Token), cancelled.Token);
    await Cancel(() => download.DownloadAsync(expected, target, null, cancelled.Token), cancelled.Token);
    Check(data.Paths.Count == 0, "cancellation before network");
    var reports = new List<double>();
    var reporter = new Reporter(reports.Add);
    await Failure(() => download.DownloadAsync(expected with { Sha256 = new string('0', 64) }, target, reporter, default), "校验");
    Check(!File.Exists(target) && !reports.Contains(1), "discard mismatched file without a completion event");
    using var stop = new CancellationTokenSource();
    await Cancel(() => download.DownloadAsync(expected, target,
        new Reporter(p => { if (p > 0) stop.Cancel(); }), stop.Token), stop.Token);
    Check(!File.Exists(target), "discard canceled transfer");

    reports.Clear();
    await download.DownloadAsync(expected, target, reporter, default);
    try
    {
        Check(File.ReadAllBytes(target).SequenceEqual(bytes), "exact downloaded bytes");
        Check(reports.First() == 0 && reports.Last() == 1 && reports.Count is > 2 and <= 101 &&
            reports.SequenceEqual(reports.Order().Distinct()), "bounded increasing progress");
        await Failure(() => download.DownloadAsync(expected, target, null, default));
        Check(File.ReadAllBytes(target).SequenceEqual(bytes), "never replace or remove existing file");
    }
    finally { File.Delete(target); }
}
foreach (var payload in new[] { bytes[..^1], bytes.Concat(new byte[] { 1 }).ToArray() })
{
    using var invalid = new ReleaseClient(new Fake(_ =>
    {
        var response = Body(payload);
        response.Content.Headers.ContentLength = null; // chunked, no length hint
        return response;
    }));
    await Failure(() => invalid.DownloadAsync(expected, target, null, default));
    Check(!File.Exists(target), "discard short and oversized streams");
}
Console.WriteLine($"Passed {checks} offline update checks.");

sealed class Reporter(Action<double> report) : IProgress<double>
{
    public void Report(double value) => report(value);
}

sealed class Fake(Func<string, HttpResponseMessage> serve) : HttpMessageHandler
{
    public List<string> Paths { get; } = [];
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        if (request.Method != HttpMethod.Get || request.Content != null || request.Headers.Authorization != null ||
            request.Headers.Contains("Cookie") || request.Headers.UserAgent.Count == 0)
            throw new Exception("only anonymous GET with user agent is allowed");
        Paths.Add(request.RequestUri!.AbsoluteUri);
        return Task.FromResult(serve(Paths[^1]));
    }
}
