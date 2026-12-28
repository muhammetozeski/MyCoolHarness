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
    const bool IsLogEnabled = true;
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
        ArgumentNullException.ThrowIfNull(tools);
        JsonArray declarations = [];
        foreach (ToolDefinition tool in tools)
        {
            ArgumentNullException.ThrowIfNull(tool);
            JsonObject properties = [];
            JsonArray required = [];
            IReadOnlyList<ToolParameterSchema> toolParameters = tool.Parameters ?? [];
            foreach (ToolParameterSchema param in toolParameters)
            {
                if (param is null || string.IsNullOrWhiteSpace(param.Name)) continue;
                JsonObject propertyNode = new()
                {
                    ["type"] = NormalizeSchemaType(param.JsonType),
                    ["description"] = param.Description ?? string.Empty
                };

                if (string.Equals(param.JsonType, "array", StringComparison.OrdinalIgnoreCase))
                    propertyNode["items"] = new JsonObject { ["type"] = NormalizeSchemaType(param.ArrayItemType ?? "string") };

                if (param.EnumValues is { Count: > 0 })
                {
                    JsonArray enumArray = [];
                    foreach (string value in param.EnumValues) enumArray.Add(value);
                    propertyNode["enum"] = enumArray;
                }

                properties[param.Name] = propertyNode;
                if (param.IsRequired) required.Add(param.Name);
            }

            JsonObject parameters = new() { ["type"] = "object", ["properties"] = properties };
            if (required.Count > 0) parameters["required"] = required;

            declarations.Add(new JsonObject
            {
                ["name"] = tool.Name,
                ["description"] = tool.Description ?? string.Empty,
                ["parameters"] = parameters
            });
        }

        return new JsonObject { ["functionDeclarations"] = declarations };
    }

    /// <summary>Compiles a full <c>generateContent</c> JSON request payload, failing explicitly if inputs, tool arguments, tool names, or attachments are invalid.</summary>
    /// <param name="request">Turn request containing transcript messages, system prompt, tools, and generation parameters.</param>
    /// <param name="attachmentReader">Optional delegate supplying Base64 bytes and MIME type for each attachment; defaults to <see cref="SessionAttachmentService.Shared"/>.</param>
    /// <param name="payload">Compiled JSON object when compilation succeeds; otherwise null.</param>
    /// <param name="errorCode">Structured error code when compilation fails.</param>
    /// <param name="errorMessage">Human-readable failure detail when compilation fails.</param>
    /// <returns>True when compilation succeeded; false when payload compilation failed.</returns>
    public static bool TryBuildGenerateContentPayload(
        ProviderTurnRequest request,
        Func<AttachmentItem, (bool Ok, string Base64, string MimeType)>? attachmentReader,
        out JsonObject? payload,
        out ProviderErrorCode errorCode,
        out string errorMessage)
    {
        ArgumentNullException.ThrowIfNull(request);
        payload = null;
        errorCode = ProviderErrorCode.None;
        errorMessage = string.Empty;

        if (request.Session is null)
        {
            errorCode = ProviderErrorCode.ProtocolError;
            errorMessage = "Turn request session is null.";
            return false;
        }

        Func<AttachmentItem, (bool Ok, string Base64, string MimeType)> readAttachment = attachmentReader ?? ReadAttachmentFromService;
        JsonArray contents = [];
        List<ChatMessage> messages = request.Session.Messages ?? [];
        int index = 0;
        while (index < messages.Count)
        {
            ChatMessage message = messages[index];
            switch (message.Role)
            {
                case ChatRole.System:
                    if (!string.IsNullOrWhiteSpace(message.Content))
                        contents.Add(CreateTextContent("user", $"[Conversation Summary]\n{message.Content.Trim()}"));
                    index++;
                    break;
                case ChatRole.User:
                    if (!TryBuildUserContent(message, readAttachment, out JsonObject? userNode, out errorMessage))
                    {
                        errorCode = ProviderErrorCode.AttachmentUploadFailed;
                        return false;
                    }

                    if (userNode is not null) contents.Add(userNode);
                    index++;
                    break;
                case ChatRole.Assistant:
                    if (!TryBuildModelContent(message, out JsonObject? modelNode, out errorCode, out errorMessage))
                        return false;

                    if (modelNode is not null) contents.Add(modelNode);
                    index++;
                    break;
                case ChatRole.Tool:
                    if (!TryBuildToolResponseGroup(messages, ref index, readAttachment, out JsonObject? toolNode, out errorCode, out errorMessage))
                        return false;

                    if (toolNode is not null) contents.Add(toolNode);
                    break;
                default:
                    index++;
                    break;
            }
        }

        JsonObject root = new() { ["contents"] = contents, ["generationConfig"] = BuildGenerationConfig(request) };
        if (!string.IsNullOrWhiteSpace(request.SystemPrompt))
            root["systemInstruction"] = CreateTextContent("user", request.SystemPrompt.Trim());

        IReadOnlyList<ToolDefinition> tools = request.Tools ?? [];
        if (tools.Count > 0) root["tools"] = new JsonArray { BuildToolsDeclaration(tools) };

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
            parts.Add(new JsonObject { ["text"] = message.Content });

        if (!TryAppendAttachmentParts(parts, message.Attachments, readAttachment, out errorMessage))
            return false;

        if (parts.Count == 0) return true;
        contentNode = new JsonObject { ["role"] = "user", ["parts"] = parts };
        return true;
    }

    static bool TryBuildModelContent(
        ChatMessage message,
        out JsonObject? contentNode,
        out ProviderErrorCode errorCode,
        out string errorMessage)
    {
        contentNode = null;
        errorCode = ProviderErrorCode.None;
        errorMessage = string.Empty;
        JsonArray parts = [];

        if (!string.IsNullOrEmpty(message.Content))
            parts.Add(new JsonObject { ["text"] = message.Content });

        foreach (ToolCallRecord call in message.ToolCalls ?? [])
        {
            if (call is null) continue;
            if (string.IsNullOrWhiteSpace(call.ToolName))
            {
                errorCode = ProviderErrorCode.ProtocolError;
                errorMessage = $"Assistant message '{message.Id}' contains a tool call without a tool name.";
                return false;
            }

            if (!TryParseArgumentsObject(call.ArgumentsJson, call.ToolName, out JsonObject argsObject, out errorMessage))
            {
                errorCode = ProviderErrorCode.ProtocolError;
                return false;
            }

            JsonObject part = new()
            {
                ["functionCall"] = new JsonObject { ["name"] = call.ToolName, ["args"] = argsObject }
            };
            if (!string.IsNullOrWhiteSpace(call.ThoughtSignature)) part["thoughtSignature"] = call.ThoughtSignature;
            parts.Add(part);
        }

        if (parts.Count > 0) contentNode = new JsonObject { ["role"] = "model", ["parts"] = parts };
        return true;
    }

    static bool TryBuildToolResponseGroup(
        List<ChatMessage> messages,
        ref int index,
        Func<AttachmentItem, (bool Ok, string Base64, string MimeType)> readAttachment,
        out JsonObject? contentNode,
        out ProviderErrorCode errorCode,
        out string errorMessage)
    {
        contentNode = null;
        errorCode = ProviderErrorCode.None;
        errorMessage = string.Empty;
        JsonArray parts = [];

        while (index < messages.Count && messages[index].Role == ChatRole.Tool)
        {
            ChatMessage toolMessage = messages[index];
            string? toolName = toolMessage.ToolCalls?.FirstOrDefault(static call => call is not null && !string.IsNullOrWhiteSpace(call.ToolName))?.ToolName;
            if (string.IsNullOrWhiteSpace(toolName))
            {
                errorCode = ProviderErrorCode.ProtocolError;
                errorMessage = $"Tool response message '{toolMessage.Id}' is missing its originating tool name.";
                return false;
            }

            parts.Add(new JsonObject
            {
                ["functionResponse"] = new JsonObject
                {
                    ["name"] = toolName,
                    ["response"] = new JsonObject { ["result"] = toolMessage.Content ?? string.Empty }
                }
            });

            if (!TryAppendAttachmentParts(parts, toolMessage.Attachments, readAttachment, out errorMessage))
            {
                errorCode = ProviderErrorCode.AttachmentUploadFailed;
                return false;
            }

            index++;
        }

        if (parts.Count > 0) contentNode = new JsonObject { ["role"] = "user", ["parts"] = parts };
        return true;
    }

    static bool TryAppendAttachmentParts(
        JsonArray parts,
        IReadOnlyList<AttachmentItem>? attachments,
        Func<AttachmentItem, (bool Ok, string Base64, string MimeType)> readAttachment,
        out string errorMessage)
    {
        errorMessage = string.Empty;
        if (attachments is null || attachments.Count == 0) return true;

        foreach (AttachmentItem item in attachments)
        {
            if (item is null)
            {
                errorMessage = "Message attachment entry is null.";
                return false;
            }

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
        JsonObject config = new() { ["temperature"] = request.Temperature };
        if (request.MaxOutputTokens > 0) config["maxOutputTokens"] = request.MaxOutputTokens;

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
        new() { ["role"] = role, ["parts"] = new JsonArray { new JsonObject { ["text"] = text } } };

    static bool TryParseArgumentsObject(string? rawJson, string toolName, out JsonObject argsObject, out string errorMessage)
    {
        argsObject = [];
        errorMessage = string.Empty;
        if (string.IsNullOrWhiteSpace(rawJson)) return true;

        try
        {
            if (JsonNode.Parse(rawJson) is JsonObject parsedObject)
            {
                argsObject = parsedObject;
                return true;
            }

            errorMessage = $"Tool call '{toolName}' arguments JSON must be an object.";
            Log($"[GeminiPayloadCompiler] {errorMessage}", LogLevel.Warning, isRun: IsLogEnabled);
            return false;
        }
        catch (JsonException ex)
        {
            errorMessage = $"Tool call '{toolName}' has malformed arguments JSON: {ex.Message}";
            Log($"[GeminiPayloadCompiler] {errorMessage}", LogLevel.Warning, isRun: IsLogEnabled);
            return false;
        }
    }

    static (bool Ok, string Base64, string MimeType) ReadAttachmentFromService(AttachmentItem item) =>
        SessionAttachmentService.Shared.TryReadBase64Payload(item, out string base64, out string mimeType)
            ? (true, base64, mimeType)
            : (false, string.Empty, string.Empty);

    internal static string NormalizeSchemaType(string? rawType) =>
        (rawType ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "int" or "int32" or "int64" or "integer" => "integer",
            "float" or "double" or "decimal" or "number" => "number",
            "bool" or "boolean" => "boolean",
            "array" or "list" => "array",
            "object" => "object",
            _ => "string"
        };
}
