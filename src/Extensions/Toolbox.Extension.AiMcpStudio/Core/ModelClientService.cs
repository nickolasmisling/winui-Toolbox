using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Toolbox.Extension.AiMcpStudio.Core;

public enum LlmProviderKind
{
    OpenAiCompatible = 0,
    AnthropicMessages = 1,
    GoogleGemini = 2,
    FakeEcho = 3
}

public sealed record ModelRequestOptions(
    LlmProviderKind Provider,
    string BaseUrl,
    string Model,
    string EnvVarName,
    string SystemPrompt,
    double Temperature = 0.7,
    int MaxTokens = 1024,
    int TimeoutSeconds = 60);

public sealed record ChatMessage(
    string Role,
    string Content,
    string Provider,
    string Model,
    DateTimeOffset TimestampUtc,
    long? LatencyMs = null,
    int? PromptTokens = null,
    int? CompletionTokens = null);

public sealed record ModelSendResult(
    bool Succeeded,
    bool Cancelled,
    bool StaleRejected,
    ChatMessage? AssistantMessage,
    string? ErrorMessage = null);

public sealed class ModelClientService : IDisposable
{
    private readonly HttpClient _http;
    private readonly bool _ownsHttpClient;
    private readonly object _gate = new();
    private readonly List<ChatMessage> _history = new();
    private CancellationTokenSource? _inFlightCts;
    private long _requestGeneration;
    private bool _disposed;

    public ModelClientService(HttpClient? httpClient = null)
    {
        _ownsHttpClient = httpClient is null;
        _http = httpClient ?? new HttpClient();
    }

    public bool IsRequestInFlight
    {
        get { lock (_gate) return _inFlightCts is not null; }
    }

    public IReadOnlyList<ChatMessage> GetHistory()
    {
        lock (_gate) return _history.ToArray();
    }

    public void ClearHistory()
    {
        lock (_gate)
        {
            _requestGeneration++;
            _history.Clear();
        }
    }

    public void CancelInFlight()
    {
        CancellationTokenSource? cts;
        lock (_gate)
        {
            _requestGeneration++;
            cts = _inFlightCts;
        }

        try { cts?.Cancel(); } catch { /* ignore */ }
    }

    public static string GetDefaultBaseUrl(LlmProviderKind provider) => provider switch
    {
        LlmProviderKind.OpenAiCompatible => "https://api.openai.com/v1",
        LlmProviderKind.AnthropicMessages => "https://api.anthropic.com/v1",
        LlmProviderKind.GoogleGemini => "https://generativelanguage.googleapis.com/v1beta",
        LlmProviderKind.FakeEcho => "fake://echo",
        _ => "https://api.openai.com/v1"
    };

    public static string GetDefaultModel(LlmProviderKind provider) => provider switch
    {
        LlmProviderKind.OpenAiCompatible => "gpt-4o-mini",
        LlmProviderKind.AnthropicMessages => "claude-sonnet-4-20250514",
        LlmProviderKind.GoogleGemini => "gemini-2.5-flash",
        LlmProviderKind.FakeEcho => "fake-echo-v1",
        _ => "gpt-4o-mini"
    };

    public static string GetDefaultEnvVarName(LlmProviderKind provider) => provider switch
    {
        LlmProviderKind.OpenAiCompatible => "OPENAI_API_KEY",
        LlmProviderKind.AnthropicMessages => "ANTHROPIC_API_KEY",
        LlmProviderKind.GoogleGemini => "GEMINI_API_KEY",
        LlmProviderKind.FakeEcho => "",
        _ => "OPENAI_API_KEY"
    };

    /// <summary>
    /// Reads the API key from process or user environment ONLY at call time. Never persisted or logged.
    /// </summary>
    public static string? ResolveApiKeyAtSendTime(string? envVarName)
    {
        if (string.IsNullOrWhiteSpace(envVarName))
        {
            return null;
        }

        string trimmed = envVarName.Trim();
        string? val = Environment.GetEnvironmentVariable(trimmed, EnvironmentVariableTarget.Process);
        if (!string.IsNullOrEmpty(val))
        {
            return val;
        }

        val = Environment.GetEnvironmentVariable(trimmed, EnvironmentVariableTarget.User);
        return string.IsNullOrEmpty(val) ? null : val;
    }

