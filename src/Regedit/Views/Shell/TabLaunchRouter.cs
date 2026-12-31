// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using JPSoftworks.Regedit.Core.Registry;
using JPSoftworks.Regedit.Infrastructure;
using JPSoftworks.Regedit.Persistence;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Dispatching;
using Microsoft.Win32.SafeHandles;
using Windows.Win32;

namespace JPSoftworks.Regedit.Views.Shell;

internal sealed partial class TabLaunchRouter : IDisposable
{
    private const PipeOptions Options = PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly;
    private const int ListenerCount = 4;
    private const int MaxBytes = 32768 * sizeof(char);
    private static readonly int SessionId = GetSessionId();
    private static readonly string Prefix = GetPrefix();
    private readonly DispatcherQueue _dispatcher;
    private readonly Func<MainWindow?> _destination;
    private readonly ILogger _logger;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Task _listener;

    internal TabLaunchRouter(DispatcherQueue dispatcher, Func<MainWindow?> destination, ILogger logger)
    {
        this._dispatcher = dispatcher;
        this._destination = destination;
        this._logger = logger;
        // Keep accepting other launches while a sender compares activation times across editors.
        this._listener = Task.WhenAll(Enumerable.Range(0, ListenerCount).Select(_ => this.ListenAsync(this._lifetime.Token)));
    }

    private static int GetSessionId()
    {
        using var process = Process.GetCurrentProcess();
        return process.SessionId;
    }

