#if WINDOWS
using System.Text.Json;
using MyCoolHarness.MainProject.DataModels;
using MyCoolHarness.MainProject.Infrastructure;
using Polly.Timeout;
using static MyCoolHarness.MainProject.zTests.Logger;

namespace MyCoolHarness.Platforms.Windows;

/// <summary>Attaches local disk files to AI Studio's <c>&lt;input type="file"&gt;</c> element using Chrome DevTools Protocol DOM commands.</summary>
internal static class AiStudioCdpUploader
{
    const bool IsLogEnabled = true;
    const int InputPollRetryCount = 5;
    const int InputPollRetryDelayMs = 200;
    const int InputPollAttemptTimeoutSeconds = 5;
    const int InputPollTotalTimeoutSeconds = 10;
    static readonly JsonDocumentOptions CdpJsonOptions = new() { MaxDepth = 512 };

    const string ClickInsertAssetsJs = """
        (() => {
            const selectors = [
                'ms-add-media-button button',
                'button[aria-label*="Insert assets" i]',
                'button[aria-label*="Add media" i]',
                'button[aria-label*="Insert files" i]',
                'button[aria-label*="Add files" i]',
                'button[aria-label*="Upload" i]'
            ];
            for (const selector of selectors) {
                const candidate = document.querySelector(selector);
                if (candidate && !candidate.disabled) {
                    candidate.click();
                    return 'clicked:' + selector;
                }
            }
            const promptButtons = Array.from(document.querySelectorAll('ms-prompt-box button'));
            for (const btn of promptButtons) {
                const label = (btn.getAttribute('aria-label') || '') + ' ' + (btn.textContent || '');
                if (/insert|add_circle|^\s*\+\s*$/i.test(label.trim()) && !btn.disabled) {
                    btn.click();
                    return 'clicked:prompt-button';
                }
            }
            return 'not-found';
        })()
        """;

    /// <summary>Finds or reveals an <c>input[type="file"]</c> node, assigns <paramref name="filePaths"/> via <c>DOM.setFileInputFiles</c>, and verifies the attached file count.</summary>
    /// <param name="entry">Target initialized AI Studio session window.</param>
    /// <param name="filePaths">Fully qualified local disk paths to attach.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Verified upload outcome with actual attached file count and failure reason when unsuccessful.</returns>
    public static async Task<AiStudioFileUploadResult> UploadDiskFilesAsync(
        SessionWindowEntry entry,
        string[] filePaths,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(filePaths);

        if (!entry.HasCoreWebView || entry.IsClosed || entry.HostDispatcherQueue is null)
        {
            return new AiStudioFileUploadResult(false, 0, "AI Studio session window is not initialized.");
        }

        if (filePaths.Length == 0)
        {
            return new AiStudioFileUploadResult(false, 0, "No file paths were supplied for upload.");
        }

        string[] normalizedPaths = ValidateAndNormalizePaths(filePaths, out string? validationError);
        if (validationError is not null)
        {
            return new AiStudioFileUploadResult(false, 0, validationError);
        }

        try
        {
            string enableResponse = await AiStudioSessionWindow.CallCdpAsync(entry, "DOM.enable", "{}", ct).WaitAsync(ct);
            ThrowIfCdpError(enableResponse, "DOM.enable");

            int[] nodeIds = await FindOrRevealFileInputNodeIdsAsync(entry, ct).WaitAsync(ct);
            if (nodeIds.Length == 0)
            {
                return new AiStudioFileUploadResult(false, 0, "Could not locate or reveal input[type=\"file\"] in AI Studio.");
            }

            int targetNodeId = await SelectBestFileInputNodeAsync(entry, nodeIds, normalizedPaths.Length > 1, ct).WaitAsync(ct);
            string setFilesPayload = JsonSerializer.Serialize(new { files = normalizedPaths, nodeId = targetNodeId });
            string setFilesResponse = await AiStudioSessionWindow.CallCdpAsync(entry, "DOM.setFileInputFiles", setFilesPayload, ct).WaitAsync(ct);
            if (TryGetCdpError(setFilesResponse, out string? cdpError))
            {
                return new AiStudioFileUploadResult(false, 0, $"DOM.setFileInputFiles failed: {cdpError}");
            }

            int attachedCount = await ReadInputFileCountAsync(entry, targetNodeId, ct).WaitAsync(ct);
            if (attachedCount <= 0)
            {
                return new AiStudioFileUploadResult(false, 0, "File input did not report any attached files after DOM.setFileInputFiles.");
            }

            if (attachedCount < normalizedPaths.Length)
            {
                return new AiStudioFileUploadResult(
                    false,
                    attachedCount,
                    $"Only {attachedCount} of {normalizedPaths.Length} requested files attached.");
            }

            Log($"[AiStudioCdpUploader] Attached {attachedCount} file(s) via CDP on session '{entry.SessionId}'.", isRun: IsLogEnabled);
            return new AiStudioFileUploadResult(true, attachedCount, string.Empty);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            Log($"[AiStudioCdpUploader] Upload failed on session '{entry.SessionId}': {ex.Message}", LogLevel.Warning, isRun: IsLogEnabled);
            return new AiStudioFileUploadResult(false, 0, ex.Message);
        }
    }

