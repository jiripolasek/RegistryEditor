// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using JPSoftworks.Regedit.Infrastructure;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Dispatching;
using Windows.Win32;

namespace JPSoftworks.Regedit.Views.Tools;

internal sealed class AgentSourceTabs : IDisposable
{
    private const PipeOptions PipeSettings = PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly;
    private readonly string _pipePrefix;
    private readonly DispatcherQueue _dispatcher;
    private readonly Func<Guid, bool, bool> _findTab;
    private readonly ILogger _logger;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly CancellationToken _token;
    private readonly Task _listener;

    internal AgentSourceTabs(string profile, DispatcherQueue dispatcher, Func<Guid, bool, bool> findTab, ILogger logger)
    {
        var profileKey = Path.TrimEndingDirectorySeparator(Path.GetFullPath(profile)).ToUpperInvariant();
        this._pipePrefix = "Regedit.CopilotSource." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(profileKey))) + ".";
        this._dispatcher = dispatcher;
        this._findTab = findTab;
        this._logger = logger;
        this._token = this._lifetime.Token;
        this._listener = this.ListenAsync();
    }

    public void Dispose()
    {
        this._lifetime.Cancel();
        this._listener.GetAwaiter().GetResult();
        this._lifetime.Dispose();
    }

    internal async Task<int?> FindAsync(Guid id)
    {
        var processes = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(Environment.ProcessPath)!);
        var searches = new List<Task<int?>>();
        foreach (var process in processes)
        {
            using (process)
            {
                if (process.Id != Environment.ProcessId)
                {
                    searches.Add(this.ProbeAsync(process.Id, id));
                }
            }
        }

        var matches = await Task.WhenAll(searches).ConfigureAwait(false);
        return matches.FirstOrDefault(match => match is not null);
    }

    internal Task<bool> ActivateAsync(int processId, Guid id) => this.RequestAsync(processId, id, activate: true);

    private async Task<int?> ProbeAsync(int processId, Guid id) =>
        await this.RequestAsync(processId, id, activate: false).ConfigureAwait(false) ? processId : null;

    private async Task<bool> RequestAsync(int processId, Guid id, bool activate)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(this._token);
        timeout.CancelAfter(TimeSpan.FromMilliseconds(600));
        try
        {
            await using var pipe = new NamedPipeClientStream(".", this._pipePrefix + processId, PipeDirection.InOut, PipeSettings);
            await pipe.ConnectAsync(timeout.Token).ConfigureAwait(false);
            if (activate)
            {
                PInvoke.AllowSetForegroundWindow((uint)processId);
            }

            var request = new byte[17];
            request[0] = activate ? (byte)1 : (byte)0;
            id.TryWriteBytes(request.AsSpan(1));
            await pipe.WriteAsync(request, timeout.Token).ConfigureAwait(false);
            var response = new byte[1];
            await pipe.ReadExactlyAsync(response, timeout.Token).ConfigureAwait(false);
            return response[0] == 1;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            return false;
        }
    }

    private async Task ListenAsync()
    {
        try
        {
            while (!this._lifetime.IsCancellationRequested)
            {
                await using var pipe = new NamedPipeServerStream(
                    this._pipePrefix + Environment.ProcessId, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeSettings);
                await pipe.WaitForConnectionAsync(this._lifetime.Token).ConfigureAwait(false);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(this._lifetime.Token);
                timeout.CancelAfter(TimeSpan.FromSeconds(1));
                try
                {
                    var request = new byte[17];
                    await pipe.ReadExactlyAsync(request, timeout.Token).ConfigureAwait(false);
                    var found = request[0] is 0 or 1
                                && await this.CheckTabAsync(new Guid(request.AsSpan(1)), request[0] == 1, timeout.Token)
                                    .ConfigureAwait(false);
                    await pipe.WriteAsync(new byte[] { found ? (byte)1 : (byte)0 }, timeout.Token).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is IOException or OperationCanceledException)
                {
                }
            }
        }
        catch (OperationCanceledException) when (this._lifetime.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            this._logger.LogFailure(LogLevel.Warning, "Listen for agent chat source-tab requests", ex);
        }
    }

    private Task<bool> CheckTabAsync(Guid id, bool activate, CancellationToken token)
    {
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!this._dispatcher.TryEnqueue(() =>
            {
                try
                {
                    completion.TrySetResult(!token.IsCancellationRequested && this._findTab(id, activate));
                }
                catch (Exception ex) when (ex is InvalidOperationException or COMException)
                {
                    this._logger.LogFailure(LogLevel.Warning, "Activate agent chat source tab", ex);
                    completion.TrySetResult(false);
                }
            }))
        {
            return Task.FromResult(false);
        }

        return completion.Task.WaitAsync(token);
    }
}
