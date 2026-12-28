using System.Globalization;
using System.Text;
using MyCoolHarness.MainProject.DataModels;
using MyCoolHarness.MainProject.Services.Platform;

namespace MyCoolHarness.MainProject.Services.Tools;

/// <summary>
/// Holds the structured result of one command executed inside a persistent PowerShell session.
/// </summary>
/// <param name="ExitCode">Resolved exit code for the command (0 indicates success).</param>
/// <param name="StandardOutput">Captured standard output text.</param>
/// <param name="StandardError">Captured standard error text.</param>
/// <param name="WorkingDirectory">Active filesystem directory after the command finished.</param>
/// <param name="TimedOut">Whether the command exceeded its timeout budget and triggered process termination.</param>
/// <param name="Canceled">Whether the caller canceled execution.</param>
internal sealed record PwshExecutionResult(
    int ExitCode,
    string StandardOutput,
    string StandardError,
    string WorkingDirectory,
    bool TimedOut,
    bool Canceled);

/// <summary>
/// Owns a long-lived <c>pwsh.exe</c> process so working directory changes, shell variables, and functions persist across tool calls.
/// All commands are transmitted as Base64-encoded UTF-8 script blocks over <c>stdin</c> without creating temporary <c>.ps1</c> files.
/// </summary>
sealed class PersistentPwshSession : IAsyncDisposable
{
    const bool IsLogEnabled = true;
    const int Base64ChunkSize = 16_384;
    const string StdoutSentinelPrefix = "__MCH_END_";
    const string StderrSentinelPrefix = "__MCH_ERR_";

    readonly string _sessionId;
    readonly SemaphoreSlim _executionLock = new(1, 1);
    readonly DateTimeOffset _startedAtUtc;
    readonly Process _process;
    readonly StreamWriter _stdin;
    readonly StreamReader _stdout;
    readonly StreamReader _stderr;

    string _currentWorkingDirectory;
    string _lastCommandPreview = string.Empty;
    bool _disposed;

    PersistentPwshSession(string sessionId, string initialWorkingDirectory, Process process)
    {
        _sessionId = sessionId;
        _currentWorkingDirectory = initialWorkingDirectory;
        _startedAtUtc = DateTimeOffset.UtcNow;
        _process = process;
        _stdin = process.StandardInput;
        _stdout = process.StandardOutput;
        _stderr = process.StandardError;
    }

    /// <summary>Gets the operating system process identifier of the hosted <c>pwsh</c> process.</summary>
    public int ProcessId => _process.Id;

    /// <summary>Gets whether the underlying <c>pwsh</c> process is still running.</summary>
    public bool IsAlive
    {
        get
        {
            if (_disposed)
            {
                return false;
            }

            try
            {
                return !_process.HasExited;
            }
            catch
            {
                return false;
            }
        }
    }

    /// <summary>Gets the last known working directory reported by the shell.</summary>
    public string CurrentWorkingDirectory => _currentWorkingDirectory;

    /// <summary>Starts a persistent <c>pwsh.exe</c> process and registers it with the host Win32 job object.</summary>
    /// <param name="sessionId">Owning harness session identifier.</param>
    /// <param name="initialWorkingDirectory">Directory the shell enters on launch.</param>
    /// <param name="cancellationToken">Cancellation token for UTF-8 initialization.</param>
    /// <returns>Initialized persistent session ready to accept commands.</returns>
    public static async Task<PersistentPwshSession> StartAsync(
        string sessionId,
        string initialWorkingDirectory,
        CancellationToken cancellationToken = default)
    {
        string safeDir = Directory.Exists(initialWorkingDirectory)
            ? Path.GetFullPath(initialWorkingDirectory)
            : AppPaths.ResolveDefaultWorkingDirectory();

        ProcessStartInfo startInfo = new()
        {
            FileName = ResolvePwshExecutable(),
            Arguments = "-NoLogo -NoProfile -NonInteractive -Command -",
            WorkingDirectory = safeDir,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false)
        };

        Process process = new() { StartInfo = startInfo, EnableRaisingEvents = true };
        if (!process.Start())
        {
            throw new InvalidOperationException("Failed to start persistent pwsh.exe process.");
        }

