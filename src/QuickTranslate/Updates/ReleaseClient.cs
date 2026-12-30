using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace QuickTranslate;

internal sealed record BinRelease(Version Version, Uri Download, long Size, string Sha256);

// Public releases only. Do not share an authenticated client, cookies, or translation data.
internal sealed class ReleaseClient : IDisposable
{
    private const string Repository = "HB-happy-hh/BIN";
    private const string Asset = "BIN-win-x64.exe";
    private const string Manifest = "BIN-update.json";
    private const string Releases = $"https://github.com/{Repository}/releases/";
    private const long MaxBytes = 512L * 1024 * 1024;
    private readonly HttpClient http;

    internal ReleaseClient(HttpMessageHandler? handler = null)
    {
        http = new HttpClient(handler ?? new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            ConnectTimeout = TimeSpan.FromSeconds(12),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5)
        }) { Timeout = Timeout.InfiniteTimeSpan };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("BIN-Updater/1.0");
    }

    public void Dispose() => http.Dispose();

    internal async Task<BinRelease?> CheckAsync(Version current, CancellationToken token)
    {
        try
        {
            bool limited = false;
            try
            {
                using var check = CancellationTokenSource.CreateLinkedTokenSource(token);
                check.CancelAfter(TimeSpan.FromSeconds(15));
                check.Token.ThrowIfCancellationRequested();
                using var request = new HttpRequestMessage(HttpMethod.Get,
                    $"https://api.github.com/repos/{Repository}/releases/latest");
                request.Headers.Accept.ParseAdd("application/vnd.github+json");
                request.Headers.Add("X-GitHub-Api-Version", "2026-03-10");
                using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, check.Token)
                    .ConfigureAwait(false);
                check.Token.ThrowIfCancellationRequested();
                if (response.StatusCode == HttpStatusCode.NotFound) return null;
                if (response.StatusCode == HttpStatusCode.OK)
                    return await ParseAsync(response.Content, current, 1024 * 1024, check.Token).ConfigureAwait(false);
                limited = response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests;
                if (!limited && (int)response.StatusCode < 500)
                    throw new Failure("无法从 GitHub 获取版本信息，请稍后再试。");
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException)
            {
                token.ThrowIfCancellationRequested();
            }

            // An anonymous API quota can be shared by an entire network. Only the same
            // repository's release manifest may substitute for the unavailable API.
            token.ThrowIfCancellationRequested();
            using var fallback = CancellationTokenSource.CreateLinkedTokenSource(token);
            fallback.CancelAfter(TimeSpan.FromSeconds(15));
            using var manifest = await OpenAssetAsync(new Uri($"{Releases}latest/download/{Manifest}"),
                true, fallback.Token).ConfigureAwait(false);
            fallback.Token.ThrowIfCancellationRequested();
            if (manifest.StatusCode != HttpStatusCode.OK)
                throw new Failure(limited ? "GitHub 暂时限制了更新检查，请稍后再试。" : "无法连接 GitHub 获取版本信息，请稍后再试。");
            return await ParseAsync(manifest.Content, current, 16 * 1024, fallback.Token).ConfigureAwait(false);
        }
        catch (Exception) when (token.IsCancellationRequested) { throw new OperationCanceledException(token); }
        catch (OperationCanceledException) { throw new InvalidOperationException("检查更新超时，请稍后再试。"); }
        catch (Failure ex) { throw new InvalidOperationException(ex.Message); }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        { throw new InvalidOperationException("无法连接 GitHub，请检查网络后重试。"); }
        catch (Exception) { throw new InvalidOperationException("GitHub 返回的版本信息无效，请稍后再试。"); }
    }

    private static string AssetUrl(Version version) => $"{Releases}download/v{version}/{Asset}";

    private static Version? StableVersion(string? tag) =>
        tag is ['v', ..] && Version.TryParse(tag.AsSpan(1), out var parsed) &&
        parsed.Build >= 0 && parsed.Revision < 0 && tag == $"v{parsed}" ? parsed : null;

    private static async Task<BinRelease?> ParseAsync(HttpContent content, Version current, int maxBytes,
        CancellationToken token)
    {
        await content.LoadIntoBufferAsync(maxBytes, token).ConfigureAwait(false);
        using var document = JsonDocument.Parse(await content.ReadAsByteArrayAsync(token).ConfigureAwait(false),
            new JsonDocumentOptions { AllowDuplicateProperties = false });
        token.ThrowIfCancellationRequested();
        var root = document.RootElement;
        if (root.GetProperty("draft").GetBoolean() || root.GetProperty("prerelease").GetBoolean()) return null;
        var version = StableVersion(root.GetProperty("tag_name").GetString());
        if (version == null || version <= current) return null;

        BinRelease? result = null;
        foreach (var asset in root.GetProperty("assets").EnumerateArray())
        {
            if (asset.GetProperty("name").GetString() != Asset || asset.GetProperty("state").GetString() != "uploaded")
                continue;
            var digest = asset.GetProperty("digest").GetString();
            if (result != null || digest == null || !digest.StartsWith("sha256:", StringComparison.Ordinal) ||
                asset.GetProperty("browser_download_url").GetString() != AssetUrl(version))
                throw new Failure("无法确认新版文件的来源或校验值，已停止更新。");
            result = new BinRelease(version, new Uri(AssetUrl(version)), asset.GetProperty("size").GetInt64(),
                digest[7..].ToLowerInvariant());
            Validate(result);
        }
        return result;
    }

    private static void Validate(BinRelease release)
    {
        if (release.Download.OriginalString != AssetUrl(release.Version) || release.Size is <= 0 or > MaxBytes ||
            release.Sha256.Length != 64 || release.Sha256.AsSpan().IndexOfAnyExcept(
                "0123456789abcdefABCDEF".AsSpan()) >= 0)
            throw new Failure("新版文件信息无效，已停止更新。");
    }

    private sealed class Failure(string message) : Exception(message);

    private static bool AllowedRedirect(Uri next, bool resolveLatest)
    {
        if (!next.IsAbsoluteUri || next.Scheme != Uri.UriSchemeHttps || !next.IsDefaultPort ||
            next.UserInfo.Length != 0 || next.Fragment.Length != 0) return false;
        if (next.Host == "release-assets.githubusercontent.com") return true;
        return resolveLatest && next.Segments is [.., var tag, Manifest] &&
            StableVersion(tag.TrimEnd('/')) is { } version &&
            next.OriginalString == $"{Releases}download/v{version}/{Manifest}";
    }

    private async Task<HttpResponseMessage> OpenAssetAsync(Uri uri, bool manifest, CancellationToken token)
    {
        for (int redirects = 0; ; redirects++)
        {
            var response = await http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if ((int)response.StatusCode is not (301 or 302 or 303 or 307 or 308)) return response;
            using (response)
            {
                // Only /latest/download/ may first redirect to the canonical versioned
                // path. The CDN's signed query string is never forwarded to another host.
                if (redirects >= 3 || response.Headers.Location is not { } next ||
                    !AllowedRedirect(next, manifest && redirects == 0))
                    throw new Failure("更新下载地址不受信任，已停止更新。");
                uri = next;
            }
        }
    }

    internal async Task DownloadAsync(BinRelease release, string destination, IProgress<double>? progress,
        CancellationToken token)
    {
        using var total = CancellationTokenSource.CreateLinkedTokenSource(token);
        total.CancelAfter(TimeSpan.FromMinutes(30));
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(total.Token);
        var ct = idle.Token;
        bool partial = false;
        try
        {
            ct.ThrowIfCancellationRequested();
            Validate(release);
            idle.CancelAfter(TimeSpan.FromSeconds(45));
            using var response = await OpenAssetAsync(release.Download, false, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if (response.StatusCode != HttpStatusCode.OK)
                throw new Failure("无法下载新版，请稍后重新检查更新。");
            if (response.Content.Headers.ContentLength is long length && length != release.Size)
                throw new Failure("下载文件大小与发布信息不符，已停止更新。");
            await using var input = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            await using (var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write,
                FileShare.None, 65536, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                partial = true;
                await CopyVerifiedAsync(input, output, release, progress, idle).ConfigureAwait(false);
            }
            ct.ThrowIfCancellationRequested();
            progress?.Report(1);
            partial = false;
        }
        catch (Exception) when (token.IsCancellationRequested) { throw new OperationCanceledException(token); }
        catch (OperationCanceledException) { throw new InvalidOperationException("下载更新超时，请稍后再试。"); }
        catch (Failure ex) { throw new InvalidOperationException(ex.Message); }
        catch (UnauthorizedAccessException) { throw new InvalidOperationException("没有权限写入更新文件，请检查安装目录。"); }
        catch (Exception) { throw new InvalidOperationException("下载更新失败，请检查网络、磁盘空间及安装目录权限。"); }
        finally
        {
            // Never touch a pre-existing file if CreateNew failed.
            if (partial)
            {
                try { File.Delete(destination); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
    }

    private static async Task CopyVerifiedAsync(Stream input, Stream output, BinRelease release,
        IProgress<double>? progress, CancellationTokenSource idle)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[65536];
        long written = 0, reported = 0;
        progress?.Report(0);
        while (true)
        {
            idle.CancelAfter(TimeSpan.FromSeconds(45));
            int count = await input.ReadAsync(buffer, idle.Token).ConfigureAwait(false);
            if (count == 0) break;
            written += count;
            if (written > release.Size) throw new Failure("下载文件超出发布大小，已停止更新。");
            hash.AppendData(buffer, 0, count);
            await output.WriteAsync(buffer.AsMemory(0, count), idle.Token).ConfigureAwait(false);
            long percent = written * 100 / release.Size;
            if (percent > reported && percent < 100)
            {
                reported = percent;
                progress?.Report(percent / 100.0);
            }
        }
        if (written != release.Size || !Convert.ToHexString(hash.GetHashAndReset())
            .Equals(release.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new Failure("新版文件校验失败，已停止更新。请重新下载。");
        await output.FlushAsync(idle.Token).ConfigureAwait(false);
    }
}
