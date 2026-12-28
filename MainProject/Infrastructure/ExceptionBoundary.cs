using System.Runtime.CompilerServices;

namespace MyCoolHarness.MainProject.Infrastructure;

/// <summary>Describes the outcome without treating a failed operation as successful.</summary>
public enum OperationStatus
{
    /// <summary>The operation failed with an exception.</summary>
    Failed,

    /// <summary>The operation completed normally.</summary>
    Succeeded,

    /// <summary>The operation was canceled cooperatively.</summary>
    Canceled
}

/// <summary>Contains the value or failure reported by the final exception boundary.</summary>
/// <typeparam name="T">The successful result type.</typeparam>
/// <param name="Status">Final outcome status.</param>
/// <param name="Value">Result value when <paramref name="Status"/> is <see cref="OperationStatus.Succeeded"/>.</param>
/// <param name="Error">Captured exception when the operation failed or was canceled.</param>
public readonly record struct OperationResult<T>(OperationStatus Status, T? Value, Exception? Error)
{
    /// <summary>Gets whether the operation completed successfully.</summary>
    public bool Succeeded => Status == OperationStatus.Succeeded;
}

/// <summary>
/// Owns final exception containment after an operation has exhausted its recovery paths.
/// Internal services should propagate failures to this boundary instead of nesting boundaries.
/// </summary>
public static class ExceptionBoundary
{
    const bool IsLogEnabled = true;
    static readonly object EmergencyLogLock = new();

    /// <summary>Runs a synchronous operation, logs its lifecycle, and contains its final failure.</summary>
    /// <typeparam name="T">The successful result type.</typeparam>
    /// <param name="operation">The operation to run.</param>
    /// <param name="cancellationToken">The caller's cooperative cancellation token.</param>
    /// <param name="operationName">Name recorded in diagnostic logs.</param>
    /// <returns>The contained operation outcome.</returns>
    public static OperationResult<T> RunSafely<T>(
        Func<T> operation,
        CancellationToken cancellationToken = default,
        [CallerMemberName] string operationName = "")
    {
        Stopwatch stopwatch = Stopwatch.StartNew();
        string operationId = Guid.NewGuid().ToString("N");
        OperationStatus status = OperationStatus.Failed;
        LogSafely($"operation={operationName}; id={operationId}; state=started", isRun: IsLogEnabled);

        try
        {
            ArgumentNullException.ThrowIfNull(operation);
            cancellationToken.ThrowIfCancellationRequested();
            T value = operation();
            status = OperationStatus.Succeeded;
            return new(OperationStatus.Succeeded, value, null);
        }
        catch (OperationCanceledException exception) when (cancellationToken.IsCancellationRequested)
        {
            status = OperationStatus.Canceled;
            LogSafely($"operation={operationName}; id={operationId}; state=canceled; error={exception}", isRun: IsLogEnabled);
            return new(OperationStatus.Canceled, default, exception);
        }
        catch (Exception exception)
        {
            LogSafely($"operation={operationName}; id={operationId}; state=failed; error={exception}", isRun: IsLogEnabled);
            return new(OperationStatus.Failed, default, exception);
        }
        finally
        {
            stopwatch.Stop();
            LogSafely($"operation={operationName}; id={operationId}; state=finished; outcome={status}; elapsedMs={stopwatch.Elapsed.TotalMilliseconds:F3}", isRun: IsLogEnabled);
        }
    }

    /// <summary>Runs a synchronous action through the final exception boundary.</summary>
    /// <param name="operation">The action to run.</param>
    /// <param name="cancellationToken">The caller's cooperative cancellation token.</param>
    /// <param name="operationName">Name recorded in diagnostic logs.</param>
    /// <returns>True when successful, or the contained failure or cancellation.</returns>
    public static OperationResult<bool> RunSafely(
        Action operation,
        CancellationToken cancellationToken = default,
        [CallerMemberName] string operationName = "") =>
        RunSafely(() =>
        {
            ArgumentNullException.ThrowIfNull(operation);
            operation();
            return true;
        }, cancellationToken, operationName);

