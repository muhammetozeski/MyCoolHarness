using System.Text.Json;
using System.Text.Json.Serialization;
using MyCoolHarness.MainProject.DataModels;

namespace MyCoolHarness.MainProject.Services.Transcript;

/// <summary>
/// Serializes <see cref="HarnessSession"/> transcripts to UTF-8 JSON, validates session identifiers, and projects sidebar summary records.
/// </summary>
public static class TranscriptSerializer
{
    static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = false,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    /// <summary>Serializes a session object to compact UTF-8 JSON bytes.</summary>
    /// <param name="session">Session instance to serialize.</param>
    /// <returns>UTF-8 JSON byte array.</returns>
    public static byte[] SerializeSession(HarnessSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        return JsonSerializer.SerializeToUtf8Bytes(session, SerializerOptions);
    }

    /// <summary>Deserializes UTF-8 JSON bytes back into a <see cref="HarnessSession"/> instance.</summary>
    /// <param name="utf8Json">UTF-8 JSON payload bytes.</param>
    /// <returns>Deserialized session, or null when the payload is empty or invalid JSON.</returns>
    public static HarnessSession? DeserializeSession(byte[] utf8Json)
    {
        if (utf8Json.Length == 0)
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<HarnessSession>(utf8Json, SerializerOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Builds a lightweight summary record from a loaded session.</summary>
    /// <param name="session">Loaded session instance.</param>
    /// <returns>Summary record suitable for sidebar listing.</returns>
    public static SessionSummary BuildSummary(HarnessSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        return new SessionSummary(
            session.Id,
            session.Title,
            session.WorkingDirectory,
            session.ProviderKind,
            session.ModelId,
            session.IsEphemeral,
            session.Messages.Count,
            session.UpdatedAtUtc,
            IsLockedByPassword: false);
    }

    /// <summary>Creates a placeholder summary for a persisted session whose password vault is currently locked.</summary>
    /// <param name="sessionId">Filename-derived session identifier.</param>
    /// <param name="lastWriteUtc">Last file modification timestamp in UTC.</param>
    /// <returns>Locked summary record.</returns>
    public static SessionSummary BuildLockedSummary(string sessionId, DateTimeOffset lastWriteUtc) =>
        new(
            sessionId,
            "Locked Session",
            string.Empty,
            LlmProviderKind.AiStudioWeb,
            string.Empty,
            IsEphemeral: false,
            MessageCount: 0,
            lastWriteUtc,
            IsLockedByPassword: true);

    /// <summary>Validates that <paramref name="sessionId"/> is a safe single path segment without traversal characters.</summary>
    /// <param name="sessionId">Candidate session identifier.</param>
    /// <returns>Trimmed validated session identifier.</returns>
    public static string ValidateSessionId(string sessionId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        string trimmed = sessionId.Trim();
        if (!IsSafeSessionId(trimmed))
        {
            throw new ArgumentException($"Invalid session identifier '{sessionId}'.", nameof(sessionId));
        }

        return trimmed;
    }

    /// <summary>Checks whether <paramref name="sessionId"/> contains only safe identifier characters.</summary>
    /// <param name="sessionId">Candidate identifier.</param>
    /// <returns>True if safe for filesystem naming; otherwise false.</returns>
    public static bool IsSafeSessionId(string? sessionId)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            return false;
        }

        foreach (char ch in sessionId)
        {
            if (!(char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_'))
            {
                return false;
            }
        }

        return true;
    }
}
