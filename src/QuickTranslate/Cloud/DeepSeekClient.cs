using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace QuickTranslate;

internal sealed class DeepSeekClient : IDisposable
{
    private readonly HttpClient http;

    internal DeepSeekClient(HttpMessageHandler? handler = null)
    {
        http = new HttpClient(handler ?? new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            UseProxy = false,
            ConnectTimeout = TimeSpan.FromSeconds(12),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5)
        })
        {
            BaseAddress = new Uri("https://api.deepseek.com/"),
            Timeout = Timeout.InfiniteTimeSpan
        };
    }

    public void Dispose() => http.Dispose();

    internal static bool IsModelId(string? model) => ModelNames.IsCloudId(model);

    internal async Task<string[]> ListModelsAsync(string apiKey, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "models");
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        var ids = new List<string>();
        await SendAsync(request, apiKey, 15, 15, async (content, timer) =>
        {
            await content.LoadIntoBufferAsync(256 * 1024, timer.Token).ConfigureAwait(false);
            using var json = JsonDocument.Parse(await content.ReadAsByteArrayAsync(timer.Token).ConfigureAwait(false));
            foreach (var model in json.RootElement.GetProperty("data").EnumerateArray())
            {
                if (model.ValueKind != JsonValueKind.Object || !model.TryGetProperty("id", out var value) ||
                    value.ValueKind != JsonValueKind.String || value.GetString() is not string id || !IsModelId(id) ||
                    !SupportsText(model, "input_modalities") || !SupportsText(model, "output_modalities") ||
                    ids.Contains(id, StringComparer.OrdinalIgnoreCase)) continue;
                ids.Add(id);
                if (ids.Count == 64) break;
            }
            if (ids.Count == 0) throw new Failure("DeepSeek 暂未返回可用于翻译的文本模型。");
        }, token).ConfigureAwait(false);
        return ids.ToArray();
    }

    private static bool SupportsText(JsonElement item, string field) =>
        !item.TryGetProperty(field, out var modes) || modes.ValueKind == JsonValueKind.Array &&
        modes.EnumerateArray().Any(m => m.ValueKind == JsonValueKind.String && m.ValueEquals("text"));

    internal async Task TranslateAsync(string apiKey, string model, ThinkingLevel level, string instructions,
        string text, Action<string> delta, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!IsModelId(model)) throw new InvalidOperationException("请重新选择 DeepSeek 模型。");
        if (string.IsNullOrWhiteSpace(text)) throw new InvalidOperationException("请先选择英文内容。");
        if (text.Length > 8192) throw new InvalidOperationException("所选内容过长，请分段翻译。");
        bool thinking = level != ThinkingLevel.Off;
        var body = new Dictionary<string, object>
        {
            ["model"] = model,
            ["messages"] = new[] {
                new { role = "system", content = instructions },
                new { role = "user", content = text }
            },
            ["stream"] = true,
            ["thinking"] = new { type = thinking ? "enabled" : "disabled" },
            ["max_tokens"] = thinking ? 16384 : 8192
        };
        if (!thinking) body["temperature"] = 0.2;
        else body["reasoning_effort"] = level switch
        {
            ThinkingLevel.Low => "low",
            ThinkingLevel.High => "high",
            ThinkingLevel.Max => "max",
            _ => throw new InvalidOperationException("请重新选择思考强度。")
        };
        using var request = new HttpRequestMessage(HttpMethod.Post, "chat/completions")
        {
            Content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(body))
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        await SendAsync(request, apiKey, thinking ? 240 : 120, thinking ? 90 : 35,
            (content, timer) => ReadTranslationAsync(content, timer, delta), token).ConfigureAwait(false);
    }

    // Keep authorization request-scoped. No retry on a different host or on a potentially billable request.
    private async Task SendAsync(HttpRequestMessage request, string apiKey, int totalSeconds, int firstSeconds,
        Func<HttpContent, CancellationTokenSource, Task> read, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(apiKey))
            throw new InvalidOperationException("请先设置 DeepSeek API Key。");
        apiKey = apiKey.Trim(' ');
        if (apiKey.Length > 4096 || apiKey.Any(c => c is < '!' or > '~'))
            throw new InvalidOperationException("DeepSeek API Key 格式不正确，请重新填写。");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(totalSeconds));
        using var timer = CancellationTokenSource.CreateLinkedTokenSource(limit.Token);
        timer.CancelAfter(TimeSpan.FromSeconds(firstSeconds));
        try
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timer.Token)
                .ConfigureAwait(false);
            timer.Token.ThrowIfCancellationRequested();
            if (response.StatusCode != HttpStatusCode.OK) throw StatusFailure((int)response.StatusCode);
            await read(response.Content, timer).ConfigureAwait(false);
            timer.Token.ThrowIfCancellationRequested();
        }
        // Never expose the provider's free-form error or nested exception to UI or logs.
        catch (Exception) when (token.IsCancellationRequested) { throw new OperationCanceledException(token); }
        catch (OperationCanceledException) { throw new InvalidOperationException("DeepSeek 响应超时，请稍后重试。"); }
        catch (Failure ex) { throw new InvalidOperationException(ex.Message); }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            throw new InvalidOperationException("无法连接 DeepSeek 或连接已中断，请检查网络后重试。");
        }
        catch (Exception) { throw new InvalidOperationException("DeepSeek 返回的数据格式异常，请稍后重试。"); }
    }

    private sealed class Failure(string message) : Exception(message);

    private static Failure StatusFailure(int status) => new(status switch
    {
        400 or 422 => "DeepSeek 请求参数有误，请检查模型或缩短选区。",
        401 => "API Key 无效，请重新输入。",
        402 => "DeepSeek API 余额不足，请充值后重试。",
        403 => "DeepSeek 拒绝访问，请检查账号和模型权限。",
        404 => "DeepSeek 模型或接口不可用，请刷新模型列表。",
        429 => "DeepSeek 请求过于频繁，请稍后重试。",
        >= 500 => "DeepSeek 服务暂时不可用，请稍后重试。",
        _ => $"DeepSeek 请求失败（HTTP {status}）。"
    });

    private static async Task ReadTranslationAsync(HttpContent content, CancellationTokenSource timer, Action<string> delta)
    {
        var token = timer.Token;
        using var stream = await content.ReadAsStreamAsync(token).ConfigureAwait(false);
        bool hasText = false, stopped = false;
        await foreach (var data in EventsAsync(stream, token).ConfigureAwait(false))
        {
            token.ThrowIfCancellationRequested();
            if (data == "[DONE]")
            {
                if (!stopped) break;
                if (!hasText) throw new Failure("DeepSeek 未返回译文，请重试。");
                return;
            }
            using var doc = JsonDocument.Parse(data);
            var frame = doc.RootElement;
            if (frame.TryGetProperty("error", out _)) throw new Failure("DeepSeek 返回错误，翻译未完成。");
            var choices = frame.GetProperty("choices");
            if (choices.GetArrayLength() == 0 && frame.TryGetProperty("usage", out _)) continue;
            if (stopped || choices.GetArrayLength() != 1) break;
            var choice = choices[0];
            if (choice.TryGetProperty("index", out var index) && index.GetInt32() != 0) break;
            if (choice.TryGetProperty("finish_reason", out var reason) && reason.ValueKind != JsonValueKind.Null)
            {
                switch (reason.GetString())
                {
                    case "stop": stopped = true; break;
                    case "length": throw new Failure("译文已截断，请缩短选区或降低思考强度。");
                    case "content_filter": throw new Failure("DeepSeek 未能返回该内容的译文。");
                    default: throw new Failure("DeepSeek 生成中断，翻译未完成。");
                }
            }
            // Only translated text can reach the UI. Reasoning and heartbeat traffic do not extend the first-word deadline.
            if (choice.TryGetProperty("delta", out var part) && part.ValueKind != JsonValueKind.Null &&
                part.TryGetProperty("content", out var value) && value.GetString() is { Length: > 0 } piece)
            {
                hasText |= !string.IsNullOrWhiteSpace(piece);
                if (hasText) timer.CancelAfter(TimeSpan.FromSeconds(30));
                delta(piece);
            }
        }
        throw new Failure("DeepSeek 响应不完整，请重试。");
    }

    private static async IAsyncEnumerable<string> EventsAsync(Stream stream, [EnumeratorCancellation] CancellationToken token)
    {
        using var reader = new StreamReader(stream, new UTF8Encoding(true, true), false);
        var frame = new StringBuilder();
        while (true)
        {
            token.ThrowIfCancellationRequested();
            string? line = await reader.ReadLineAsync(token).ConfigureAwait(false);
            if (line is { Length: > 0 })
            {
                if (!line.StartsWith("data:", StringComparison.Ordinal)) continue; // comments and keep-alives
                if (frame.Length + line.Length > 65536) throw new Failure("DeepSeek 返回的数据过长。");
                if (frame.Length > 0) frame.Append('\n');
                frame.Append(line.AsSpan(5).TrimStart());
                continue;
            }
            if (frame.Length > 0)
            {
                yield return frame.ToString().Trim();
                frame.Clear();
            }
            if (line == null) yield break;
        }
    }
}
