using System.IO;
using System.IO.Pipes;
using System.Diagnostics;
using System.Security.Principal;

namespace IpFinder.Services;

internal sealed class SingleInstanceService : IDisposable
{
    private readonly Mutex mutex;
    private readonly string pipeName;
    private readonly CancellationTokenSource lifetime = new();
    private bool acquired;
    internal SingleInstanceService(string? testScope = null)
    {
        string user = WindowsIdentity.GetCurrent().User?.Value ?? Environment.UserName;
        pipeName = "IpFinder.Desktop." + user + "." + Process.GetCurrentProcess().SessionId + (testScope is null ? "" : ".Test." + testScope);
        mutex = new Mutex(false, @"Local\" + pipeName);
    }
    internal bool Acquire(bool waitForExit)
    {
        try { acquired = mutex.WaitOne(waitForExit ? TimeSpan.FromSeconds(15) : TimeSpan.Zero); }
        catch (AbandonedMutexException) { acquired = true; }
        return acquired;
    }
    internal async Task ActivateExistingAsync()
    {
        using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.Out, PipeOptions.Asynchronous);
        await pipe.ConnectAsync(4000);
        using var writer = new StreamWriter(pipe) { AutoFlush = true };
        await writer.WriteLineAsync("open");
    }
    internal void Listen(Action activate)
    {
        _ = Task.Run(async () =>
        {
            while (!lifetime.IsCancellationRequested)
            {
                try
                {
                    using var pipe = new NamedPipeServerStream(pipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                    await pipe.WaitForConnectionAsync(lifetime.Token);
                    using var reader = new StreamReader(pipe);
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
                    timeout.CancelAfter(TimeSpan.FromSeconds(3));
                    if (await reader.ReadLineAsync(timeout.Token) == "open") activate();
                }
                catch (OperationCanceledException) { }
                catch (IOException) { if (!lifetime.IsCancellationRequested) await Task.Delay(250); }
                catch (UnauthorizedAccessException) { break; }
            }
        });
    }
    public void Dispose()
    {
        lifetime.Cancel();
        if (acquired) { mutex.ReleaseMutex(); acquired = false; }
        mutex.Dispose();
    }
}
