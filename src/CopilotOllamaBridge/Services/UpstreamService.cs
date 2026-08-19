using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CopilotOllamaBridge.Models;

namespace CopilotOllamaBridge.Services;

public sealed class UpstreamService(DatabaseService database, AppLogService log) : IDisposable
{
    private const string AnthropicVersion = "2023-06-01";
    private HttpClient? _client;
    private string? _proxy;

    public async Task<(ProviderConfig Provider, ModelConfig Model)> ResolveAsync(string publicName)
    {
        var model = (await database.GetModelsAsync()).FirstOrDefault(x => x.IsEnabled && x.PublicName == publicName)
            ?? throw new InvalidOperationException($"模型 {publicName} 未配置或未启用");
        var provider = (await database.GetProvidersAsync()).FirstOrDefault(x => x.Id == model.ProviderId && x.IsEnabled)
            ?? throw new InvalidOperationException($"模型 {publicName} 对应的接口未启用");
        log.Info("模型路由", $"公开模型={publicName}，供应商={provider.Name}，协议={provider.Protocol}，上游模型={model.UpstreamName}");
        return (provider, model);
    }

    public async Task<HttpResponseMessage> SendAsync(ProviderConfig provider, ModelConfig model, JsonObject ollamaRequest, CancellationToken cancellationToken)
    {
        var settings = await database.GetSettingsAsync();
        var client = GetClient(settings.OutboundProxy);
        var isAnthropic = ProviderConfig.IsAnthropicProtocol(provider.Protocol);
        var endpoint = provider.BaseUrl.TrimEnd('/') + (isAnthropic ? "/messages" : "/chat/completions");
        var payload = isAnthropic ? CreateAnthropicPayload(ollamaRequest, model) : CreateOpenAiPayload(ollamaRequest, model);
        var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json")
        };
        if (isAnthropic)
        {
            request.Headers.TryAddWithoutValidation("x-api-key", provider.ApiKey);
            request.Headers.TryAddWithoutValidation("anthropic-version", AnthropicVersion);
        }
        else
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", provider.ApiKey);
        }
        var startedAt = DateTimeOffset.UtcNow;
        log.Info("外部请求", $"发送请求：供应商={provider.Name}，协议={provider.Protocol}，模型={model.UpstreamName}，目标={GetSafeEndpoint(endpoint)}");
        try
        {
            var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            log.Info("外部请求", $"收到响应：供应商={provider.Name}，状态码={(int)response.StatusCode}，耗时={(DateTimeOffset.UtcNow - startedAt).TotalMilliseconds:F0}ms");
            return response;
        }
        catch (Exception exception)
        {
            log.Error("外部请求", $"请求失败：供应商={provider.Name}，目标={GetSafeEndpoint(endpoint)}，耗时={(DateTimeOffset.UtcNow - startedAt).TotalMilliseconds:F0}ms", exception);
            throw;
        }
    }

    private static string GetSafeEndpoint(string endpoint)
    {
        return Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) ? uri.GetLeftPart(UriPartial.Path) : endpoint;
    }

    private HttpClient GetClient(string proxy)
    {
        if (_client is not null && _proxy == proxy) return _client;
        _client?.Dispose();
        var handler = new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.All };
        if (!string.IsNullOrWhiteSpace(proxy))
        {
            handler.Proxy = new WebProxy(proxy);
            handler.UseProxy = true;
        }
        _proxy = proxy;
        _client = new HttpClient(handler, true) { Timeout = Timeout.InfiniteTimeSpan };
        log.Info("网络", string.IsNullOrWhiteSpace(proxy) ? "上游连接使用直连" : $"上游连接使用代理：{GetSafeEndpoint(proxy)}");
        return _client;
    }

    private static JsonObject CreateOpenAiPayload(JsonObject source, ModelConfig model)
    {
        var payload = (JsonObject)source.DeepClone();
        payload["model"] = model.UpstreamName;
        if (payload["max_tokens"] is null && payload["max_completion_tokens"] is null)
        {
            payload["max_tokens"] = GetRequestedOutputTokens(source, model.MaxOutputTokens);
        }
        payload.Remove("options");
        payload.Remove("keep_alive");
        return payload;
    }

    private static JsonObject CreateAnthropicPayload(JsonObject source, ModelConfig model)
    {
        var messages = new JsonArray();
        var systemParts = new List<string>();
        if (source["messages"] is JsonArray sourceMessages)
        {
            foreach (var item in sourceMessages.OfType<JsonObject>())
            {
                var role = item["role"]?.GetValue<string>() ?? "user";
                var content = item["content"]?.GetValue<string>() ?? string.Empty;
                if (role == "system") systemParts.Add(content);
                else messages.Add(new JsonObject { ["role"] = role == "assistant" ? "assistant" : "user", ["content"] = content });
            }
        }
        var payload = new JsonObject
        {
            ["model"] = model.UpstreamName,
            ["messages"] = messages,
            ["max_tokens"] = GetRequestedOutputTokens(source, model.MaxOutputTokens),
            ["stream"] = source["stream"]?.GetValue<bool>() ?? false
        };
        if (systemParts.Count > 0) payload["system"] = string.Join("\n\n", systemParts);
        if (source["options"] is JsonObject options)
        {
            if (options["temperature"] is not null) payload["temperature"] = options["temperature"]!.DeepClone();
            if (options["top_p"] is not null) payload["top_p"] = options["top_p"]!.DeepClone();
            if (options["stop"] is not null) payload["stop_sequences"] = options["stop"]!.DeepClone();
        }
        return payload;
    }

    private static int GetIntOption(JsonObject source, string name, int fallback)
    {
        if (source["options"] is JsonObject options && options[name] is JsonValue value && value.TryGetValue<int>(out var result)) return result;
        return fallback;
    }

    private static int GetRequestedOutputTokens(JsonObject source, int configuredMaximum)
    {
        var requested = GetIntOption(source, "num_predict", configuredMaximum);
        if (source["max_tokens"] is JsonValue value && value.TryGetValue<int>(out var directMaximum)) requested = directMaximum;
        return Math.Clamp(requested, 1, configuredMaximum);
    }

    public static string ExtractNonStreamingText(string protocol, string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (ProviderConfig.IsAnthropicProtocol(protocol))
        {
            if (!root.TryGetProperty("content", out var content)) return string.Empty;
            return string.Concat(content.EnumerateArray().Where(x => x.TryGetProperty("type", out var type) && type.GetString() == "text")
                .Select(x => x.GetProperty("text").GetString()));
        }
        return root.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString() ?? string.Empty;
    }

    public static string? ExtractStreamingText(string protocol, string data)
    {
        if (data == "[DONE]") return null;
        using var document = JsonDocument.Parse(data);
        var root = document.RootElement;
        if (ProviderConfig.IsAnthropicProtocol(protocol))
        {
            if (!root.TryGetProperty("type", out var type) || type.GetString() != "content_block_delta") return string.Empty;
            var delta = root.GetProperty("delta");
            return delta.TryGetProperty("type", out var deltaType) && deltaType.GetString() == "text_delta" ? delta.GetProperty("text").GetString() : string.Empty;
        }
        var choices = root.GetProperty("choices");
        if (choices.GetArrayLength() == 0) return string.Empty;
        var deltaObject = choices[0].GetProperty("delta");
        return deltaObject.TryGetProperty("content", out var content) ? content.GetString() : string.Empty;
    }

    public void Dispose() => _client?.Dispose();
}
