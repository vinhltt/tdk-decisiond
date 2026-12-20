namespace Tdkd.TestSupport;

/// <summary>Runs work that mostly waits, such as for the output of a program, on a thread that does nothing else.</summary>
/// <remarks>
/// The brokers that tests run in their own process need the threads of the pool. While the processor is busy, the pool adds a
/// thread only after about as many seconds as it has threads, so a few that only wait keep a broker from answering in time.
/// </remarks>
public static class OwnThread
{
    public static Task RunAsync(Action work) =>
        Task.Factory.StartNew(work, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

    public static Task<T> RunAsync<T>(Func<T> work) =>
        Task.Factory.StartNew(work, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
}