    /// <summary>
    /// Returns masked status ("••••1234" or "not set") without ever exposing the full key.
    /// </summary>
    public static string GetEnvVarKeyStatus(string? envVarName)
    {
        if (string.IsNullOrWhiteSpace(envVarName))
        {
            return "not set";
        }

        string? val = ResolveApiKeyAtSendTime(envVarName);
        if (string.IsNullOrEmpty(val))
        {
            return "not set";
        }

        return val.Length >= 4
            ? $"••••{val[^4..]}"
            : "••••";
    }

    public async Task<ModelSendResult> SendMessageAsync(
        ModelRequestOptions options,
        string userPrompt,
        CancellationToken externalCt = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (string.IsNullOrWhiteSpace(userPrompt))
        {
            return new ModelSendResult(false, false, false, null, "Prompt cannot be empty.");
        }

        long myGeneration;
        CancellationTokenSource linkedCts;
        List<ChatMessage> historySnapshot;

        lock (_gate)
        {
            if (_inFlightCts is not null)
            {
                return new ModelSendResult(false, false, false, null, "A request is already in flight. Cancel it first.");
            }

            myGeneration = ++_requestGeneration;
            linkedCts = CancellationTokenSource.CreateLinkedTokenSource(externalCt);
            linkedCts.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(options.TimeoutSeconds, 5, 300)));
            _inFlightCts = linkedCts;

            _history.Add(new ChatMessage(
                Role: "user",
                Content: userPrompt,
                Provider: options.Provider.ToString(),
                Model: options.Model,
                TimestampUtc: DateTimeOffset.UtcNow));

