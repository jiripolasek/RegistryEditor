// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using System.Text;
using System.Text.Json.Nodes;
using JPSoftworks.Regedit.Core.Import;
using JPSoftworks.Regedit.Core.Registry;
using Microsoft.Win32;

namespace JPSoftworks.Regedit.Services;

internal sealed record AgentAttachment(
    string? FilePath = null,
    RegistryLocation? Key = null,
    bool IncludeSubkeys = false,
    bool IncludeBothViews = false)
{
    internal const int MaximumAttachments = 4;
    internal const int MaximumFileBytes = 16 * 1024;
    private const int MaximumKeyTextLength = 12 * 1024;

    internal string Label => this.FilePath is { } path ? Path.GetFileName(path) : this.Key!.Path;

    internal RegistryReadScope? ReadScope => this.Key is { } key ? new(key, this.IncludeSubkeys, this.IncludeBothViews) : null;

    internal bool IsValid => this.FilePath is { Length: > 0 } path
        ? this.Key is null && !this.IncludeSubkeys && !this.IncludeBothViews && Path.IsPathFullyQualified(path)
        : RegistryProposal.SupportsReadTarget(this.Key);

    internal bool SameResource(AgentAttachment other) => this.FilePath is { } path
        ? StringComparer.OrdinalIgnoreCase.Equals(path, other.FilePath)
        : this.Key is { } key && other.Key is { } otherKey && key.IsSameLocation(otherKey);

    internal bool MatchesKey(RegistryLocation key) => this.Key is { } attached
                                                      && (this.IncludeBothViews ? key with { View = attached.View } : key).IsSameLocation(
                                                          attached);

    internal async Task<string> ReadAsync(
        Func<RegistryLocation, int, CancellationToken, RegistryProposal.ValuePage> readValues,
        CancellationToken token)
    {
        if (this.FilePath is { } file)
        {
            return new JsonObject { ["file"] = this.Label, ["text"] = await ReadFileAsync(file, token).ConfigureAwait(false) }
                .ToJsonString();
        }

        return await Task.Run(() => ReadKey(this.Key!, readValues, token), token).ConfigureAwait(false);
    }

    private static async Task<string> ReadFileAsync(string path, CancellationToken token)
    {
        var label = Path.GetFileName(path);
        await using var stream = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.Asynchronous | FileOptions.SequentialScan);
        var bytes = new byte[MaximumFileBytes + 1];
        var length = await stream.ReadAtLeastAsync(bytes, bytes.Length, false, token).ConfigureAwait(false);
        if (length > MaximumFileBytes)
        {
            throw new IOException(string.Format(AppStrings.ChatAttachment_TooLarge, label));
        }

        using var buffer = new MemoryStream(bytes, 0, length, writable: false);
        using var reader = new StreamReader(buffer, new UTF8Encoding(false, true), detectEncodingFromByteOrderMarks: true);
        try
        {
            var text = await reader.ReadToEndAsync(token).ConfigureAwait(false);
            if (text.Any(character => char.IsControl(character) && character is not ('\r' or '\n' or '\t')))
            {
                throw new IOException(string.Format(AppStrings.ChatAttachment_NotText, label));
            }

            return text;
        }
        catch (DecoderFallbackException error)
        {
            throw new IOException(string.Format(AppStrings.ChatAttachment_Unsupported, label), error);
        }
    }

    private static string ReadKey(
        RegistryLocation key,
        Func<RegistryLocation, int, CancellationToken, RegistryProposal.ValuePage> readValues,
        CancellationToken token)
    {
        var values = new JsonArray();
        var remaining = MaximumKeyTextLength;
        var offset = 0;
        var result = new JsonObject
        {
            ["referenceKey"] = key.Path, ["view"] = key.View == RegistryView.Registry32 ? "32-bit" : "64-bit", ["values"] = values
        };
        while (true)
        {
            var page = readValues(key, offset, token);
            result["totalValues"] = page.TotalCount;
            foreach (var value in page.Values)
            {
                token.ThrowIfCancellationRequested();
                var item = RegistryProposalMcp.DescribeValue(value, canPropose: false);
                remaining -= item.ToJsonString().Length;
                if (remaining < 0)
                {
                    result["truncated"] = true;
                    return result.ToJsonString();
                }

                values.Add((JsonNode)item);
            }

            if (page.NextOffset is not { } next)
            {
                return result.ToJsonString();
            }

            offset = next;
        }
    }
}
