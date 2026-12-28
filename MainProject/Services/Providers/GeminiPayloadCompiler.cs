using System.Text.Json;
using System.Text.Json.Nodes;
using MyCoolHarness.MainProject.DataModels;
using MyCoolHarness.MainProject.Services.Transcript;

namespace MyCoolHarness.MainProject.Services.Providers;

/// <summary>
/// Compiles harness transcripts, multimodal attachments, thought signatures, thinking budgets,
/// and canonical lowercase tool schemas into Google Gemini <c>v1beta</c> request JSON payloads.
/// </summary>
public static class GeminiPayloadCompiler
{
    const int DefaultContextWindowTokens = 1_048_576;
    const int Gemini4MaxOutputTokens = 1_048_576;
    const int Gemini3MaxOutputTokens = 65_536;
    const int BudgetLowTokens = 1_024;
    const int BudgetMediumTokens = 8_192;
    const int BudgetHighTokens = 24_576;
    const int BudgetXHighTokens = 32_768;

    /// <summary>Default 2026 Gemini 4 and Gemini 3 model catalog used when live listing is unavailable.</summary>
    public static readonly IReadOnlyList<ModelDescriptor> DefaultModels =
    [
        new("gemini-4-neon", "Gemini 4 Neon", LlmProviderKind.GeminiApi, DefaultContextWindowTokens, Gemini4MaxOutputTokens, SupportsThinking: true, SupportsNativeTools: true),
        new("gemini-4-carbon", "Gemini 4 Carbon", LlmProviderKind.GeminiApi, DefaultContextWindowTokens, Gemini4MaxOutputTokens, SupportsThinking: true, SupportsNativeTools: true),
        new("gemini-helium", "Gemini Helium", LlmProviderKind.GeminiApi, DefaultContextWindowTokens, Gemini4MaxOutputTokens, SupportsThinking: true, SupportsNativeTools: true),
        new("gemini-4-hydrogen", "Gemini 4 Hydrogen", LlmProviderKind.GeminiApi, DefaultContextWindowTokens, Gemini4MaxOutputTokens, SupportsThinking: true, SupportsNativeTools: true),
        new("gemini-3.8-flash", "Gemini 3.8 Flash", LlmProviderKind.GeminiApi, DefaultContextWindowTokens, Gemini3MaxOutputTokens, SupportsThinking: true, SupportsNativeTools: true),
        new("gemini-3.5-flash-lite", "Gemini 3.5 Flash-Lite", LlmProviderKind.GeminiApi, DefaultContextWindowTokens, Gemini3MaxOutputTokens, SupportsThinking: true, SupportsNativeTools: true),
        new("gemini-3.1-pro-preview", "Gemini 3.1 Pro Preview", LlmProviderKind.GeminiApi, DefaultContextWindowTokens, Gemini3MaxOutputTokens, SupportsThinking: true, SupportsNativeTools: true),
        new("gemini-3-flash-preview", "Gemini 3 Flash Preview", LlmProviderKind.GeminiApi, DefaultContextWindowTokens, Gemini3MaxOutputTokens, SupportsThinking: true, SupportsNativeTools: true)
    ];

    /// <summary>Builds the Gemini <c>functionDeclarations</c> wrapper object using lowercase JSON Schema types and omitting <c>additionalProperties</c>.</summary>
    /// <param name="tools">Registered tool definitions to expose to the model.</param>
    /// <returns>JSON object suitable for placement inside the request <c>tools</c> array.</returns>
    public static JsonObject BuildToolsDeclaration(IReadOnlyList<ToolDefinition> tools)
    {
        JsonArray declarations = [];
        foreach (ToolDefinition tool in tools)
        {
            JsonObject properties = [];
            JsonArray required = [];
            foreach (ToolParameterSchema param in tool.Parameters)
            {
                JsonObject propertyNode = new()
                {
                    ["type"] = NormalizeSchemaType(param.JsonType),
                    ["description"] = param.Description
                };

                if (string.Equals(param.JsonType, "array", StringComparison.OrdinalIgnoreCase))
                {
                    propertyNode["items"] = new JsonObject { ["type"] = NormalizeSchemaType(param.ArrayItemType ?? "string") };
                }

                if (param.EnumValues is { Count: > 0 })
                {
                    JsonArray enumArray = [];
                    foreach (string value in param.EnumValues)
                    {
                        enumArray.Add(value);
                    }

                    propertyNode["enum"] = enumArray;
                }

                properties[param.Name] = propertyNode;
                if (param.IsRequired)
                {
                    required.Add(param.Name);
                }
            }

            JsonObject parameters = new()
            {
                ["type"] = "object",
                ["properties"] = properties
            };
            if (required.Count > 0)
            {
                parameters["required"] = required;
            }

            declarations.Add(new JsonObject
            {
                ["name"] = tool.Name,
                ["description"] = tool.Description,
                ["parameters"] = parameters
            });
        }

        return new JsonObject { ["functionDeclarations"] = declarations };
    }