    static string[] ValidateAndNormalizePaths(string[] filePaths, out string? errorMessage)
    {
        List<string> normalized = [];
        foreach (string rawPath in filePaths)
        {
            if (string.IsNullOrWhiteSpace(rawPath))
            {
                errorMessage = "One of the supplied file paths is empty.";
                return [];
            }

            if (!Path.IsPathFullyQualified(rawPath))
            {
                errorMessage = $"Supplied file path must be fully qualified: {rawPath}";
                return [];
            }

            string fullPath = Path.GetFullPath(rawPath);
            if (!File.Exists(fullPath))
            {
                errorMessage = $"File not found on disk: {fullPath}";
                return [];
            }

            normalized.Add(fullPath);
        }

        errorMessage = null;
        return [.. normalized];
    }

    static async Task<int[]> FindOrRevealFileInputNodeIdsAsync(SessionWindowEntry entry, CancellationToken ct)
    {
        int[] existing = await QueryFileInputNodeIdsAsync(entry, ct).WaitAsync(ct);
        if (existing.Length > 0)
        {
            return existing;
        }

        string? clickResult = await AiStudioSessionWindow.EvaluateCdpRuntimeAsync(entry, ClickInsertAssetsJs, false, ct).WaitAsync(ct);
        Log($"[AiStudioCdpUploader] Triggered AI Studio insert button: '{clickResult ?? "null"}'.", isRun: IsLogEnabled);
        if (string.IsNullOrEmpty(clickResult) || clickResult.Equals("not-found", StringComparison.Ordinal))
        {
            return [];
        }

        try
        {
            return await Resilience.ExecuteResilientlyAsync(
                async token =>
                {
                    int[] found = await QueryFileInputNodeIdsAsync(entry, token).WaitAsync(token);
                    return found.Length > 0 ? found : throw new FileInputNotReadyException();
                },
                static ex => ex is FileInputNotReadyException,
                cancellationToken: ct,
                retryCount: InputPollRetryCount,
                attemptTimeout: TimeSpan.FromSeconds(InputPollAttemptTimeoutSeconds),
                totalTimeout: TimeSpan.FromSeconds(InputPollTotalTimeoutSeconds),
                retryDelay: TimeSpan.FromMilliseconds(InputPollRetryDelayMs)).WaitAsync(ct);
        }
        catch (FileInputNotReadyException)
        {
            return [];
        }
        catch (TimeoutRejectedException)
        {
            Log($"[AiStudioCdpUploader] Timed out waiting for input[type=\"file\"] on session '{entry.SessionId}'.", LogLevel.Warning, isRun: IsLogEnabled);
            return [];
        }
    }

