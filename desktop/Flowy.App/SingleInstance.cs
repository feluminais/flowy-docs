using System.IO.Pipes;
using System.Text.Json;

namespace Flowy.App;

/// <summary>
/// One Flowy Docs per user. A second launch (<c>Flowy Docs.exe some\folder</c>, or a click on a folder's "Open with" entry) hands its
/// arguments to the one already running and ends, and the running one opens the folder. A named mutex says which is running; a named
/// pipe, open to this user only, carries the arguments.
/// </summary>
internal static class SingleInstance
{
    private sealed record Message(string Cwd, string[] Args);

    // The mutex is per logon session, so the pipe is too: the same user in a second session (remote desktop) must not meet this one's pipe.
    private static string PipeName(string key) => $"FlowyDocs.{Environment.UserName}.{System.Diagnostics.Process.GetCurrentProcess().SessionId}.{key}";

    private static string MutexName(string key) => $@"Local\FlowyDocs.{key}";

    /// <summary>Hands the arguments to the running instance, if there is one. True means it took them and this process should end.</summary>
    public static bool TryHandOver(string[] args, string cwd, string key = "main", int timeoutMilliseconds = 1500)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", PipeName(key), PipeDirection.Out, PipeOptions.CurrentUserOnly);
            client.Connect(timeoutMilliseconds);
            using var writer = new StreamWriter(client) { AutoFlush = true };
            writer.WriteLine(JsonSerializer.Serialize(new Message(cwd, args)));
            return true;
        }
        catch (Exception e) when (e is TimeoutException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Becomes the running instance and listens for arguments from later ones, or returns null when another already is. Dispose to stop.</summary>
    public static IDisposable? Own(string key, Action<string[], string> received)
    {
        var mutex = new Mutex(true, MutexName(key), out var owned);
        if (!owned)
        {
            mutex.Dispose();
            return null;
        }
        var stop = new CancellationTokenSource();
        var ready = TryOpen(key); // made here, not on the listener's thread: a launch right after this call finds a pipe to connect to
        _ = Task.Run(() => Listen(key, received, ready, stop));
        return new Owner(mutex, stop);
    }

    private static NamedPipeServerStream Open(string key) =>
        new(PipeName(key), PipeDirection.In, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

    private static NamedPipeServerStream? TryOpen(string key)
    {
        try
        {
            return Open(key);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    // A pipe with no instance waiting turns a second launch away, which is a race when launches come one after another. So the next
    // instance is made as soon as one is connected to, before its message is read, and the pipe is never without one while this runs.
    private static async Task Listen(string key, Action<string[], string> received, NamedPipeServerStream? next, CancellationTokenSource stop)
    {
        var token = stop.Token;
        try
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    var current = next ?? Open(key);
                    next = null;
                    await using (current)
                    {
                        await current.WaitForConnectionAsync(token);
                        next = TryOpen(key);
                        using var reader = new StreamReader(current);
                        var line = await reader.ReadLineAsync(token);
                        if (line is not null && JsonSerializer.Deserialize<Message>(line) is { Args: not null, Cwd: not null } message) received(message.Args, message.Cwd);
                    }
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (Exception)
                {
                    // A client that left half way, sent nonsense, or a pipe that can't be made: wait for the next, without spinning on it.
                    try
                    {
                        await Task.Delay(500, token);
                    }
                    catch (OperationCanceledException)
                    {
                        return;
                    }
                }
            }
        }
        finally
        {
            if (next is not null) await next.DisposeAsync();
            stop.Dispose();
        }
    }

    private sealed class Owner(Mutex mutex, CancellationTokenSource stop) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            try
            {
                stop.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // listener already exited and disposed the token source
            }
            try
            {
                mutex.ReleaseMutex();
            }
            catch (ApplicationException)
            {
                // released from another thread than took it: the process is ending anyway
            }
            mutex.Dispose();
        }
    }
}
