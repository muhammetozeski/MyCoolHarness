using System.Collections.Concurrent;
using System.Security.Cryptography;
using MyCoolHarness.MainProject.DataModels;

namespace MyCoolHarness.MainProject.Services.Tools;

/// <summary>
/// Captures full-byte file snapshots before mutating tool calls and restores them on demand.
/// Ephemeral sessions keep snapshots exclusively in memory under <c>ephemeral://checkpoint/</c>.
/// </summary>
public sealed class FileCheckpointService
{
    const bool IsLogEnabled = true;

    /// <summary>Shared singleton instance.</summary>
    public static readonly FileCheckpointService Shared = new();

    static readonly string DiskRoot = Path.Combine(AppPaths.AppCache, "Checkpoints");

    readonly ConcurrentDictionary<string, FileCheckpointRecord> _records = new(StringComparer.Ordinal);
    readonly ConcurrentDictionary<string, byte[]> _ephemeralSnapshots = new(StringComparer.Ordinal);

    /// <summary>Captures a pre-modification snapshot of <paramref name="targetPath"/>.</summary>
    /// <param name="sessionId">Owning session identifier.</param>
    /// <param name="targetPath">Filesystem path about to be created, edited, or deleted.</param>
    /// <param name="isEphemeral">When true, stores snapshot bytes only in RAM with zero disk writes.</param>
    /// <param name="cancellationToken">Cancellation token for reading the source file.</param>
    /// <returns>The recorded checkpoint metadata.</returns>
    public async Task<FileCheckpointRecord> CaptureAsync(
        string sessionId,
        string targetPath,
        bool isEphemeral,
        CancellationToken cancellationToken = default)
    {
        using IDisposable? ephemeralScope = isEphemeral ? BeginEphemeralScope() : null;
        string fullPath = Path.GetFullPath(targetPath);
        string safeSession = ToolOutputGuard.SanitizeSegment(sessionId);
        string checkpointId = Guid.NewGuid().ToString("N");
        bool existedBefore = File.Exists(fullPath);
        string storageRef;

        if (isEphemeral)
        {
            storageRef = $"{AppConstants.EphemeralCheckpointPrefix}{safeSession}/{checkpointId}";
            if (existedBefore)
            {
                _ephemeralSnapshots[storageRef] = await File.ReadAllBytesAsync(fullPath, cancellationToken).ConfigureAwait(false);
            }
        }
        else
        {
            string sessionDirectory = Path.Combine(DiskRoot, safeSession);
            storageRef = Path.Combine(sessionDirectory, $"{checkpointId}.bak");
            if (existedBefore)
            {
                Directory.CreateDirectory(sessionDirectory);
                byte[] bytes = await File.ReadAllBytesAsync(fullPath, cancellationToken).ConfigureAwait(false);
                string tempPath = storageRef + ".tmp";
                await File.WriteAllBytesAsync(tempPath, bytes, cancellationToken).ConfigureAwait(false);
                File.Move(tempPath, storageRef, overwrite: true);
            }
        }

        FileCheckpointRecord record = new(checkpointId, sessionId, fullPath, existedBefore, storageRef, DateTimeOffset.UtcNow, IsReverted: false);
        _records[checkpointId] = record;
        Log($"[FileCheckpointService] Captured checkpoint {checkpointId} for '{fullPath}' (existed={existedBefore}, ephemeral={isEphemeral}).", isRun: IsLogEnabled);
        return record;
    }

    /// <summary>Looks up a checkpoint record by its identifier.</summary>
    /// <param name="checkpointId">Checkpoint identifier returned by a mutating tool.</param>
    /// <returns>The matching record, or null when not found.</returns>
    public FileCheckpointRecord? GetRecord(string checkpointId) =>
        string.IsNullOrWhiteSpace(checkpointId) ? null : _records.GetValueOrDefault(checkpointId);

    /// <summary>Lists all checkpoints recorded for the specified session, newest first.</summary>
    /// <param name="sessionId">Session identifier to query.</param>
    /// <returns>Ordered checkpoint records belonging to the session.</returns>
    public IReadOnlyList<FileCheckpointRecord> GetSessionCheckpoints(string sessionId) =>
        _records.Values
            .Where(record => string.Equals(record.SessionId, sessionId, StringComparison.Ordinal))
            .OrderByDescending(static record => record.CreatedAtUtc)
            .ToArray();