    /// <summary>Compiles a full <c>generateContent</c> JSON request payload, failing explicitly if any attachment cannot be read as Base64.</summary>
    /// <param name="request">Turn request containing transcript messages, system prompt, tools, and generation parameters.</param>
    /// <param name="attachmentReader">Optional delegate supplying Base64 bytes and MIME type for each attachment; defaults to <see cref="SessionAttachmentService.Shared"/>.</param>
    /// <param name="payload">Compiled JSON object when compilation succeeds; otherwise null.</param>
    /// <param name="errorCode">Structured error code when compilation fails.</param>
    /// <param name="errorMessage">Human-readable failure detail when compilation fails.</param>
    /// <returns>True when compilation succeeded; false when an attachment payload could not be read.</returns>
    public static bool TryBuildGenerateContentPayload(
        ProviderTurnRequest request,
        Func<AttachmentItem, (bool Ok, string Base64, string MimeType)>? attachmentReader,
        out JsonObject? payload,
        out ProviderErrorCode errorCode,
        out string errorMessage)
    {
        ArgumentNullException.ThrowIfNull(request);
        Func<AttachmentItem, (bool Ok, string Base64, string MimeType)> readAttachment = attachmentReader ?? ReadAttachmentFromService;

        payload = null;
        errorCode = ProviderErrorCode.None;
        errorMessage = string.Empty;

        JsonArray contents = [];
        List<ChatMessage> messages = request.Session.Messages;
        int index = 0;
        while (index < messages.Count)
        {
            ChatMessage message = messages[index];
            switch (message.Role)
            {
                case ChatRole.System:
                    if (!string.IsNullOrWhiteSpace(message.Content))
                    {
                        contents.Add(CreateTextContent("user", $"[Conversation Summary]\n{message.Content.Trim()}"));
                    }

                    index++;
                    break;
                case ChatRole.User:
                    if (!TryBuildUserContent(message, readAttachment, out JsonObject? userNode, out errorMessage))
                    {
                        errorCode = ProviderErrorCode.AttachmentUploadFailed;
                        return false;
                    }

                    if (userNode is not null)
                    {
                        contents.Add(userNode);
                    }

                    index++;
                    break;
                case ChatRole.Assistant:
                    JsonObject? modelNode = BuildModelContent(message);
                    if (modelNode is not null)
                    {
                        contents.Add(modelNode);
                    }

                    index++;
                    break;
                case ChatRole.Tool:
                    if (!TryBuildToolResponseGroup(messages, ref index, readAttachment, out JsonObject? toolNode, out errorMessage))
                    {
                        errorCode = ProviderErrorCode.AttachmentUploadFailed;
                        return false;
                    }

                    if (toolNode is not null)
                    {
                        contents.Add(toolNode);
                    }

                    break;
                default:
                    index++;
                    break;
            }
        }

        JsonObject root = new()
        {
            ["contents"] = contents,
            ["generationConfig"] = BuildGenerationConfig(request)
        };

        if (!string.IsNullOrWhiteSpace(request.SystemPrompt))
        {
            root["systemInstruction"] = CreateTextContent("user", request.SystemPrompt.Trim());
        }

        if (request.Tools.Count > 0)
        {
            root["tools"] = new JsonArray { BuildToolsDeclaration(request.Tools) };
        }

        payload = root;
        return true;
    }

    static bool TryBuildUserContent(
        ChatMessage message,
        Func<AttachmentItem, (bool Ok, string Base64, string MimeType)> readAttachment,
        out JsonObject? contentNode,
        out string errorMessage)
    {
        contentNode = null;
        errorMessage = string.Empty;
        JsonArray parts = [];

        if (!string.IsNullOrEmpty(message.Content))
        {
            parts.Add(new JsonObject { ["text"] = message.Content });
        }

        if (!TryAppendAttachmentParts(parts, message.Attachments, readAttachment, out errorMessage))
        {
            return false;
        }

        if (parts.Count == 0)
        {
            return true;
        }

        contentNode = new JsonObject
        {
            ["role"] = "user",
            ["parts"] = parts
        };
        return true;
    }

