namespace Nulifyer.Kerberos;

/// <summary>
/// Lets one asynchronous implementation serve synchronous callers without the thread pool.
/// <para>
/// Waiting for asynchronous code normally needs a second thread to finish it. When many callers do that at once, they hold all
/// the pool's threads and nothing finishes. Here, <see cref="Run{T}"/> marks the calling thread, and the few places that really
/// wait, for the network or a lock, then block that thread instead of suspending. Everything above them is already complete.
/// </para>
/// </summary>
internal static class Blocking
{
    [ThreadStatic]
    private static bool isActive;

    /// <summary>True on a thread whose caller asked for a synchronous result.</summary>
    public static bool IsActive => isActive;

    public static T Run<T>(Func<Task<T>> work) => Start(work, isBlocking: true).GetAwaiter().GetResult();

    public static void Run(Func<Task> work) => Start(work, isBlocking: true).GetAwaiter().GetResult();

    /// <summary>Starts work that has to run next to the caller, even when the caller is synchronous.</summary>
    public static T Detach<T>(Func<T> work)
        where T : Task => Start(work, isBlocking: false);

    /// <summary>Runs work that several callers wait for on a thread of its own, so that it cannot starve.</summary>
    public static Task<T> RunOnThread<T>(Func<Task<T>> work) =>
        Task.Factory.StartNew(() => Run(work), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

    /// <summary>Waits for a task that something else completes. Cancelling gives up the wait, not the task.</summary>
    public static Task<T> WaitFor<T>(Task<T> task, CancellationToken cancellationToken = default)
    {
        if (isActive && !task.IsCompleted)
        {
            try
            {
                task.Wait(cancellationToken);
            }
            catch (AggregateException)
            {
                // Awaiting the task throws the original exception.
            }
        }

        return task.IsCompleted ? task : task.WaitAsync(cancellationToken);
    }

    public static Task EnterAsync(SemaphoreSlim gate, CancellationToken cancellationToken = default)
    {
        if (!isActive)
        {
            return gate.WaitAsync(cancellationToken);
        }

        gate.Wait(cancellationToken);
        return Task.CompletedTask;
    }

    private static T Start<T>(Func<T> work, bool isBlocking)
        where T : Task
    {
        // Code that does suspend must not resume on a UI thread that waits for it.
        var context = SynchronizationContext.Current;
        var wasActive = isActive;
        if (context is not null)
        {
            SynchronizationContext.SetSynchronizationContext(null);
        }

        isActive = isBlocking;
        try
        {
            return work();
        }
        finally
        {
            isActive = wasActive;
            if (context is not null)
            {
                SynchronizationContext.SetSynchronizationContext(context);
            }
        }
    }
}
