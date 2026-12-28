using System.Runtime.CompilerServices;
using Polly;
using Polly.Retry;
using static MyCoolHarness.MainProject.Infrastructure.ExceptionBoundary;

namespace MyCoolHarness.MainProject.Infrastructure;

/// <summary>
/// Centralizes retry policies and timeout budgets while preserving the final failure for the outer exception boundary.
/// </summary>
public static class Resilience
{
    const bool IsLogEnabled = true;

    /// <summary>Executes a replay-safe asynchronous operation with bounded retries and timeouts.</summary>
    /// <typeparam name="T">The successful result type.</typeparam>
    /// <param name="operation">Replay-safe operation honoring the supplied cancellation token.</param>
    /// <param name="shouldRetry">Predicate selecting transient failures safe to retry.</param>
    /// <param name="cancellationToken">Caller cancellation request.</param>
    /// <param name="retryCount">Number of additional attempts; zero disables retry.</param>
    /// <param name="attemptTimeout">Per-attempt timeout budget; defaults to fifteen seconds.</param>
    /// <param name="totalTimeout">Aggregate timeout budget; defaults to sixty seconds.</param>
    /// <param name="retryDelay">Base exponential backoff delay; defaults to two hundred milliseconds.</param>
    /// <param name="operationName">Name recorded in diagnostic logs.</param>
    /// <returns>The successful result value.</returns>
    public static async Task<T> ExecuteResilientlyAsync<T>(
        Func<CancellationToken, Task<T>> operation,
        Func<Exception, bool> shouldRetry,
        CancellationToken cancellationToken = default,
        int retryCount = 2,
        TimeSpan? attemptTimeout = null,
        TimeSpan? totalTimeout = null,
        TimeSpan? retryDelay = null,
        [CallerMemberName] string operationName = "")
    {
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentNullException.ThrowIfNull(shouldRetry);
        ArgumentOutOfRangeException.ThrowIfNegative(retryCount);

        ResiliencePipeline pipeline = BuildPipeline(shouldRetry, retryCount, attemptTimeout, totalTimeout, retryDelay, operationName);
        int attemptNumber = 0;
        Stopwatch total = Stopwatch.StartNew();

        try
        {
            return await pipeline.ExecuteAsync(async token =>
            {
                int attempt = ++attemptNumber;
                Stopwatch stopwatch = Stopwatch.StartNew();
                bool completed = false;
                try
                {
                    LogSafely($"operation={operationName}; state=attempt-started; attempt={attempt}", isRun: IsLogEnabled);
                    Task<T> pending = operation(token);
                    T result;
                    try
                    {
                        result = await pending.WaitAsync(token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested)
                    {
                        ObserveLateCompletion(pending, operationName, attempt);
                        throw;
                    }

                    completed = true;
                    return result;
                }
                finally
                {
                    stopwatch.Stop();
                    LogSafely($"operation={operationName}; state=attempt-finished; attempt={attempt}; completed={completed}; elapsedMs={stopwatch.Elapsed.TotalMilliseconds:F3}", isRun: IsLogEnabled);
                }
            }, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            total.Stop();
            LogSafely($"operation={operationName}; state=resilience-finished; attempts={attemptNumber}; elapsedMs={total.Elapsed.TotalMilliseconds:F3}", isRun: IsLogEnabled);
        }
    }

    /// <summary>Executes a replay-safe asynchronous action with bounded retries and timeouts.</summary>
    /// <param name="operation">Replay-safe action honoring the supplied cancellation token.</param>
    /// <param name="shouldRetry">Predicate selecting transient failures safe to retry.</param>
    /// <param name="cancellationToken">Caller cancellation request.</param>
    /// <param name="retryCount">Number of additional attempts; zero disables retry.</param>
    /// <param name="attemptTimeout">Per-attempt timeout budget; defaults to fifteen seconds.</param>
    /// <param name="totalTimeout">Aggregate timeout budget; defaults to sixty seconds.</param>
    /// <param name="retryDelay">Base exponential backoff delay; defaults to two hundred milliseconds.</param>
    /// <param name="operationName">Name recorded in diagnostic logs.</param>
    /// <returns>A task representing completion or the final failure.</returns>
    public static Task ExecuteResilientlyAsync(
        Func<CancellationToken, Task> operation,
        Func<Exception, bool> shouldRetry,
        CancellationToken cancellationToken = default,
        int retryCount = 2,
        TimeSpan? attemptTimeout = null,
        TimeSpan? totalTimeout = null,
        TimeSpan? retryDelay = null,
        [CallerMemberName] string operationName = "") =>
        ExecuteResilientlyAsync(async token =>
        {
            ArgumentNullException.ThrowIfNull(operation);
            await operation(token).ConfigureAwait(false);
            return true;
        }, shouldRetry, cancellationToken, retryCount, attemptTimeout, totalTimeout, retryDelay, operationName);

    static ResiliencePipeline BuildPipeline(
        Func<Exception, bool> shouldRetry,
        int retryCount,
        TimeSpan? attemptTimeout,
        TimeSpan? totalTimeout,
        TimeSpan? retryDelay,
        string operationName)
    {
        var builder = new ResiliencePipelineBuilder()
            .AddTimeout(totalTimeout ?? TimeSpan.FromSeconds(60));

        if (retryCount > 0)
        {
            TimeSpan effectiveDelay = retryDelay ?? TimeSpan.FromMilliseconds(200);
            builder.AddRetry(new RetryStrategyOptions
            {
                MaxRetryAttempts = retryCount,
                Delay = effectiveDelay,
                MaxDelay = ComputeMaxRetryDelay(effectiveDelay),
                BackoffType = DelayBackoffType.Exponential,
                UseJitter = true,
                ShouldHandle = arguments => ValueTask.FromResult(
                    arguments.Outcome.Exception is Exception exception &&
                    exception is not OperationCanceledException &&
                    shouldRetry(exception)),
                OnRetry = arguments =>
                {
                    LogSafely($"operation={operationName}; state=retry-scheduled; failedAttempt={arguments.AttemptNumber + 1}; delayMs={arguments.RetryDelay.TotalMilliseconds:F3}; error={arguments.Outcome.Exception}", isRun: IsLogEnabled);
                    return ValueTask.CompletedTask;
                }
            });
        }

        return builder
            .AddTimeout(attemptTimeout ?? TimeSpan.FromSeconds(15))
            .Build();
    }

    internal static TimeSpan ComputeMaxRetryDelay(TimeSpan effectiveDelay) =>
        TimeSpan.FromSeconds(Math.Max(5, effectiveDelay.TotalSeconds * 4));

    static void ObserveLateCompletion(Task pending, string operationName, int attempt)
    {
        _ = pending.ContinueWith(completed =>
        {
            Exception? exception = completed.Exception;
            LogSafely($"operation={operationName}; state=abandoned-task-completed; attempt={attempt}; status={completed.Status}; error={exception}", isRun: IsLogEnabled);
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }
}
