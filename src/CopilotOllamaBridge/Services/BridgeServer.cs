using System.Text.Json;
using System.Text.Json.Nodes;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;
using Microsoft.AspNetCore.Connections;
using System.Net.Sockets;

namespace CopilotOllamaBridge.Services;

public sealed class BridgeServer(DatabaseService database, UpstreamService upstream, AppLogService log)
{
    private WebApplication? _application;
    public bool IsRunning => _application is not null;

    public async Task StartAsync()
    {
        if (_application is not null) return;
        var settings = await database.GetSettingsAsync();
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls($"http://{settings.ListenAddress}:{settings.ListenPort}");
        var app = builder.Build();

        app.Use(async (context, next) =>
        {
            var startedAt = DateTimeOffset.UtcNow;
            var remoteAddress = context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
            log.Info("入站请求", $"{context.Request.Method} {context.Request.Path}，来源={remoteAddress}");
            try
            {
                await next(context);
                log.Info("入站请求", $"{context.Request.Method} {context.Request.Path}，状态码={context.Response.StatusCode}，耗时={(DateTimeOffset.UtcNow - startedAt).TotalMilliseconds:F0}ms");
            }
            catch (Exception exception)
            {
                log.Error("入站请求", $"{context.Request.Method} {context.Request.Path} 处理失败", exception);
                throw;
            }
        });

        app.MapGet("/api/tags", async () =>
        {
            var providers = (await database.GetProvidersAsync()).Where(x => x.IsEnabled).Select(x => x.Id).ToHashSet();
            var models = (await database.GetModelsAsync()).Where(x => x.IsEnabled && providers.Contains(x.ProviderId))
                .Select(x => new
                {
                    name = x.PublicName,
                    model = x.PublicName,
                    modified_at = DateTimeOffset.UtcNow,
                    size = 0,
                    digest = GetModelDigest(x.PublicName),
                    details = new
                    {
                        parent_model = string.Empty,
                        format = "bridge",
                        family = "remote",
                        families = new[] { "remote" },
                        parameter_size = "unknown",
                        quantization_level = "unknown"
                    }
                });
            return Results.Json(new { models });
        });
        app.MapGet("/api/version", () => Results.Json(new { version = "0.12.11" }));
        app.MapPost("/api/show", (Delegate)GetOllamaModelInfoAsync);
        app.MapGet("/api/ps", () => Results.Json(new { models = Array.Empty<object>() }));
        app.MapGet("/v1/models", GetOpenAiModelsAsync);
        app.MapGet("/models", GetOpenAiModelsAsync);
        app.MapPost("/api/chat", HandleOllamaChatAsync);
        app.MapPost("/v1/chat/completions", HandleOpenAiChatAsync);
        app.MapPost("/chat/completions", HandleOpenAiChatAsync);
        try
        {
            await app.StartAsync();
        }
        catch (Exception exception) when (IsAddressInUse(exception))
        {
            await app.DisposeAsync();
            log.Error("代理服务", $"监听端口 {settings.ListenAddress}:{settings.ListenPort} 已被占用", exception);
            throw new PortInUseException(settings.ListenAddress, settings.ListenPort, exception);
        }
        _application = app;
        log.Info("代理服务", $"服务已启动：http://{settings.ListenAddress}:{settings.ListenPort}");

        async Task<IResult> GetOpenAiModelsAsync()
        {
            var providers = (await database.GetProvidersAsync()).Where(x => x.IsEnabled).Select(x => x.Id).ToHashSet();
            var data = (await database.GetModelsAsync()).Where(x => x.IsEnabled && providers.Contains(x.ProviderId))
                .Select(x => new { id = x.PublicName, @object = "model", created = 0, owned_by = "copilot-ollama-bridge" });
            return Results.Json(new { @object = "list", data });
        }

        async Task<IResult> GetOllamaModelInfoAsync(HttpContext context)
        {
            var payload = await JsonNode.ParseAsync(context.Request.Body, cancellationToken: context.RequestAborted) as JsonObject;
            var modelName = payload?["model"]?.GetValue<string>() ?? payload?["name"]?.GetValue<string>();
            if (string.IsNullOrWhiteSpace(modelName)) return Results.BadRequest(new { error = "缺少 model 或 name" });
            try
            {
                var resolved = await upstream.ResolveAsync(modelName);
                return Results.Json(new
                {
                    license = string.Empty,
                    modelfile = $"FROM {resolved.Model.UpstreamName}",
                    parameters = string.Empty,
                    template = "{{ .System }}{{ .Prompt }}",
                    system = string.Empty,
                    details = new
                    {
                        parent_model = string.Empty,
                        format = "bridge",
                        family = "remote",
                        families = new[] { "remote" },
                        parameter_size = "unknown",
                        quantization_level = "unknown"
                    },
                    model_info = new Dictionary<string, object>
                    {
                        ["general.architecture"] = "remote",
                        ["general.parameter_count"] = 0L,
                        ["remote.context_length"] = resolved.Model.ContextLength
                    },
                    capabilities = GetCapabilities(resolved.Model),
                    max_context_length = resolved.Model.ContextLength,
                    max_output_length = resolved.Model.MaxOutputTokens,
                    max_tokens = resolved.Model.MaxOutputTokens,
                    limits = new
                    {
                        max_context_window_tokens = resolved.Model.ContextLength,
                        max_prompt_tokens = Math.Max(1, resolved.Model.ContextLength - resolved.Model.MaxOutputTokens),
                        max_output_tokens = resolved.Model.MaxOutputTokens
                    },
                    modified_at = DateTimeOffset.UtcNow
                });
            }
            catch (InvalidOperationException exception)
            {
                return Results.NotFound(new { error = exception.Message });
            }
        }

        async Task HandleOllamaChatAsync(HttpContext context)
        {
            try
            {
                var payload = await JsonNode.ParseAsync(context.Request.Body, cancellationToken: context.RequestAborted) as JsonObject
                    ?? throw new InvalidOperationException("请求 JSON 无效");
                var publicModel = payload["model"]?.GetValue<string>() ?? throw new InvalidOperationException("缺少 model");
                var stream = payload["stream"]?.GetValue<bool>() ?? false;
                var resolved = await upstream.ResolveAsync(publicModel);
                using var response = await upstream.SendAsync(resolved.Provider, resolved.Model, payload, context.RequestAborted);
                if (!response.IsSuccessStatusCode)
                {
                    context.Response.StatusCode = (int)response.StatusCode;
                    await context.Response.WriteAsJsonAsync(new { error = await response.Content.ReadAsStringAsync(context.RequestAborted) }, context.RequestAborted);
                    return;
                }
                if (!stream)
                {
                    var text = UpstreamService.ExtractNonStreamingText(resolved.Provider.Protocol, await response.Content.ReadAsStringAsync(context.RequestAborted));
                    await context.Response.WriteAsJsonAsync(new { model = publicModel, created_at = DateTimeOffset.UtcNow, message = new { role = "assistant", content = text }, done = true }, context.RequestAborted);
                    return;
                }
                context.Response.ContentType = "application/x-ndjson";
                await StreamAsOllamaAsync(context, response, resolved.Provider.Protocol, publicModel);
            }
            catch (Exception exception)
            {
                log.Error("Ollama请求", "处理 /api/chat 失败", exception);
                context.Response.StatusCode = StatusCodes.Status500InternalServerError;
                await context.Response.WriteAsJsonAsync(new { error = exception.Message }, context.RequestAborted);
            }
        }

        async Task HandleOpenAiChatAsync(HttpContext context)
        {
            try
            {
                var payload = await JsonNode.ParseAsync(context.Request.Body, cancellationToken: context.RequestAborted) as JsonObject
                    ?? throw new InvalidOperationException("请求 JSON 无效");
                var publicModel = payload["model"]?.GetValue<string>() ?? throw new InvalidOperationException("缺少 model");
                var stream = payload["stream"]?.GetValue<bool>() ?? false;
                var resolved = await upstream.ResolveAsync(publicModel);
                using var response = await upstream.SendAsync(resolved.Provider, resolved.Model, payload, context.RequestAborted);
                if (!response.IsSuccessStatusCode)
                {
                    context.Response.StatusCode = (int)response.StatusCode;
                    await response.Content.CopyToAsync(context.Response.Body, context.RequestAborted);
                    return;
                }
                if (Models.ProviderConfig.IsOpenAiProtocol(resolved.Provider.Protocol))
                {
                    context.Response.StatusCode = (int)response.StatusCode;
                    context.Response.ContentType = response.Content.Headers.ContentType?.ToString() ??
                        (stream ? "text/event-stream" : "application/json");
                    await response.Content.CopyToAsync(context.Response.Body, context.RequestAborted);
                    return;
                }
                if (!stream)
                {
                    var text = UpstreamService.ExtractNonStreamingText(resolved.Provider.Protocol, await response.Content.ReadAsStringAsync(context.RequestAborted));
                    await context.Response.WriteAsJsonAsync(new { id = $"chatcmpl-{Guid.NewGuid():N}", @object = "chat.completion", created = DateTimeOffset.UtcNow.ToUnixTimeSeconds(), model = publicModel, choices = new[] { new { index = 0, message = new { role = "assistant", content = text }, finish_reason = "stop" } } }, context.RequestAborted);
                    return;
                }
                context.Response.ContentType = "text/event-stream";
                await StreamAsOpenAiAsync(context, response, resolved.Provider.Protocol, publicModel);
            }
            catch (Exception exception)
            {
                log.Error("OpenAI请求", "处理 Chat Completions 失败", exception);
                context.Response.StatusCode = StatusCodes.Status500InternalServerError;
                await context.Response.WriteAsJsonAsync(new { error = new { message = exception.Message, type = "bridge_error" } }, context.RequestAborted);
            }
        }
    }

