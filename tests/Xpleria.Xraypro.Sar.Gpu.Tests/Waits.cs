using System.Diagnostics;

namespace Xpleria.Xraypro.Sar.Gpu.Tests;

/// <summary>Waits with a limit. If one is missed, the failure tells a slow machine from work that never ends.</summary>
internal static class Waits
{
    // How much longer is waited to tell the two apart.
    private static readonly TimeSpan More = TimeSpan.FromSeconds(30);

    /// <summary>Waits for a task as <c>WaitAsync</c> does.</summary>
    /// <param name="task">What is waited for.</param>
    /// <param name="limit">After this time it fails.</param>
    /// <param name="state">What else is worth knowing then.</param>
    public static async Task<T> WithinAsync<T>(this Task<T> task, TimeSpan limit, Func<string> state)
    {
        long start = Stopwatch.GetTimestamp();
        if (await Task.WhenAny(task, Task.Delay(limit, TestContext.Current.CancellationToken)) == task)
        {
            return await task;
        }

        string then = $"after {Seconds(start)}: {state()}, pool with {ThreadPool.ThreadCount} threads and {ThreadPool.PendingWorkItemCount} waiting";
        long asked = Stopwatch.GetTimestamp();
        var began = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        ThreadPool.UnsafeQueueUserWorkItem(_ => began.SetResult(Seconds(asked)), null);
        await Task.WhenAny(Task.WhenAll(task, began.Task), Task.Delay(More, CancellationToken.None));
        string pool = began.Task.IsCompleted ? $"began after {await began.Task}" : "has not begun";
        throw new TimeoutException(
            $"{(task.IsCompleted ? $"SLOW, ended as {task.Status}" : "HUNG, no end")} after {Seconds(start)}. {then}. New work of the pool {pool}. At the end: {state()}.");
    }

    private static string Seconds(long since) => FormattableString.Invariant($"{Stopwatch.GetElapsedTime(since).TotalSeconds:F1} s");
}