    private static string GetPrefix()
    {
        using var identity = WindowsIdentity.GetCurrent();
        var administrator = new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        var scope = $"{Environment.ProcessPath}\0{AppSettings.Folder}\0{SessionId}\0{administrator}".ToUpperInvariant();
        return "Regedit.Tabs.1." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(scope))) + ".";
    }

    private static bool IsEditor(uint processId)
    {
        try
        {
            using var process = Process.GetProcessById((int)processId);
            return process.SessionId == SessionId && process.MainModule?.FileName is { } path
                && path.Equals(Environment.ProcessPath, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception)
        {
            return false;
        }
    }

    public void Dispose()
    {
        this._lifetime.Cancel();
        this._listener.GetAwaiter().GetResult();
        this._lifetime.Dispose();
    }

    internal static async Task<bool> TryRedirectAsync(string[] arguments)
    {
        var processes = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(Environment.ProcessPath)!);
        var probes = new List<Task<Candidate?>>();
        foreach (var process in processes)
        {
            using (process)
            {
                if (process.Id != Environment.ProcessId && HasListener(process.Id))
                {
                    probes.Add(ProbeAsync(process.Id));
                }
            }
        }

        var candidates = await Task.WhenAll(probes).ConfigureAwait(false);
        try
        {
            // Preserve the parsed tokens, including literal quotes and trailing spaces, in one bounded message.
            var data = MemoryMarshal.AsBytes(string.Join('\0', arguments).AsSpan()).ToArray();
            if (data.Length > MaxBytes)
            {
                return false;
            }

            foreach (var candidate in candidates.OfType<Candidate>().OrderByDescending(item => item.LastActivated))
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(4));
                PInvoke.AllowSetForegroundWindow((uint)candidate.ProcessId);
                await candidate.Pipe.WriteAsync(data, timeout.Token).ConfigureAwait(false);
                var accepted = new byte[1];
                await candidate.Pipe.ReadExactlyAsync(accepted, timeout.Token).ConfigureAwait(false);
                if (accepted[0] == 1)
                {
                    return true;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException)
        {
            // The chosen instance closed or stopped responding during the handoff.
        }
        finally
        {
            foreach (var candidate in candidates)
            {
                candidate?.Pipe.Dispose();
            }
        }

        return false;
    }

    private sealed record Candidate(int ProcessId, NamedPipeClientStream Pipe, long LastActivated);

    private static unsafe bool HasListener(int processId)
    {
        const int errorFileNotFound = 2;
        // A busy pipe still gets the normal connection timeout. Console commands and other profiles have no pipe.
        fixed (char* name = @"\\.\pipe\" + Prefix + processId)
        {
            return PInvoke.WaitNamedPipe(name, 1) || Marshal.GetLastPInvokeError() != errorFileNotFound;
        }
    }

    private static async Task<Candidate?> ProbeAsync(int processId)
    {
        var pipe = new NamedPipeClientStream(".", Prefix + processId, PipeDirection.InOut, Options, TokenImpersonationLevel.Anonymous);
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(1));
            await pipe.ConnectAsync(timeout.Token).ConfigureAwait(false);
            if (GetNamedPipeServerProcessId(pipe.SafePipeHandle, out var owner) && owner == processId && IsEditor(owner))
            {
                var stamp = new byte[sizeof(long)];
                await pipe.ReadExactlyAsync(stamp, timeout.Token).ConfigureAwait(false);
                var lastActivated = BitConverter.ToInt64(stamp);
                if (lastActivated > 0)
                {
                    return new Candidate(processId, pipe, lastActivated);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            // Other builds, profiles and sessions do not participate.
        }

        pipe.Dispose();
        return null;
    }

    private async Task ListenAsync(CancellationToken lifetime)
    {
        try
        {
            while (!lifetime.IsCancellationRequested)
            {
                NamedPipeServerStream pipe;
                try
                {
                    pipe = new NamedPipeServerStream(
                        Prefix + Environment.ProcessId, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
                        PipeTransmissionMode.Message, Options);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    this._logger.LogFailure(LogLevel.Warning, "Listen for tab launches", ex);
                    await Task.Delay(TimeSpan.FromSeconds(1), lifetime).ConfigureAwait(false);
                    continue;
                }

                using (pipe)
                {
                    try
                    {
                        await pipe.WaitForConnectionAsync(lifetime).ConfigureAwait(false);
                        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
                        timeout.CancelAfter(TimeSpan.FromSeconds(3));
                        await this.ReceiveAsync(pipe, timeout.Token).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is IOException or OperationCanceledException or ArgumentException or Win32Exception)
                    {
                        // A probe can disconnect even before WaitForConnectionAsync starts.
                    }
                }
            }
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested)
        {
        }
    }

    private async Task ReceiveAsync(NamedPipeServerStream pipe, CancellationToken token)
    {
        if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle, out var client) || !IsEditor(client))
        {
            return;
        }

        var stamp = await this.DispatchAsync(null, token).ConfigureAwait(false);
        await pipe.WriteAsync(BitConverter.GetBytes(stamp), token).ConfigureAwait(false);
        if (stamp == 0)
        {
            return;
        }

        var buffer = new byte[MaxBytes];
        var count = await pipe.ReadAsync(buffer, token).ConfigureAwait(false);
        if (count == 0 || count % sizeof(char) != 0 || !pipe.IsMessageComplete)
        {
            return;
        }

        var arguments = new string(MemoryMarshal.Cast<byte, char>(buffer.AsSpan(0, count))).Split('\0');
        var targets = RegistryLaunch.ParseArguments(arguments, out var mode);
        var accepted = mode == RegistryLaunchMode.NewTab && await this.DispatchAsync(targets, token).ConfigureAwait(false) > 0;
        await pipe.WriteAsync(new byte[] { accepted ? (byte)1 : (byte)0 }, token).ConfigureAwait(false);
    }

    private Task<long> DispatchAsync(RegistryLaunchTarget[]? targets, CancellationToken token)
    {
        var completion = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!this._dispatcher.TryEnqueue(() =>
            {
                if (token.IsCancellationRequested || this._destination() is not { LastActivated: > 0 } window)
                {
                    completion.TrySetResult(0);
                    return;
                }

                // Acknowledge on the UI thread before starting potentially slow registry work.
                completion.TrySetResult(window.LastActivated);
                if (targets is not null)
                {
                    window.OpenLaunchTabs(targets);
                }
            }))
        {
            return Task.FromResult(0L);
        }

        return completion.Task.WaitAsync(token);
    }

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint processId);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint processId);
}