    static async Task<int[]> QueryFileInputNodeIdsAsync(SessionWindowEntry entry, CancellationToken ct)
    {
        string docResponse = await AiStudioSessionWindow.CallCdpAsync(
            entry,
            "DOM.getDocument",
            """{"depth":-1,"pierce":true}""",
            ct).WaitAsync(ct);
        ThrowIfCdpError(docResponse, "DOM.getDocument");

        using JsonDocument doc = JsonDocument.Parse(docResponse, CdpJsonOptions);
        if (!doc.RootElement.TryGetProperty("root", out JsonElement root) ||
            !root.TryGetProperty("nodeId", out JsonElement rootNodeIdElement) ||
            rootNodeIdElement.ValueKind != JsonValueKind.Number ||
            !rootNodeIdElement.TryGetInt32(out int rootNodeId) ||
            rootNodeId <= 0)
        {
            return [];
        }

        string queryPayload = JsonSerializer.Serialize(new
        {
            nodeId = rootNodeId,
            selector = "input[type=\"file\"]"
        });
        string queryResponse = await AiStudioSessionWindow.CallCdpAsync(entry, "DOM.querySelectorAll", queryPayload, ct).WaitAsync(ct);
        ThrowIfCdpError(queryResponse, "DOM.querySelectorAll");

        using JsonDocument queryDoc = JsonDocument.Parse(queryResponse);
        if (!queryDoc.RootElement.TryGetProperty("nodeIds", out JsonElement nodeIdsElement) ||
            nodeIdsElement.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        List<int> nodeIds = [];
        foreach (JsonElement item in nodeIdsElement.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.Number && item.TryGetInt32(out int nodeId) && nodeId > 0)
            {
                nodeIds.Add(nodeId);
            }
        }

        return [.. nodeIds];
    }