    /// <summary>Restores the file captured by <paramref name="checkpointId"/> and marks the record as reverted.</summary>
    /// <param name="checkpointId">Identifier of the checkpoint to restore.</param>
    /// <param name="cancellationToken">Cancellation token for disk I/O.</param>
    /// <returns>Tool result describing the rollback outcome.</returns>
    public async Task<ToolExecutionResult> RevertCheckpointAsync(string checkpointId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(checkpointId) || !_records.TryGetValue(checkpointId, out FileCheckpointRecord? record))
        {
            return new ToolExecutionResult(false, string.Empty, "Checkpoint not found", ErrorMessage: $"Checkpoint '{checkpointId}' does not exist.");
        }

        if (record.IsReverted)
        {
            return new ToolExecutionResult(false, string.Empty, "Checkpoint already reverted", AffectedPath: record.TargetPath, CheckpointId: checkpointId, ErrorMessage: "Checkpoint has already been reverted.");
        }

        bool isEphemeral = record.StorageRef.StartsWith(AppConstants.EphemeralCheckpointPrefix, StringComparison.Ordinal);
        using IDisposable? ephemeralScope = isEphemeral ? BeginEphemeralScope() : null;

        try
        {
            if (record.ExistedBefore)
            {
                byte[]? snapshot = await LoadSnapshotBytesAsync(record, cancellationToken).ConfigureAwait(false);
                if (snapshot is null)
                {
                    return new ToolExecutionResult(false, string.Empty, "Snapshot missing", AffectedPath: record.TargetPath, CheckpointId: checkpointId, ErrorMessage: $"Backup payload not found at '{record.StorageRef}'.");
                }

                string? parent = Path.GetDirectoryName(record.TargetPath);
                if (!string.IsNullOrEmpty(parent))
                {
                    Directory.CreateDirectory(parent);
                }

                string tempPath = $"{record.TargetPath}.{Guid.NewGuid():N}.revert.tmp";
                await File.WriteAllBytesAsync(tempPath, snapshot, cancellationToken).ConfigureAwait(false);
                File.Move(tempPath, record.TargetPath, overwrite: true);
            }
            else if (File.Exists(record.TargetPath))
            {
                File.Delete(record.TargetPath);
            }

            _records[checkpointId] = record with { IsReverted = true };
            string message = record.ExistedBefore
                ? $"Restored '{record.TargetPath}' from checkpoint {checkpointId}."
                : $"Removed newly created file '{record.TargetPath}' to revert checkpoint {checkpointId}.";
            Log($"[FileCheckpointService] {message}", isRun: IsLogEnabled);
            return new ToolExecutionResult(true, message, $"Reverted {Path.GetFileName(record.TargetPath)}", AffectedPath: record.TargetPath, CheckpointId: checkpointId);
        }
        catch (Exception ex)
        {
            Log($"[FileCheckpointService] Failed reverting checkpoint {checkpointId}: {ex.Message}", LogLevel.Error, isRun: IsLogEnabled);
            return new ToolExecutionResult(false, string.Empty, "Revert failed", AffectedPath: record.TargetPath, CheckpointId: checkpointId, ErrorMessage: ex.Message);
        }
    }

    /// <summary>Removes all in-memory ephemeral checkpoints and snapshot bytes for the specified session.</summary>
    /// <param name="sessionId">Session identifier to clear from RAM.</param>
    public void ClearEphemeralSession(string sessionId)
    {
        string prefix = $"{AppConstants.EphemeralCheckpointPrefix}{ToolOutputGuard.SanitizeSegment(sessionId)}/";
        foreach (string key in _ephemeralSnapshots.Keys)
        {
            if (key.StartsWith(prefix, StringComparison.Ordinal) &&
                _ephemeralSnapshots.TryRemove(key, out byte[]? removedBytes) &&
                removedBytes is not null)
            {
                CryptographicOperations.ZeroMemory(removedBytes);
            }
        }

        foreach (KeyValuePair<string, FileCheckpointRecord> entry in _records)
        {
            if (entry.Value.StorageRef.StartsWith(prefix, StringComparison.Ordinal))
            {
                _records.TryRemove(entry.Key, out _);
            }
        }
    }

    async Task<byte[]?> LoadSnapshotBytesAsync(FileCheckpointRecord record, CancellationToken cancellationToken)
    {
        if (record.StorageRef.StartsWith(AppConstants.EphemeralCheckpointPrefix, StringComparison.Ordinal))
        {
            return _ephemeralSnapshots.GetValueOrDefault(record.StorageRef);
        }

        return File.Exists(record.StorageRef)
            ? await File.ReadAllBytesAsync(record.StorageRef, cancellationToken).ConfigureAwait(false)
            : null;
    }
}
