// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using JPSoftworks.Regedit.Infrastructure;
using Microsoft.Extensions.Logging;

namespace JPSoftworks.Regedit.Services;

/// <summary>One failing observer must not prevent other windows from receiving an update.</summary>
internal sealed class PreferenceNotifications(ILogger? logger)
{
    internal void Invoke<T>(T? handlers, Action<T> invoke)
        where T : Delegate
    {
        foreach (var handler in Delegate.EnumerateInvocationList(handlers))
        {
            try
            {
                invoke(handler);
            }
            catch (Exception ex)
            {
                logger?.LogFailure(LogLevel.Warning, "Notify preference change", ex);
            }
        }
    }
}