        DesktopWindowBridge.RegisterChildProcess(process.Id);
        PersistentPwshSession session = new(sessionId, safeDir, process);
        await session.InitializeEncodingAsync(cancellationToken).ConfigureAwait(false);
        Log($"[PersistentPwshSession] Started pwsh PID={process.Id} for session='{sessionId}' in '{safeDir}'.", isRun: IsLogEnabled);
        return session;
    }

    /// <summary>Builds a process snapshot describing this persistent shell host.</summary>
    /// <returns>Tracked process descriptor.</returns>
    public TrackedProcessInfo ToTrackedInfo() =>
        new(_process.Id, "pwsh.exe", TrackedProcessKind.Pwsh, _sessionId, _startedAtUtc, _lastCommandPreview, IsAlive);

    /// <summary>Executes one PowerShell command over <c>stdin</c> and captures output, exit code, and resulting directory.</summary>
    /// <param name="command">PowerShell script text to execute.</param>
    /// <param name="workingDirectory">Optional directory used only when <paramref name="forceWorkingDirectory"/> is true.</param>
    /// <param name="forceWorkingDirectory">When true, emits <c>Set-Location</c> before running the command.</param>
    /// <param name="timeout">Maximum execution time before terminating the shell process tree.</param>
    /// <param name="cancellationToken">Caller cancellation token.</param>
    /// <returns>Captured execution result.</returns>
    public async Task<PwshExecutionResult> ExecuteCommandAsync(
        string command,
        string? workingDirectory,
        bool forceWorkingDirectory,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        await _executionLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!IsAlive)
            {
                return new PwshExecutionResult(-1, string.Empty, "Persistent pwsh process is no longer running.", _currentWorkingDirectory, false, false);
            }

            _lastCommandPreview = BuildCommandPreview(command);
            string fullScript = BuildScriptPayload(command, workingDirectory, forceWorkingDirectory);
            string token = Guid.NewGuid().ToString("N");
            string endStdoutMarker = $"{StdoutSentinelPrefix}{token}__|";
            string endStderrMarker = $"{StderrSentinelPrefix}{token}__";

            using CancellationTokenSource timeoutCts = new(timeout);
            using CancellationTokenSource linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);
            CancellationToken runToken = linkedCts.Token;
            using CancellationTokenRegistration killRegistration = runToken.Register(TerminateProcessTree);

            try
            {
                await WriteEncodedCommandAsync(fullScript, token, runToken).ConfigureAwait(false);
                Task<(string Text, int ExitCode, string Pwd)> stdoutTask = ReadStdoutUntilSentinelAsync(endStdoutMarker, runToken);
                Task<string> stderrTask = ReadStderrUntilSentinelAsync(endStderrMarker, runToken);
                await Task.WhenAll(stdoutTask, stderrTask).ConfigureAwait(false);

                (string outText, int exitCode, string reportedPwd) = await stdoutTask.ConfigureAwait(false);
                string errText = await stderrTask.ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(reportedPwd))
                {
                    _currentWorkingDirectory = reportedPwd;
                }

                return new PwshExecutionResult(exitCode, outText, errText, _currentWorkingDirectory, TimedOut: false, Canceled: false);
            }
            catch (OperationCanceledException)
            {
                bool timedOut = timeoutCts.IsCancellationRequested && !cancellationToken.IsCancellationRequested;
                TerminateProcessTree();
                string message = timedOut
                    ? $"Command timed out after {timeout.TotalSeconds:F0}s; terminated pwsh PID={_process.Id}."
                    : $"Command canceled; terminated pwsh PID={_process.Id}.";
                Log($"[PersistentPwshSession] {message}", LogLevel.Warning, isRun: IsLogEnabled);
                return new PwshExecutionResult(-1, string.Empty, message, _currentWorkingDirectory, timedOut, !timedOut);
            }
        }
        finally
        {
            _executionLock.Release();
        }
    }

    /// <summary>Kills the hosted PowerShell process tree and releases pipe handles.</summary>
    public ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return ValueTask.CompletedTask;
        }

        _disposed = true;
        TerminateProcessTree();
        try { _stdin.Dispose(); } catch { }
        try { _stdout.Dispose(); } catch { }
        try { _stderr.Dispose(); } catch { }
        try { _process.Dispose(); } catch { }
        _executionLock.Dispose();
        return ValueTask.CompletedTask;
    }

    async Task InitializeEncodingAsync(CancellationToken cancellationToken)
    {
        string initLine = "[Console]::InputEncoding=[Text.UTF8Encoding]::new($false);[Console]::OutputEncoding=[Text.UTF8Encoding]::new($false);$OutputEncoding=[Text.UTF8Encoding]::new($false);$ProgressPreference='SilentlyContinue'";
        await _stdin.WriteLineAsync(initLine.AsMemory(), cancellationToken).ConfigureAwait(false);
        await _stdin.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    async Task WriteEncodedCommandAsync(string script, string token, CancellationToken cancellationToken)
    {
        string base64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(script));
        await _stdin.WriteLineAsync("$__mchB64=''".AsMemory(), cancellationToken).ConfigureAwait(false);
        for (int index = 0; index < base64.Length; index += Base64ChunkSize)
        {
            int length = Math.Min(Base64ChunkSize, base64.Length - index);
            string chunk = base64.Substring(index, length);
            await _stdin.WriteLineAsync($"$__mchB64+='{chunk}'".AsMemory(), cancellationToken).ConfigureAwait(false);
        }

        string runner =
            "$global:LASTEXITCODE=0;$__mchFail=$false;" +
            "try{. ([ScriptBlock]::Create([Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($__mchB64))));if(-not $?){$__mchFail=$true}}" +
            "catch{$__mchFail=$true;[Console]::Error.WriteLine($_.Exception.Message)};" +
            "$__mchCode=if($global:LASTEXITCODE -and $global:LASTEXITCODE -ne 0){[int]$global:LASTEXITCODE}elseif($__mchFail){1}else{0};" +
            "$__mchPwd=(Get-Location -PSProvider FileSystem -ErrorAction SilentlyContinue).ProviderPath;" +
            "if(-not $__mchPwd){$__mchPwd=(Get-Location).Path};" +
            "[Console]::Out.Flush();[Console]::Error.Flush();" +
            $"[Console]::Out.WriteLine();[Console]::Out.WriteLine('{StdoutSentinelPrefix}{token}__|'+$__mchCode+'|'+$__mchPwd);" +
            $"[Console]::Error.WriteLine();[Console]::Error.WriteLine('{StderrSentinelPrefix}{token}__');" +
            "Remove-Variable __mchB64,__mchFail,__mchCode,__mchPwd -ErrorAction SilentlyContinue";

        await _stdin.WriteLineAsync(runner.AsMemory(), cancellationToken).ConfigureAwait(false);
        await _stdin.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    async Task<(string Text, int ExitCode, string Pwd)> ReadStdoutUntilSentinelAsync(string markerPrefix, CancellationToken cancellationToken)
    {
        StringBuilder buffer = new();
        while (true)
        {
            string? line = await _stdout.ReadLineAsync(cancellationToken).ConfigureAwait(false);
            if (line is null)
            {
                return (buffer.ToString(), -1, _currentWorkingDirectory);
            }

            if (line.StartsWith(markerPrefix, StringComparison.Ordinal))
            {
                string payload = line[markerPrefix.Length..];
                int separator = payload.IndexOf('|');
                int exitCode = 0;
                string pwd = _currentWorkingDirectory;
                if (separator >= 0)
                {
                    _ = int.TryParse(payload[..separator], NumberStyles.Integer, CultureInfo.InvariantCulture, out exitCode);
                    pwd = payload[(separator + 1)..];
                }

                return (buffer.ToString().TrimEnd('\r', '\n'), exitCode, pwd);
            }

            buffer.AppendLine(line);
        }
    }

    async Task<string> ReadStderrUntilSentinelAsync(string marker, CancellationToken cancellationToken)
    {
        StringBuilder buffer = new();
        while (true)
        {
            string? line = await _stderr.ReadLineAsync(cancellationToken).ConfigureAwait(false);
            if (line is null || string.Equals(line, marker, StringComparison.Ordinal))
            {
                return buffer.ToString().TrimEnd('\r', '\n');
            }

            buffer.AppendLine(line);
        }
    }

    void TerminateProcessTree()
    {
        try
        {
            if (!_process.HasExited)
            {
                _process.Kill(entireProcessTree: true);
            }
        }
        catch
        {
            // Process may already have exited while terminating.
        }
    }

    static string BuildScriptPayload(string command, string? workingDirectory, bool forceWorkingDirectory)
    {
        if (!forceWorkingDirectory || string.IsNullOrWhiteSpace(workingDirectory))
        {
            return command;
        }

        string escaped = workingDirectory.Replace("'", "''", StringComparison.Ordinal);
        return $"Set-Location -LiteralPath '{escaped}' -ErrorAction Stop{Environment.NewLine}{command}";
    }

    static string BuildCommandPreview(string command)
    {
        string singleLine = command.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return singleLine.Length <= 120 ? singleLine : singleLine[..117] + "...";
    }

    static string ResolvePwshExecutable()
    {
        string? pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrWhiteSpace(pathEnv))
        {
            foreach (string entry in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                string candidate = Path.Combine(entry, "pwsh.exe");
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
        }

        string programFilesCandidate = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "PowerShell", "7", "pwsh.exe");
        return File.Exists(programFilesCandidate) ? programFilesCandidate : "pwsh.exe";
    }
}