    /// <summary>Awaits an asynchronous operation, logs its lifecycle, and contains its final failure.</summary>
    /// <typeparam name="T">The successful result type.</typeparam>
    /// <param name="operation">The asynchronous operation to run.</param>
    /// <param name="cancellationToken">The caller's cooperative cancellation token.</param>
    /// <param name="operationName">Name recorded in diagnostic logs.</param>
    /// <returns>The contained operation outcome.</returns>
    public static async Task<OperationResult<T>> RunSafelyAsync<T>(
        Func<CancellationToken, Task<T>> operation,
        CancellationToken cancellationToken = default,
        [CallerMemberName] string operationName = "")
    {
        Stopwatch stopwatch = Stopwatch.StartNew();
        string operationId = Guid.NewGuid().ToString("N");
        OperationStatus status = OperationStatus.Failed;
        LogSafely($"operation={operationName}; id={operationId}; state=started", isRun: IsLogEnabled);

        try
        {
            ArgumentNullException.ThrowIfNull(operation);
            cancellationToken.ThrowIfCancellationRequested();
            T value = await operation(cancellationToken).ConfigureAwait(false);
            status = OperationStatus.Succeeded;
            return new(OperationStatus.Succeeded, value, null);
        }
        catch (OperationCanceledException exception) when (cancellationToken.IsCancellationRequested)
        {
            status = OperationStatus.Canceled;
            LogSafely($"operation={operationName}; id={operationId}; state=canceled; error={exception}", isRun: IsLogEnabled);
            return new(OperationStatus.Canceled, default, exception);
        }
        catch (Exception exception)
        {
            LogSafely($"operation={operationName}; id={operationId}; state=failed; error={exception}", isRun: IsLogEnabled);
            return new(OperationStatus.Failed, default, exception);
        }
        finally
        {
            stopwatch.Stop();
            LogSafely($"operation={operationName}; id={operationId}; state=finished; outcome={status}; elapsedMs={stopwatch.Elapsed.TotalMilliseconds:F3}", isRun: IsLogEnabled);
        }
    }

    /// <summary>Awaits an asynchronous action through the final exception boundary.</summary>
    /// <param name="operation">The asynchronous action to run.</param>
    /// <param name="cancellationToken">The caller's cooperative cancellation token.</param>
    /// <param name="operationName">Name recorded in diagnostic logs.</param>
    /// <returns>True when successful, or the contained failure or cancellation.</returns>
    public static Task<OperationResult<bool>> RunSafelyAsync(
        Func<CancellationToken, Task> operation,
        CancellationToken cancellationToken = default,
        [CallerMemberName] string operationName = "") =>
        RunSafelyAsync(async token =>
        {
            ArgumentNullException.ThrowIfNull(operation);
            await operation(token).ConfigureAwait(false);
            return true;
        }, cancellationToken, operationName);

    /// <summary>Prevents logging failures from escaping the final application boundary.</summary>
    /// <param name="message">The diagnostic record to emit.</param>
    /// <param name="isRun">Originating class logging switch.</param>
    public static void LogSafely(string message, bool isRun = true)
    {
        if (!isRun)
        {
            return;
        }

        try
        {
            Log(message, isRun: isRun);
        }
        catch (Exception loggingException)
        {
            string emergencyMessage = $"{DateTimeOffset.Now:O} {message}{Environment.NewLine}Logging failure: {loggingException}{Environment.NewLine}";
            try
            {
                if (!IsInEphemeralScope)
                {
                    lock (EmergencyLogLock)
                    {
                        Directory.CreateDirectory(AppPaths.DiagnosticsDirectory);
                        File.AppendAllText(Path.Combine(AppPaths.DiagnosticsDirectory, "ExceptionBoundary.Emergency.log"), emergencyMessage);
                    }
                }
            }
            catch
            {
                // All logging sinks failed; the boundary still contains the original exception.
            }
        }
    }
}