    static JsonObject? BuildModelContent(ChatMessage message)
    {
        JsonArray parts = [];
        if (!string.IsNullOrEmpty(message.Content))
        {
            parts.Add(new JsonObject { ["text"] = message.Content });
        }

        foreach (ToolCallRecord call in message.ToolCalls)
        {
            JsonObject part = new()
            {
                ["functionCall"] = new JsonObject
                {
                    ["name"] = call.ToolName,
                    ["args"] = ParseJsonObjectOrEmpty(call.ArgumentsJson)
                }
            };

            if (!string.IsNullOrWhiteSpace(call.ThoughtSignature))
            {
                part["thoughtSignature"] = call.ThoughtSignature;
            }

            parts.Add(part);
        }

        return parts.Count == 0
            ? null
            : new JsonObject { ["role"] = "model", ["parts"] = parts };
    }

    static bool TryBuildToolResponseGroup(
        List<ChatMessage> messages,
        ref int index,
        Func<AttachmentItem, (bool Ok, string Base64, string MimeType)> readAttachment,
        out JsonObject? contentNode,
        out string errorMessage)
    {
        contentNode = null;
        errorMessage = string.Empty;
        JsonArray parts = [];

        while (index < messages.Count && messages[index].Role == ChatRole.Tool)
        {
            ChatMessage toolMessage = messages[index];
            string toolName = toolMessage.ToolCalls.FirstOrDefault()?.ToolName ?? "tool_result";
            parts.Add(new JsonObject
            {
                ["functionResponse"] = new JsonObject
                {
                    ["name"] = toolName,
                    ["response"] = new JsonObject { ["result"] = toolMessage.Content }
                }
            });

            if (!TryAppendAttachmentParts(parts, toolMessage.Attachments, readAttachment, out errorMessage))
            {
                return false;
            }

            index++;
        }

        if (parts.Count == 0)
        {
            return true;
        }

        contentNode = new JsonObject
        {
            ["role"] = "user",
            ["parts"] = parts
        };
        return true;
    }

    static bool TryAppendAttachmentParts(
        JsonArray parts,
        IReadOnlyList<AttachmentItem>? attachments,
        Func<AttachmentItem, (bool Ok, string Base64, string MimeType)> readAttachment,
        out string errorMessage)
    {
        errorMessage = string.Empty;
        if (attachments is null || attachments.Count == 0)
        {
            return true;
        }

        foreach (AttachmentItem item in attachments)
        {
            (bool ok, string base64, string mimeType) = readAttachment(item);
            if (!ok || string.IsNullOrWhiteSpace(base64))
            {
                errorMessage = $"Failed to read attachment bytes for '{item.FileName}' ({item.StoragePath}).";
                return false;
            }

            parts.Add(new JsonObject
            {
                ["inlineData"] = new JsonObject
                {
                    ["mimeType"] = string.IsNullOrWhiteSpace(mimeType) ? item.MimeType : mimeType,
                    ["data"] = base64
                }
            });
        }

        return true;
    }

    static JsonObject BuildGenerationConfig(ProviderTurnRequest request)
    {
        JsonObject config = new()
        {
            ["temperature"] = request.Temperature
        };

        if (request.MaxOutputTokens > 0)
        {
            config["maxOutputTokens"] = request.MaxOutputTokens;
        }

        int budget = request.ThinkingLevel switch
        {
            ThinkingLevel.Off => 0,
            ThinkingLevel.Low => BudgetLowTokens,
            ThinkingLevel.Medium => BudgetMediumTokens,
            ThinkingLevel.High => BudgetHighTokens,
            ThinkingLevel.XHigh => BudgetXHighTokens,
            _ => BudgetHighTokens
        };

        config["thinkingConfig"] = request.ThinkingLevel == ThinkingLevel.Off
            ? new JsonObject { ["thinkingBudget"] = 0 }
            : new JsonObject { ["includeThoughts"] = true, ["thinkingBudget"] = budget };

        return config;
    }

    static JsonObject CreateTextContent(string role, string text) =>
        new()
        {
            ["role"] = role,
            ["parts"] = new JsonArray { new JsonObject { ["text"] = text } }
        };

    static JsonObject ParseJsonObjectOrEmpty(string rawJson)
    {
        if (string.IsNullOrWhiteSpace(rawJson))
        {
            return [];
        }

        try
        {
            return JsonNode.Parse(rawJson) as JsonObject ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    static (bool Ok, string Base64, string MimeType) ReadAttachmentFromService(AttachmentItem item) =>
        SessionAttachmentService.Shared.TryReadBase64Payload(item, out string base64, out string mimeType)
            ? (true, base64, mimeType)
            : (false, string.Empty, string.Empty);

    internal static string NormalizeSchemaType(string rawType) =>
        rawType.Trim().ToLowerInvariant() switch
        {
            "int" or "int32" or "int64" or "integer" => "integer",
            "float" or "double" or "decimal" or "number" => "number",
            "bool" or "boolean" => "boolean",
            "array" or "list" => "array",
            "object" => "object",
            _ => "string"
        };
}
