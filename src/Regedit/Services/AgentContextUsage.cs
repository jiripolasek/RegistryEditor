// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using System.Text.Json;

namespace JPSoftworks.Regedit.Services;

internal sealed record AgentContextUsage(long Used, long Size, decimal? Cost = null, string? Currency = null)
{
    internal double Percentage => Math.Min(100.0, 100.0 * this.Used / this.Size);

    internal static AgentContextUsage? Read(JsonElement update)
    {
        if (update.ValueKind != JsonValueKind.Object
            || !update.TryGetProperty("used", out var used)
            || used.ValueKind != JsonValueKind.Number
            || !used.TryGetInt64(out var count)
            || count < 0
            || !update.TryGetProperty("size", out var size)
            || size.ValueKind != JsonValueKind.Number
            || !size.TryGetInt64(out var capacity)
            || capacity <= 0)
        {
            return null;
        }

        if (update.TryGetProperty("cost", out var cost)
            && cost.ValueKind == JsonValueKind.Object
            && cost.TryGetProperty("amount", out var amount)
            && amount.ValueKind == JsonValueKind.Number
            && amount.TryGetDecimal(out var total)
            && total >= 0
            && AgentSessionOptions.ReadText(cost, "currency") is { Length: > 0 and <= 16 } currency
            && !currency.Any(char.IsControl))
        {
            return new AgentContextUsage(count, capacity, total, currency);
        }

        return new AgentContextUsage(count, capacity);
    }
}
