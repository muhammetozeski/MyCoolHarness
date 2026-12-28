using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text;

namespace MyCoolHarness.MainProject.zTests;

/// <summary>
/// Provides asynchronous disk and debugger logging with an ambient ephemeral scope that suppresses disk persistence.
/// </summary>
public static class Logger
{
    const bool PrintDebugModStyle = true;
    const int DeleteOlderThanLastXFile = 3;

    /// <summary>Filename prefix used for rolling diagnostic log files.</summary>
    public const string LogFileNamePrefix = "Log";

    static int _activateLogging = 1;
    static readonly AsyncLocal<int> EphemeralScopeDepth = new();
    static readonly object WriterInitLock = new();
    static bool _diskWriterStarted;
    static readonly BlockingCollection<string> LogQueue = [];

    /// <summary>Gets or sets whether logging is active process-wide.</summary>
    public static bool ActivateLogging
    {
        get => Interlocked.CompareExchange(ref _activateLogging, 0, 0) == 1;
        set => Interlocked.Exchange(ref _activateLogging, value ? 1 : 0);
    }

    /// <summary>Gets whether the current async execution flow is inside an ephemeral scope that suppresses disk log writes.</summary>
    public static bool IsInEphemeralScope => EphemeralScopeDepth.Value > 0;

    /// <summary>Timestamp captured when the logger type initializes.</summary>
    public static readonly string startTime = DateTime.Now.ToString("yyyy.MM.dd HH.mm.ss.ff");

    /// <summary>Directory where rolling diagnostic log files are stored.</summary>
    public static readonly string LogsFolder = AppPaths.LogsDirectory;

    /// <summary>Full path to the current session log file.</summary>
    public static readonly string LogFileName = Path.Combine(LogsFolder, $"{LogFileNamePrefix} {startTime}.txt");

    /// <summary>In-memory buffer of formatted log records emitted during this process.</summary>
    public static readonly ConcurrentQueue<string> AllLogs = new();

    /// <summary>In-memory buffer of raw rendered log payloads without framing metadata.</summary>
    public static readonly ConcurrentQueue<string?> AllLogsUserFriendly = new();

    /// <summary>
    /// Enters an ambient ephemeral logging scope for the current async flow so disk log writes are suppressed until disposed.
    /// </summary>
    /// <returns>A disposable token that restores the previous ephemeral scope depth.</returns>
    public static IDisposable BeginEphemeralScope()
    {
        EphemeralScopeDepth.Value++;
        return new EphemeralScopeToken();
    }

    /// <summary>Assembles every buffered log line from <see cref="AllLogs"/> into one string.</summary>
    /// <returns>Concatenated log text captured in memory.</returns>
    public static string GetAllLogsText()
    {
        StringBuilder builder = new();
        foreach (string line in AllLogs)
        {
            builder.Append(line);
        }

        return builder.ToString();
    }

    /// <summary>Clears the in-memory log buffers so a fresh diagnostic capture starts empty.</summary>
    public static void ClearAllLogs()
    {
        while (AllLogs.TryDequeue(out _))
        {
        }

        while (AllLogsUserFriendly.TryDequeue(out _))
        {
        }
    }

    /// <summary>
    /// Writes a message or enumerable sequence to the debugger output and optionally to the rolling disk log.
    /// Disk writes are automatically skipped while <see cref="BeginEphemeralScope"/> is active.
    /// </summary>
    /// <param name="value">The object, message, or enumerable to log.</param>
    /// <param name="logLevel">Optional severity label; defaults to <see cref="LogLevel.Debug"/>.</param>
    /// <param name="consoleColor">Optional console color metadata recorded in the log header.</param>
    /// <param name="PrintToConsole">Whether to emit the formatted entry to debug output.</param>
    /// <param name="WriteToDisk">Whether to queue the entry for disk persistence when not in an ephemeral scope.</param>
    /// <param name="UseNewLine">Whether to append a trailing newline when emitting to debug output.</param>
    /// <param name="callerFunction">Compiler-supplied calling member name.</param>
    /// <param name="callerFilePath">Compiler-supplied calling source file path.</param>
    /// <param name="callerLine">Compiler-supplied calling line number.</param>
    /// <param name="isRun">Master switch allowing callers to disable logging per class or call site.</param>
    /// <param name="Run">Alias for <paramref name="isRun"/> retained for compatibility with existing template callers.</param>
    /// <returns>The rendered payload text, or null when logging is disabled.</returns>
    public static string? Log(
        object? value,
        LogLevel? logLevel = null,
        ConsoleColor? consoleColor = null,
        bool PrintToConsole = true,
        bool WriteToDisk = true,
        bool UseNewLine = true,
        [CallerMemberName] string callerFunction = "",
        [CallerFilePath] string callerFilePath = "",
        [CallerLineNumber] int callerLine = 0,
        bool isRun = true,
        bool Run = true)
    {
        if (!ActivateLogging || !isRun || !Run || (!PrintToConsole && !WriteToDisk))
        {
            return null;
        }

        LogLevel resolvedLevel = logLevel ?? LogLevel.Debug;
        string callerFile = ResolveCallerFile(callerFilePath);
        string now = DateTime.UtcNow.AddHours(3).ToString("dd.MM.yyyy HH.mm.ss.ff");
        string header = $"> [{now}] [{callerFile}/{callerFunction} Line: {callerLine} Thread Id: {Environment.CurrentManagedThreadId}]:\n[{resolvedLevel.Name}] [{consoleColor ?? resolvedLevel.ConsoleColor}] ";

        (string? returnValue, string body) = FormatPayload(value);
        string message = header + body + "\n-----------------------------\n\n";

        if (PrintToConsole)
        {
            string output = PrintDebugModStyle ? message : (returnValue ?? string.Empty);
            if (UseNewLine)
            {
                Debug.WriteLine(output);
            }
            else
            {
                Debug.Write(output);
            }
        }

        bool shouldWriteDisk = WriteToDisk && !IsInEphemeralScope;
        if (!IsInEphemeralScope)
        {
            AllLogs.Enqueue(message);
            AllLogsUserFriendly.Enqueue(returnValue);
        }

        if (shouldWriteDisk)
        {
            EnsureDiskWriterStarted();
            LogQueue.Add(message);
        }

        return returnValue;
    }

