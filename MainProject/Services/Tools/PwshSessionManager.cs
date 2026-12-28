using System.Collections.Concurrent;
using System.ComponentModel;
using System.Text;
using MyCoolHarness.MainProject.DataModels;

namespace MyCoolHarness.MainProject.Services.Tools;

/// <summary>
/// Manages one persistent <see cref="PersistentPwshSession"/> per harness session, tracks active shell PIDs,
/// and guarantees clean process-tree shutdown on cancellation or exit.
/// </summary>
public sealed class PwshSessionManager
{
    const bool IsLogEnabled = true;
    const int DefaultTimeoutSeconds = 120;
    const int MaxTimeoutSeconds = 600;
    const int DisposeTimeoutSeconds = 5;

    /// <summary>Shared singleton instance.</summary>
    public static readonly PwshSessionManager Shared = new();

    static readonly TimeSpan DisposeTimeout = TimeSpan.FromSeconds(DisposeTimeoutSeconds);

    readonly ConcurrentDictionary<string, PersistentPwshSession> _sessions = new(StringComparer.Ordinal);
    readonly Dictionary<string, SessionGateEntry> _sessionGates = new(StringComparer.Ordinal);
    readonly object _gateMapLock = new();

    /// <summary>
    /// Runs a PowerShell command inside the persistent shell owned by <paramref name="sessionId"/>.
    /// Existing sessions keep their current directory and variables unless <paramref name="forceWorkingDirectory"/> is true.
    /// </summary>
    /// <param name="sessionId">Harness session identifier owning the persistent shell.</param>
    /// <param name="command">PowerShell script text to execute via <c>stdin</c>.</param>
    /// <param name="workingDirectory">Initial directory for new shells, or forced directory when <paramref name="forceWorkingDirectory"/> is true.</param>
    /// <param name="forceWorkingDirectory">When true, emits <c>Set-Location</c> before running the command.</param>
    /// <param name="isEphemeral">Whether this call originates from an ephemeral zero-disk session.</param>
    /// <param name="timeoutSeconds">Command timeout in seconds (clamped to 1..600).</param>
    /// <param name="cancellationToken">Caller cancellation token.</param>
    /// <returns>Formatted tool execution result containing exit code, directory, stdout, and stderr.</returns>
    public async Task<ToolExecutionResult> ExecuteAsync(
        string? sessionId,
        string? command,
        string? workingDirectory,
        bool forceWorkingDirectory = false,
        bool isEphemeral = false,
        int timeoutSeconds = DefaultTimeoutSeconds,
        CancellationToken cancellationToken = default)
    {
        using IDisposable? ephemeralScope = isEphemeral ? BeginEphemeralScope() : null;
        if (string.IsNullOrWhiteSpace(command))
        {
            return new ToolExecutionResult(false, string.Empty, "Empty command", ErrorMessage: "Command must not be empty.");
        }

        string effectiveSessionId = string.IsNullOrWhiteSpace(sessionId) ? "default" : sessionId;
        int clampedTimeout = Math.Clamp(timeoutSeconds <= 0 ? DefaultTimeoutSeconds : timeoutSeconds, 1, MaxTimeoutSeconds);
        PersistentPwshSession session = await GetOrCreateSessionAsync(effectiveSessionId, workingDirectory, cancellationToken)
            .WaitAsync(cancellationToken)
            .ConfigureAwait(false);

        bool mustRemoveSession = false;
        try
        {
            Log($"[PwshSessionManager] Executing command on session='{effectiveSessionId}', pid={session.ProcessId}, forceDir={forceWorkingDirectory}, ephemeral={isEphemeral}, chars={command.Length}.", isRun: IsLogEnabled);
            PwshExecutionResult result = await session.ExecuteCommandAsync(
                command,
                workingDirectory,
                forceWorkingDirectory,
                TimeSpan.FromSeconds(clampedTimeout),
                cancellationToken)
                .WaitAsync(cancellationToken)
                .ConfigureAwait(false);

            return FormatResult(result);
        }
        catch (OperationCanceledException)
        {
            mustRemoveSession = true;
            throw;
        }
        finally
        {
            if (mustRemoveSession || !session.IsAlive)
            {
                await RemoveAndDisposeIfSameAsync(effectiveSessionId, session, forceDispose: mustRemoveSession).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Returns snapshots of all persistent shell processes currently tracked by the manager.</summary>
    /// <returns>List of tracked process descriptors.</returns>
    public IReadOnlyList<TrackedProcessInfo> GetTrackedProcesses() =>
        _sessions.Values
            .Select(static session => session.ToTrackedInfo())
            .OrderBy(static info => info.StartedAtUtc)
            .ToArray();

    /// <summary>Terminates a tracked session process or another child process identified by <paramref name="pid"/>.</summary>
    /// <param name="pid">Target operating system process identifier.</param>
    /// <param name="cancellationToken">Optional cancellation token for tracked session teardown.</param>
    /// <returns>True when a matching process was found and terminated; otherwise false.</returns>
    public async Task<bool> KillProcessAsync(int pid, CancellationToken cancellationToken = default)
    {
        if (pid <= 0 || pid == Environment.ProcessId)
        {
            return false;
        }

        foreach (KeyValuePair<string, PersistentPwshSession> entry in _sessions)
        {
            if (entry.Value.ProcessId == pid)
            {
                await TerminateSessionAsync(entry.Key, cancellationToken).WaitAsync(cancellationToken).ConfigureAwait(false);
                return true;
            }
        }

        try
        {
            using Process process = Process.GetProcessById(pid);
            if (process.HasExited)
            {
                return false;
            }

            process.Kill(entireProcessTree: true);
            Log($"[PwshSessionManager] Terminated external child PID={pid}.", LogLevel.Warning, isRun: IsLogEnabled);
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception or NotSupportedException)
        {
            Log($"[PwshSessionManager] Failed terminating PID={pid}: {ex.Message}", LogLevel.Warning, isRun: IsLogEnabled);
            return false;
        }
    }

    /// <summary>Stops and disposes the persistent shell owned by <paramref name="sessionId"/> under its session gate.</summary>
    /// <param name="sessionId">Harness session identifier to terminate.</param>
    /// <param name="cancellationToken">Cancellation token bounding gate acquisition and disposal wait.</param>
    public async Task TerminateSessionAsync(string? sessionId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            return;
        }

        SessionGateEntry gate = await AcquireGateAsync(sessionId, cancellationToken).ConfigureAwait(false);
        try
        {
            if (_sessions.TryRemove(sessionId, out PersistentPwshSession? session))
            {
                Log($"[PwshSessionManager] Terminating session='{sessionId}' PID={session.ProcessId}.", isRun: IsLogEnabled);
                await DisposeSessionBoundedAsync(session, cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            ReleaseGate(sessionId, gate);
        }
    }

    /// <summary>Stops and disposes every tracked persistent shell session so zero orphan processes remain.</summary>
    /// <param name="cancellationToken">Cancellation token bounding aggregate teardown.</param>
    public async Task TerminateAllAsync(CancellationToken cancellationToken = default)
    {
        string[] keys = [.. _sessions.Keys];
        await Task.WhenAll(keys.Select(key => TerminateSessionAsync(key, cancellationToken)))
            .WaitAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    async Task<PersistentPwshSession> GetOrCreateSessionAsync(string sessionId, string? workingDirectory, CancellationToken cancellationToken)
    {
        if (_sessions.TryGetValue(sessionId, out PersistentPwshSession? existing) && existing.IsAlive)
        {
            return existing;
        }

        SessionGateEntry gate = await AcquireGateAsync(sessionId, cancellationToken).ConfigureAwait(false);
        try
        {
            if (_sessions.TryGetValue(sessionId, out existing))
            {
                if (existing.IsAlive)
                {
                    return existing;
                }

                _sessions.TryRemove(new KeyValuePair<string, PersistentPwshSession>(sessionId, existing));
                await DisposeSessionBoundedAsync(existing, CancellationToken.None).ConfigureAwait(false);
            }

            string initialDir = ResolveInitialWorkingDirectory(workingDirectory);
            Task<PersistentPwshSession> startTask = PersistentPwshSession.StartAsync(sessionId, initialDir, cancellationToken);
            PersistentPwshSession created;
            try
            {
                created = await startTask.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                ObserveAndDisposeLateSession(startTask);
                throw;
            }

            _sessions[sessionId] = created;
            return created;
        }
        finally
        {
            ReleaseGate(sessionId, gate);
        }
    }

    async Task RemoveAndDisposeIfSameAsync(string sessionId, PersistentPwshSession target, bool forceDispose)
    {
        using CancellationTokenSource cleanupCts = new(DisposeTimeout);
        SessionGateEntry? gate = null;
        try
        {
            gate = await AcquireGateAsync(sessionId, cleanupCts.Token).ConfigureAwait(false);
            bool removed = _sessions.TryRemove(new KeyValuePair<string, PersistentPwshSession>(sessionId, target));
            if (removed || forceDispose || !target.IsAlive)
            {
                await DisposeSessionBoundedAsync(target, CancellationToken.None).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            Log($"[PwshSessionManager] Timed out acquiring gate to clean up session='{sessionId}' PID={target.ProcessId}; disposing directly.", LogLevel.Warning, isRun: IsLogEnabled);
            _sessions.TryRemove(new KeyValuePair<string, PersistentPwshSession>(sessionId, target));
            await DisposeSessionBoundedAsync(target, CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            if (gate is not null)
            {
                ReleaseGate(sessionId, gate);
            }
        }
    }

    async Task<SessionGateEntry> AcquireGateAsync(string sessionId, CancellationToken cancellationToken)
    {
        SessionGateEntry entry;
        lock (_gateMapLock)
        {
            if (!_sessionGates.TryGetValue(sessionId, out SessionGateEntry? existing))
            {
                existing = new SessionGateEntry();
                _sessionGates[sessionId] = existing;
            }

            existing.RefCount++;
            entry = existing;
        }

        try
        {
            await entry.Semaphore.WaitAsync(cancellationToken).WaitAsync(cancellationToken).ConfigureAwait(false);
            return entry;
        }
        catch
        {
            DecrementGateRef(sessionId, entry);
            throw;
        }
    }

    void ReleaseGate(string sessionId, SessionGateEntry entry)
    {
        entry.Semaphore.Release();
        DecrementGateRef(sessionId, entry);
    }

    void DecrementGateRef(string sessionId, SessionGateEntry entry)
    {
        bool shouldDispose = false;
        lock (_gateMapLock)
        {
            entry.RefCount--;
            if (entry.RefCount == 0 && _sessionGates.TryGetValue(sessionId, out SessionGateEntry? current) && ReferenceEquals(current, entry))
            {
                _sessionGates.Remove(sessionId);
                shouldDispose = true;
            }
        }

        if (shouldDispose)
        {
            entry.Semaphore.Dispose();
        }
    }

    static async Task DisposeSessionBoundedAsync(PersistentPwshSession session, CancellationToken cancellationToken)
    {
        using CancellationTokenSource timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(DisposeTimeout);
        try
        {
            await session.DisposeAsync().AsTask().WaitAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            Log($"[PwshSessionManager] Timed out disposing pwsh PID={session.ProcessId} after {DisposeTimeoutSeconds}s.", LogLevel.Warning, isRun: IsLogEnabled);
        }
    }

    static void ObserveAndDisposeLateSession(Task<PersistentPwshSession> startTask) =>
        _ = DisposeLateSessionAsync(startTask);

    static async Task DisposeLateSessionAsync(Task<PersistentPwshSession> startTask)
    {
        try
        {
            PersistentPwshSession lateSession = await startTask.ConfigureAwait(false);
            await DisposeSessionBoundedAsync(lateSession, CancellationToken.None).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Startup canceled before a live process escaped.
        }
        catch (Exception ex)
        {
            Log($"[PwshSessionManager] Late pwsh start faulted: {ex.Message}", LogLevel.Warning, isRun: IsLogEnabled);
        }
    }

    static string ResolveInitialWorkingDirectory(string? workingDirectory)
    {
        if (string.IsNullOrWhiteSpace(workingDirectory))
        {
            return AppPaths.ResolveDefaultWorkingDirectory();
        }

        string trimmed = workingDirectory.Trim();
        if (!Path.IsPathFullyQualified(trimmed))
        {
            Log($"[PwshSessionManager] Rejected relative working directory '{trimmed}'; falling back to default workspace.", LogLevel.Warning, isRun: IsLogEnabled);
            return AppPaths.ResolveDefaultWorkingDirectory();
        }

        try
        {
            string fullPath = Path.GetFullPath(trimmed);
            return Directory.Exists(fullPath) ? fullPath : AppPaths.ResolveDefaultWorkingDirectory();
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            Log($"[PwshSessionManager] Invalid working directory '{trimmed}': {ex.Message}", LogLevel.Warning, isRun: IsLogEnabled);
            return AppPaths.ResolveDefaultWorkingDirectory();
        }
    }

    static ToolExecutionResult FormatResult(PwshExecutionResult result)
    {
        bool succeeded = result.ExitCode == 0 && !result.TimedOut && !result.Canceled;
        StringBuilder output = new();
        output.AppendLine($"ExitCode: {result.ExitCode}");
        output.AppendLine($"WorkingDirectory: {result.WorkingDirectory}");

        if (result.StandardOutput.Length > 0)
        {
            output.AppendLine("Stdout:");
            output.AppendLine(result.StandardOutput);
        }

        if (result.StandardError.Length > 0)
        {
            output.AppendLine("Stderr:");
            output.AppendLine(result.StandardError);
        }

        string summary = result.TimedOut
            ? "pwsh timed out"
            : result.Canceled
                ? "pwsh canceled"
                : $"pwsh exit {result.ExitCode}";
        string? error = succeeded
            ? null
            : result.StandardError.Length > 0 ? result.StandardError : $"Process exited with code {result.ExitCode}.";

        return new ToolExecutionResult(succeeded, output.ToString().TrimEnd(), summary, AffectedPath: result.WorkingDirectory, ErrorMessage: error);
    }

    sealed class SessionGateEntry
    {
        public readonly SemaphoreSlim Semaphore = new(1, 1);
        public int RefCount;
    }
}