    private static async Task StreamAsOllamaAsync(HttpContext context, HttpResponseMessage response, string protocol, string model)
    {
        await foreach (var data in ReadSseDataAsync(response, context.RequestAborted))
        {
            var text = UpstreamService.ExtractStreamingText(protocol, data);
            if (!string.IsNullOrEmpty(text))
            {
                await context.Response.WriteAsync(JsonSerializer.Serialize(new { model, message = new { role = "assistant", content = text }, done = false }) + "\n", context.RequestAborted);
                await context.Response.Body.FlushAsync(context.RequestAborted);
            }
        }
        await context.Response.WriteAsync(JsonSerializer.Serialize(new { model, done = true }) + "\n", context.RequestAborted);
    }

    private static async Task StreamAsOpenAiAsync(HttpContext context, HttpResponseMessage response, string protocol, string model)
    {
        await foreach (var data in ReadSseDataAsync(response, context.RequestAborted))
        {
            var text = UpstreamService.ExtractStreamingText(protocol, data);
            if (!string.IsNullOrEmpty(text))
            {
                var chunk = new { id = $"chatcmpl-{Guid.NewGuid():N}", @object = "chat.completion.chunk", created = DateTimeOffset.UtcNow.ToUnixTimeSeconds(), model, choices = new[] { new { index = 0, delta = new { content = text }, finish_reason = (string?)null } } };
                await context.Response.WriteAsync($"data: {JsonSerializer.Serialize(chunk)}\n\n", context.RequestAborted);
                await context.Response.Body.FlushAsync(context.RequestAborted);
            }
        }
        await context.Response.WriteAsync("data: [DONE]\n\n", context.RequestAborted);
    }

    private static async IAsyncEnumerable<string> ReadSseDataAsync(HttpResponseMessage response, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var reader = new StreamReader(stream);
        while (await reader.ReadLineAsync(cancellationToken) is { } line)
        {
            if (line.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) yield return line[5..].TrimStart();
        }
    }

    public async Task StopAsync()
    {
        if (_application is null) return;
        await _application.StopAsync();
        await _application.DisposeAsync();
        _application = null;
        log.Info("代理服务", "服务已停止");
    }

    public async Task RestartAsync()
    {
        await StopAsync();
        await StartAsync();
    }

    private static string GetModelDigest(string modelName)
    {
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(modelName)));
    }

    private static string[] GetCapabilities(Models.ModelConfig model)
    {
        var capabilities = new List<string> { "completion" };
        if (model.SupportsTools) capabilities.Add("tools");
        if (model.SupportsVision) capabilities.Add("vision");
        return [.. capabilities];
    }

    private static bool IsAddressInUse(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is AddressInUseException) return true;
            if (current is SocketException { SocketErrorCode: SocketError.AddressAlreadyInUse }) return true;
        }
        return false;
    }
}
