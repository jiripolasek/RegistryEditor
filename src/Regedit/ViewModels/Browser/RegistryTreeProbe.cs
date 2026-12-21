// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using System.ComponentModel;
using System.Security;
using JPSoftworks.Regedit.Core.Registry;

namespace JPSoftworks.Regedit.ViewModels.Browser;

internal sealed class RegistryTreeProbe
{
    private readonly Func<RegistryLocation, CancellationToken, bool> _hasSubKeys;
    private readonly SemaphoreSlim _worker = new(1);

    internal bool CheckRemoteSubKeys { get; set; } = true;

    internal RegistryTreeProbe(Func<RegistryLocation, CancellationToken, bool> hasSubKeys)
    {
        this._hasSubKeys = hasSubKeys;
    }

    internal bool IsEnabledFor(string? machine)
    {
        return machine is null || this.CheckRemoteSubKeys;
    }

    internal async Task ReadAsync(IReadOnlyList<RegistryLocation> visible, Action<RegistryLocation, bool?> apply, CancellationToken token)
    {
        // All rows in a tree belong to the same computer.
        if (visible.Count == 0 || !this.IsEnabledFor(visible[0].Machine))
        {
            return;
        }

        // A cancelled remote call may still be inside Windows. Keep the next viewport from starting another one.
        await this._worker.WaitAsync(token);
        try
        {
            // Publish remote results individually. Local reads can share a trip to the UI thread.
            var batchSize = visible[0].Machine is null ? 32 : 1;
            foreach (var batch in visible.Chunk(batchSize))
            {
                var results = await Task.Run(() => Array.ConvertAll(batch, Read), token);
                for (var index = 0; index < batch.Length; index++)
                {
                    token.ThrowIfCancellationRequested();
                    apply(batch[index], results[index]);
                }
            }
        }
        finally
        {
            this._worker.Release();
        }

        bool? Read(RegistryLocation location)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                return this._hasSubKeys(location, token);
            }
            catch (Exception ex) when (ex is Win32Exception or IOException or UnauthorizedAccessException or SecurityException)
            {
                // Leave inaccessible keys expandable so an explicit attempt can report the error.
                return null;
            }
        }
    }
}