    static async Task<int> SelectBestFileInputNodeAsync(
        SessionWindowEntry entry,
        int[] nodeIds,
        bool preferMultiple,
        CancellationToken ct)
    {
        if (!preferMultiple || nodeIds.Length == 1)
        {
            return nodeIds[0];
        }

        foreach (int nodeId in nodeIds)
        {
            string payload = JsonSerializer.Serialize(new { nodeId, depth = 0 });
            string response = await AiStudioSessionWindow.CallCdpAsync(entry, "DOM.describeNode", payload, ct).WaitAsync(ct);
            ThrowIfCdpError(response, "DOM.describeNode");

            using JsonDocument doc = JsonDocument.Parse(response);
            if (!doc.RootElement.TryGetProperty("node", out JsonElement node) ||
                !node.TryGetProperty("attributes", out JsonElement attributes) ||
                attributes.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            JsonElement[] items = [.. attributes.EnumerateArray()];
            for (int index = 0; index + 1 < items.Length; index += 2)
            {
                if (items[index].ValueKind == JsonValueKind.String &&
                    string.Equals(items[index].GetString(), "multiple", StringComparison.OrdinalIgnoreCase))
                {
                    return nodeId;
                }
            }
        }

        return nodeIds[0];
    }

    static async Task<int> ReadInputFileCountAsync(SessionWindowEntry entry, int nodeId, CancellationToken ct)
    {
        string resolvePayload = JsonSerializer.Serialize(new { nodeId });
        string resolveResponse = await AiStudioSessionWindow.CallCdpAsync(entry, "DOM.resolveNode", resolvePayload, ct).WaitAsync(ct);
        ThrowIfCdpError(resolveResponse, "DOM.resolveNode");

        using JsonDocument resolveDoc = JsonDocument.Parse(resolveResponse);
        if (!resolveDoc.RootElement.TryGetProperty("object", out JsonElement obj) ||
            !obj.TryGetProperty("objectId", out JsonElement objectIdElement) ||
            objectIdElement.ValueKind != JsonValueKind.String)
        {
            return 0;
        }

        string? objectId = objectIdElement.GetString();
        if (string.IsNullOrEmpty(objectId))
        {
            return 0;
        }

        string callPayload = JsonSerializer.Serialize(new
        {
            objectId,
            functionDeclaration = "function() { return this && this.files ? this.files.length : 0; }",
            returnByValue = true
        });
        string callResponse = await AiStudioSessionWindow.CallCdpAsync(entry, "Runtime.callFunctionOn", callPayload, ct).WaitAsync(ct);
        ThrowIfCdpError(callResponse, "Runtime.callFunctionOn");

        using JsonDocument callDoc = JsonDocument.Parse(callResponse);
        if (TryGetCdpExceptionDetails(callDoc.RootElement, out string? exceptionMessage))
        {
            throw new InvalidOperationException($"Runtime.callFunctionOn exception: {exceptionMessage}");
        }

        if (callDoc.RootElement.TryGetProperty("result", out JsonElement result) &&
            result.TryGetProperty("value", out JsonElement value) &&
            value.ValueKind == JsonValueKind.Number &&
            value.TryGetInt32(out int fileCount))
        {
            return fileCount;
        }

        return 0;
    }

    /// <summary>Inspects a raw CDP JSON response for a non-null <c>error</c> object or malformed JSON payload.</summary>
    /// <param name="responseJson">Raw JSON response returned by Chromium.</param>
    /// <param name="errorMessage">Extracted error detail when returning true.</param>
    /// <returns>True when the response reports a CDP error or cannot be parsed as JSON.</returns>
    internal static bool TryGetCdpError(string responseJson, out string? errorMessage)
    {
        errorMessage = null;
        if (string.IsNullOrWhiteSpace(responseJson)) return false;

        try
        {
            using JsonDocument doc = JsonDocument.Parse(responseJson, CdpJsonOptions);
            if (doc.RootElement.ValueKind != JsonValueKind.Object ||
                !doc.RootElement.TryGetProperty("error", out JsonElement errorElement) ||
                errorElement.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            {
                return false;
            }

            errorMessage = errorElement.ValueKind == JsonValueKind.Object &&
                errorElement.TryGetProperty("message", out JsonElement msg) &&
                msg.ValueKind == JsonValueKind.String
                ? msg.GetString() ?? errorElement.GetRawText()
                : errorElement.GetRawText();
            return true;
        }
        catch (JsonException ex)
        {
            errorMessage = $"Malformed CDP JSON response: {ex.Message}";
            return true;
        }
    }

    /// <summary>Throws an <see cref="InvalidOperationException"/> when a CDP JSON response contains an error payload.</summary>
    /// <param name="responseJson">Raw JSON response returned by Chromium.</param>
    /// <param name="methodName">CDP method name included in the error message.</param>
    internal static void ThrowIfCdpError(string responseJson, string methodName)
    {
        if (TryGetCdpError(responseJson, out string? errorMessage))
        {
            throw new InvalidOperationException($"{methodName} failed: {errorMessage}");
        }
    }

    /// <summary>Extracts JavaScript exception text from a CDP <c>Runtime</c> response element when <c>exceptionDetails</c> is present.</summary>
    /// <param name="root">Parsed root JSON element of the CDP response.</param>
    /// <param name="exceptionMessage">Extracted exception summary when returning true.</param>
    /// <returns>True when <c>exceptionDetails</c> is present and non-null.</returns>
    internal static bool TryGetCdpExceptionDetails(JsonElement root, out string? exceptionMessage)
    {
        exceptionMessage = null;
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("exceptionDetails", out JsonElement details) ||
            details.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return false;
        }

        exceptionMessage = details.ValueKind == JsonValueKind.Object &&
            details.TryGetProperty("text", out JsonElement textProp) &&
            textProp.ValueKind == JsonValueKind.String
            ? textProp.GetString() ?? "JavaScript exception"
            : details.GetRawText();
        return true;
    }

    sealed class FileInputNotReadyException() : Exception("File input element is not yet present in the DOM.");
}
#endif