    /// <summary>Represents a structured severity level for log entries.</summary>
    public sealed class LogLevel(string name, ConsoleColor consoleColor)
    {
        /// <summary>Informational event level.</summary>
        public static readonly LogLevel Info = new(nameof(Info), ConsoleColor.Blue);

        /// <summary>Diagnostic debug level.</summary>
        public static readonly LogLevel Debug = new(nameof(Debug), ConsoleColor.Green);

        /// <summary>Recoverable warning level.</summary>
        public static readonly LogLevel Warning = new(nameof(Warning), ConsoleColor.Yellow);

        /// <summary>Error or failure level.</summary>
        public static readonly LogLevel Error = new(nameof(Error), ConsoleColor.Red);

        /// <summary>Gets the level display name.</summary>
        public string Name { get; init; } = name;

        /// <summary>Gets the associated console color metadata.</summary>
        public ConsoleColor ConsoleColor { get; init; } = consoleColor;
    }

    static void EnsureDiskWriterStarted()
    {
        if (_diskWriterStarted)
        {
            return;
        }

        lock (WriterInitLock)
        {
            if (_diskWriterStarted)
            {
                return;
            }

            try
            {
                Directory.CreateDirectory(LogsFolder);
                if (DeleteOlderThanLastXFile > -1)
                {
                    HelperFunctions.DeleteOldestFiles(LogsFolder, DeleteOlderThanLastXFile, LogFileNamePrefix);
                }
            }
            catch
            {
                // Keep logging initialization non-fatal if log pruning fails.
            }

            Thread writer = new(static () =>
            {
                foreach (string message in LogQueue.GetConsumingEnumerable())
                {
                    try
                    {
                        Directory.CreateDirectory(LogsFolder);
                        File.AppendAllText(LogFileName, message + "\n", new UTF8Encoding(false));
                    }
                    catch
                    {
                        // Swallow transient disk write errors on the background log sink.
                    }
                }
            })
            { IsBackground = true, Name = "MyCoolHarness.LoggerWriter" };
            writer.Start();
            _diskWriterStarted = true;
        }
    }

    static string ResolveCallerFile(string callerFilePath)
    {
        try
        {
            string file = Path.GetFileName(callerFilePath);
            return string.IsNullOrWhiteSpace(file) ? "null" : file;
        }
        catch (Exception ex)
        {
            return $"\"exception: {ex.Message}\"";
        }
    }

    static (string? ReturnValue, string Body) FormatPayload(object? value)
    {
        StringBuilder body = new();
        string? returnValue = null;

        try
        {
            if (value is System.Collections.IEnumerable enumerable and not string)
            {
                StringBuilder flat = new();
                foreach (object? item in enumerable)
                {
                    try
                    {
                        string? itemText = item?.ToString();
                        flat.Append(itemText ?? "null").Append('\n');
                        body.Append(itemText ?? "item.ToString() in given enumerable returned null").Append('\n');
                    }
                    catch (Exception ex)
                    {
                        flat.Append("error\n");
                        body.Append("Error converting enumerable item to string in Log():\n").Append(ex).Append('\n');
                    }
                }

                returnValue = flat.ToString();
            }
            else
            {
                returnValue = value?.ToString();
                body.Append(returnValue ?? "value.ToString() returned null");
            }
        }
        catch (Exception ex)
        {
            body.Append("Error converting value to string in Log():\n").Append(ex);
        }

        return (returnValue, body.ToString());
    }

    sealed class EphemeralScopeToken : IDisposable
    {
        int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0 && EphemeralScopeDepth.Value > 0)
            {
                EphemeralScopeDepth.Value--;
            }
        }
    }
}
