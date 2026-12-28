using System.Collections.Concurrent;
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

    /// <summary>Shared singleton instance.</summary>
    public static readonly PwshSessionManager Shared = new();

    readonly ConcurrentDictionary<string, PersistentPwshSession> _sessions = new(StringComparer.Ordinal);
    readonly ConcurrentDictionary<string, SemaphoreSlim> _sessionGates = new(StringComparer.Ordinal);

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
        string sessionId,
        string command,
        string workingDirectory,
        bool forceWorkingDirectory = false,
        bool isEphemeral = false,
        int timeoutSeconds = DefaultTimeoutSeconds,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(command))
        {
            return new ToolExecutionResult(false, string.Empty, "Empty command", ErrorMessage: "Command must not be empty.");
        }

        string effectiveSessionId = string.IsNullOrWhiteSpace(sessionId) ? "default" : sessionId;
        int clampedTimeout = Math.Clamp(timeoutSeconds <= 0 ? DefaultTimeoutSeconds : timeoutSeconds, 1, MaxTimeoutSeconds);
        PersistentPwshSession session = await GetOrCreateSessionAsync(effectiveSessionId, workingDirectory, cancellationToken).ConfigureAwait(false);

        Log($"[PwshSessionManager] Executing command on session='{effectiveSessionId}', pid={session.ProcessId}, forceDir={forceWorkingDirectory}, ephemeral={isEphemeral}, chars={command.Length}.", isRun: IsLogEnabled);
        PwshExecutionResult result = await session.ExecuteCommandAsync(
            command,
            workingDirectory,
            forceWorkingDirectory,
            TimeSpan.FromSeconds(clampedTimeout),
            cancellationToken).ConfigureAwait(false);

        if (!session.IsAlive)
        {
            _sessions.TryRemove(effectiveSessionId, out _);
            await session.DisposeAsync().ConfigureAwait(false);
        }

        return FormatResult(result);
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
    /// <returns>True when a matching process was found and terminated; otherwise false.</returns>
    public async Task<bool> KillProcessAsync(int pid)
    {
        if (pid <= 0 || pid == Environment.ProcessId)
        {
            return false;
        }

        foreach (KeyValuePair<string, PersistentPwshSession> entry in _sessions)
        {
            if (entry.Value.ProcessId == pid)
            {
                await TerminateSessionAsync(entry.Key).ConfigureAwait(false);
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
        catch (Exception ex)
        {
            Log($"[PwshSessionManager] Failed terminating PID={pid}: {ex.Message}", LogLevel.Warning, isRun: IsLogEnabled);
            return false;
        }
    }

    /// <summary>Stops and disposes the persistent shell owned by <paramref name="sessionId"/>.</summary>
    /// <param name="sessionId">Harness session identifier to terminate.</param>
    public async Task TerminateSessionAsync(string sessionId)
    {
        if (_sessions.TryRemove(sessionId, out PersistentPwshSession? session))
        {
            Log($"[PwshSessionManager] Terminating session='{sessionId}' PID={session.ProcessId}.", isRun: IsLogEnabled);
            await session.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>Stops and disposes every tracked persistent shell session so zero orphan processes remain.</summary>
    public async Task TerminateAllAsync()
    {
        string[] keys = [.. _sessions.Keys];
        await Task.WhenAll(keys.Select(TerminateSessionAsync)).ConfigureAwait(false);
    }

    async Task<PersistentPwshSession> GetOrCreateSessionAsync(string sessionId, string workingDirectory, CancellationToken cancellationToken)
    {
        if (_sessions.TryGetValue(sessionId, out PersistentPwshSession? existing) && existing.IsAlive)
        {
            return existing;
        }

        SemaphoreSlim gate = _sessionGates.GetOrAdd(sessionId, static _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_sessions.TryGetValue(sessionId, out existing))
            {
                if (existing.IsAlive)
                {
                    return existing;
                }

                _sessions.TryRemove(sessionId, out _);
                await existing.DisposeAsync().ConfigureAwait(false);
            }

            string initialDir = !string.IsNullOrWhiteSpace(workingDirectory) && Directory.Exists(workingDirectory)
                ? Path.GetFullPath(workingDirectory)
                : AppPaths.ResolveDefaultWorkingDirectory();
            PersistentPwshSession created = await PersistentPwshSession.StartAsync(sessionId, initialDir, cancellationToken).ConfigureAwait(false);
            _sessions[sessionId] = created;
            return created;
        }
        finally
        {
            gate.Release();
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
}