            historySnapshot = _history.ToList();
        }

        string? apiKey = options.Provider == LlmProviderKind.FakeEcho
            ? null
            : ResolveApiKeyAtSendTime(options.EnvVarName);

        var sw = Stopwatch.StartNew();
        try
        {
            if (options.Provider == LlmProviderKind.FakeEcho)
            {
                await Task.Delay(25, linkedCts.Token).ConfigureAwait(false);
                sw.Stop();

                if (IsStale(myGeneration))
                {
                    return new ModelSendResult(false, false, true, null, "Stale response rejected.");
                }

                string replyText = $"[FakeEcho:{options.Model}] Echo: {userPrompt}";
                int estPromptTokens = Math.Max(1, userPrompt.Length / 4);
                int estCompletionTokens = Math.Max(1, replyText.Length / 4);

                var msg = new ChatMessage(
                    Role: "assistant",
                    Content: replyText,
                    Provider: options.Provider.ToString(),
                    Model: options.Model,
                    TimestampUtc: DateTimeOffset.UtcNow,
                    LatencyMs: sw.ElapsedMilliseconds,
                    PromptTokens: estPromptTokens,
                    CompletionTokens: estCompletionTokens);

                lock (_gate)
                {
                    if (myGeneration != _requestGeneration)
                    {
                        return new ModelSendResult(false, false, true, null, "Stale response rejected.");
                    }
                    _history.Add(msg);
                }

                return new ModelSendResult(true, false, false, msg);
            }

            // Real HTTP provider
            bool isLocalhost = Uri.TryCreate(options.BaseUrl, UriKind.Absolute, out Uri? baseUri) &&
                               (baseUri.IsLoopback || baseUri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase));

            if (string.IsNullOrEmpty(apiKey) && !isLocalhost)
            {
                string varLabel = string.IsNullOrWhiteSpace(options.EnvVarName) ? "(none)" : options.EnvVarName.Trim();
                return new ModelSendResult(
                    false, false, false, null,
                    $"Environment variable '{varLabel}' is not set. Set it in your environment before sending.");
            }

            using HttpRequestMessage request = BuildHttpRequest(options, historySnapshot, apiKey);
            using HttpResponseMessage response = await _http.SendAsync(request, linkedCts.Token).ConfigureAwait(false);
            string responseBody = await response.Content.ReadAsStringAsync(linkedCts.Token).ConfigureAwait(false);
            sw.Stop();

            if (IsStale(myGeneration))
            {
                return new ModelSendResult(false, false, true, null, "Stale response rejected.");
            }

            if (!response.IsSuccessStatusCode)
            {
                string safeBody = SecurityPolicy.RedactSensitiveText(
                    responseBody.Length > 500 ? responseBody[..500] : responseBody,
                    apiKey);
                return new ModelSendResult(
                    false, false, false, null,
                    $"HTTP {(int)response.StatusCode} {response.ReasonPhrase}: {safeBody}");
            }

            (string content, int? promptTokens, int? completionTokens) = ParseProviderResponse(options.Provider, responseBody);
            var assistantMsg = new ChatMessage(
                Role: "assistant",
                Content: content,
                Provider: options.Provider.ToString(),
                Model: options.Model,
                TimestampUtc: DateTimeOffset.UtcNow,
                LatencyMs: sw.ElapsedMilliseconds,
                PromptTokens: promptTokens,
                CompletionTokens: completionTokens);

            lock (_gate)
            {
                if (myGeneration != _requestGeneration)
                {
                    return new ModelSendResult(false, false, true, null, "Stale response rejected.");
                }
                _history.Add(assistantMsg);
            }

            return new ModelSendResult(true, false, false, assistantMsg);
        }
        catch (OperationCanceledException)
        {
            return new ModelSendResult(false, true, false, null, "Request cancelled or timed out.");
        }
        catch (Exception ex)
        {
            string safeErr = SecurityPolicy.RedactSensitiveText(ex.Message, apiKey);
            return new ModelSendResult(false, false, false, null, safeErr);
        }
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(_inFlightCts, linkedCts))
                {
                    _inFlightCts = null;
                }
            }
            linkedCts.Dispose();
        }
    }

    private bool IsStale(long generation)
    {
        lock (_gate) return generation != _requestGeneration;
    }

    public static HttpRequestMessage BuildHttpRequest(
        ModelRequestOptions options,
        IReadOnlyList<ChatMessage> messages,
        string? apiKey)
    {
        string baseUrl = (string.IsNullOrWhiteSpace(options.BaseUrl)
            ? GetDefaultBaseUrl(options.Provider)
            : options.BaseUrl).TrimEnd('/');

        switch (options.Provider)
        {
            case LlmProviderKind.OpenAiCompatible:
            {
                var req = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/chat/completions");
                if (!string.IsNullOrEmpty(apiKey))
                {
                    req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
                }

                var msgArray = new JsonArray();
                if (!string.IsNullOrWhiteSpace(options.SystemPrompt))
                {
                    msgArray.Add(new JsonObject { ["role"] = "system", ["content"] = options.SystemPrompt });
                }
                foreach (ChatMessage m in messages)
                {
                    msgArray.Add(new JsonObject { ["role"] = m.Role, ["content"] = m.Content });
                }

                var body = new JsonObject
                {
                    ["model"] = options.Model,
                    ["messages"] = msgArray,
                    ["temperature"] = options.Temperature,
                    ["max_tokens"] = options.MaxTokens
                };
                req.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
                return req;
            }

            case LlmProviderKind.AnthropicMessages:
            {
                var req = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/messages");
                if (!string.IsNullOrEmpty(apiKey))
                {
                    req.Headers.TryAddWithoutValidation("x-api-key", apiKey);
                }
                req.Headers.TryAddWithoutValidation("anthropic-version", "2023-06-01");

                var msgArray = new JsonArray();
                foreach (ChatMessage m in messages)
                {
                    string role = m.Role.Equals("assistant", StringComparison.OrdinalIgnoreCase) ? "assistant" : "user";
                    msgArray.Add(new JsonObject { ["role"] = role, ["content"] = m.Content });
                }

                var body = new JsonObject
                {
                    ["model"] = options.Model,
                    ["max_tokens"] = options.MaxTokens,
                    ["temperature"] = options.Temperature,
                    ["messages"] = msgArray
                };
                if (!string.IsNullOrWhiteSpace(options.SystemPrompt))
                {
                    body["system"] = options.SystemPrompt;
                }

                req.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
                return req;
            }

            case LlmProviderKind.GoogleGemini:
            {
                string encodedModel = Uri.EscapeDataString(options.Model);
                var req = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/models/{encodedModel}:generateContent");
                if (!string.IsNullOrEmpty(apiKey))
                {
                    req.Headers.TryAddWithoutValidation("x-goog-api-key", apiKey);
                }

                var contents = new JsonArray();
                foreach (ChatMessage m in messages)
                {
                    string role = m.Role.Equals("assistant", StringComparison.OrdinalIgnoreCase) ? "model" : "user";
                    contents.Add(new JsonObject
                    {
                        ["role"] = role,
                        ["parts"] = new JsonArray { new JsonObject { ["text"] = m.Content } }
                    });
                }

                var body = new JsonObject
                {
                    ["contents"] = contents,
                    ["generationConfig"] = new JsonObject
                    {
                        ["temperature"] = options.Temperature,
                        ["maxOutputTokens"] = options.MaxTokens
                    }
                };
                if (!string.IsNullOrWhiteSpace(options.SystemPrompt))
                {
                    body["systemInstruction"] = new JsonObject
                    {
                        ["parts"] = new JsonArray { new JsonObject { ["text"] = options.SystemPrompt } }
                    };
                }

                req.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
                return req;
            }

            default:
                throw new NotSupportedException($"Provider {options.Provider} does not build HTTP requests.");
        }
    }

    public static (string Content, int? PromptTokens, int? CompletionTokens) ParseProviderResponse(
        LlmProviderKind provider,
        string json)
    {
        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement root = doc.RootElement;

        switch (provider)
        {
            case LlmProviderKind.OpenAiCompatible:
            {
                string content = root.GetProperty("choices")[0]
                    .GetProperty("message")
                    .GetProperty("content")
                    .GetString() ?? string.Empty;

                int? promptTokens = null;
                int? completionTokens = null;
                if (root.TryGetProperty("usage", out JsonElement usage))
                {
                    if (usage.TryGetProperty("prompt_tokens", out JsonElement pt) && pt.TryGetInt32(out int p))
                        promptTokens = p;
                    if (usage.TryGetProperty("completion_tokens", out JsonElement ct) && ct.TryGetInt32(out int c))
                        completionTokens = c;
                }
                return (content, promptTokens, completionTokens);
            }

            case LlmProviderKind.AnthropicMessages:
            {
                var sb = new StringBuilder();
                if (root.TryGetProperty("content", out JsonElement contentArr) && contentArr.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement block in contentArr.EnumerateArray())
                    {
                        if (block.TryGetProperty("text", out JsonElement t) && t.ValueKind == JsonValueKind.String)
                        {
                            sb.Append(t.GetString());
                        }
                    }
                }

                int? inputTokens = null;
                int? outputTokens = null;
                if (root.TryGetProperty("usage", out JsonElement usage))
                {
                    if (usage.TryGetProperty("input_tokens", out JsonElement it) && it.TryGetInt32(out int i))
                        inputTokens = i;
                    if (usage.TryGetProperty("output_tokens", out JsonElement ot) && ot.TryGetInt32(out int o))
                        outputTokens = o;
                }
                return (sb.ToString(), inputTokens, outputTokens);
            }

            case LlmProviderKind.GoogleGemini:
            {
                var sb = new StringBuilder();
                if (root.TryGetProperty("candidates", out JsonElement candidates) &&
                    candidates.ValueKind == JsonValueKind.Array &&
                    candidates.GetArrayLength() > 0)
                {
                    JsonElement parts = candidates[0].GetProperty("content").GetProperty("parts");
                    foreach (JsonElement part in parts.EnumerateArray())
                    {
                        if (part.TryGetProperty("text", out JsonElement t) && t.ValueKind == JsonValueKind.String)
                        {
                            sb.Append(t.GetString());
                        }
                    }
                }

                int? promptTokens = null;
                int? completionTokens = null;
                if (root.TryGetProperty("usageMetadata", out JsonElement usage))
                {
                    if (usage.TryGetProperty("promptTokenCount", out JsonElement pt) && pt.TryGetInt32(out int p))
                        promptTokens = p;
                    if (usage.TryGetProperty("candidatesTokenCount", out JsonElement ct) && ct.TryGetInt32(out int c))
                        completionTokens = c;
                }
                return (sb.ToString(), promptTokens, completionTokens);
            }

            default:
                return (json, null, null);
        }
    }

    public string ExportMarkdown()
    {
        ChatMessage[] snapshot = GetHistory().ToArray();
        var sb = new StringBuilder();
        sb.AppendLine("# AI & Automation Studio — Chat Transcript");
        sb.AppendLine();
        foreach (ChatMessage msg in snapshot)
        {
            string roleTitle = msg.Role.Equals("user", StringComparison.OrdinalIgnoreCase) ? "User" : "Assistant";
            sb.Append($"## {roleTitle} ({msg.Provider} · {msg.Model} · {msg.TimestampUtc:yyyy-MM-dd HH:mm:ss} UTC");
            if (msg.LatencyMs.HasValue)
            {
                sb.Append($" · {msg.LatencyMs.Value} ms");
            }
            if (msg.PromptTokens.HasValue || msg.CompletionTokens.HasValue)
            {
                sb.Append($" · {msg.PromptTokens ?? 0}→{msg.CompletionTokens ?? 0} tok");
            }
            sb.AppendLine(")");
            sb.AppendLine();
            sb.AppendLine(msg.Content);
            sb.AppendLine();
        }
        return sb.ToString();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        CancelInFlight();
        if (_ownsHttpClient)
        {
            _http.Dispose();
        }
    }
}
