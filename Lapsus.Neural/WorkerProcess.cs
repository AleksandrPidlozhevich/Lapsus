using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace Lapsus.Neural;

internal sealed record WorkerReply<T>(T? Value = default, string? Error = null, bool Cancelled = false);

// A model in a process of its own: the graphics driver keeps hundreds of megabytes until the process ends.
public sealed class WorkerClient(string arg, string? exe = null)
{
    internal const string CancelLine = "cancel";

    internal static readonly JsonSerializerOptions Json =
        new() { NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals };

    private Process? _process;

    public bool IsRunning => Volatile.Read(ref _process) is not null;

    // One request at a time: the caller keeps others out.
    public async Task<TReply> AskAsync<TRequest, TReply>(TRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Process? process = null;
        WorkerReply<TReply> reply;
        try
        {
            if (Volatile.Read(ref _process) is { HasExited: true })
                Stop();
            process = _process ??= Start(arg, exe);
            var input = process.StandardInput.BaseStream;
            await JsonSerializer.SerializeAsync(input, request, Json, CancellationToken.None).ConfigureAwait(false);
            input.WriteByte((byte)'\n');
            await input.FlushAsync(CancellationToken.None).ConfigureAwait(false);

            string? line;
            await using (cancellationToken.Register(() => Cancel(process)))
                line = await process.StandardOutput.ReadLineAsync(CancellationToken.None).ConfigureAwait(false);
            reply = line is null
                ? throw new InvalidOperationException("the AI process stopped")
                : JsonSerializer.Deserialize<WorkerReply<TReply>>(line, Json)!;
        }
        catch (Exception) when (process is not null && Volatile.Read(ref _process) != process)
        {
            throw new OperationCanceledException("the model was unloaded");
        }
        catch
        {
            // a reply left unread would answer the next request
            Stop();
            throw;
        }

        if (reply.Cancelled)
            throw new OperationCanceledException(cancellationToken);
        if (reply.Error is { } error)
            throw new InvalidOperationException(error);
        return reply.Value!;
    }

    public void Stop()
    {
        if (Interlocked.Exchange(ref _process, null) is not { } process)
            return;
        try
        {
            process.Kill();
            // the model's file stays locked until the process is gone
            process.WaitForExit(3000);
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
        {
        }
        process.Dispose();
    }

    internal static Process Start(string arg, string? exe)
    {
        var start = new ProcessStartInfo(exe ?? Environment.ProcessPath!, arg)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true
        };
        return Process.Start(start)!;
    }

    // runs on the thread that cancels, the UI's too
    private static void Cancel(Process process)
    {
        try
        {
            process.StandardInput.WriteLine(CancelLine);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException)
        {
        }
    }
}

public static class WorkerHost
{
    public static void Run<TRequest, TReply>(Func<TRequest, CancellationToken, Task<TReply>> answer)
    {
        using var input = new StreamReader(Console.OpenStandardInput());
        var output = new StreamWriter(Console.OpenStandardOutput()) { AutoFlush = true };
        CancellationTokenSource? current = null;
        while (input.ReadLine() is { } line)
        {
            if (line == WorkerClient.CancelLine)
            {
                current?.Cancel();
                continue;
            }

            var request = JsonSerializer.Deserialize<TRequest>(line, WorkerClient.Json)!;
            var token = (current = new CancellationTokenSource()).Token;
            _ = Task.Run(async () => output.WriteLine(
                JsonSerializer.Serialize(await ReplyAsync(answer, request, token).ConfigureAwait(false), WorkerClient.Json)));
        }

        // Lapsus is gone; a normal exit would wait for native threads still decoding
        Process.GetCurrentProcess().Kill();
    }

    private static async Task<WorkerReply<TReply>> ReplyAsync<TRequest, TReply>(
        Func<TRequest, CancellationToken, Task<TReply>> answer, TRequest request, CancellationToken cancel)
    {
        try
        {
            return new WorkerReply<TReply>(await answer(request, cancel).ConfigureAwait(false));
        }
        catch (OperationCanceledException)
        {
            return new WorkerReply<TReply>(Cancelled: true);
        }
        catch (Exception ex)
        {
            return new WorkerReply<TReply>(Error: ex.Message);
        }
    }
}
