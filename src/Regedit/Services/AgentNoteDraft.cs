// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using System.Security.Cryptography;
using System.Text;
using JPSoftworks.Regedit.Core.Import;
using JPSoftworks.Regedit.Core.Registry;
using JPSoftworks.Regedit.Core.Workspaces;

namespace JPSoftworks.Regedit.Services;

internal sealed record AgentNoteDraft(KeyNote Note, string? BaselineHash, bool Replace, RegistryLocation? Scope = null)
{
    internal const int MaximumDraftLength = 8192;

    internal void Validate()
    {
        if (this.Note is not { MatchRule: null, Text.Length: > 0 and <= MaximumDraftLength }
            || !RegistryProposal.SupportsTarget(this.Note.Location)
            || string.IsNullOrWhiteSpace(this.Note.Text)
            || this.BaselineHash is { } hash && (hash.Length != 64 || !hash.All(Uri.IsHexDigit)))
        {
            throw new ArgumentException("The saved note draft is invalid.");
        }

        this.Note.Validate();
    }

    internal static string? Hash(string? text) =>
        text is null ? null : Convert.ToHexString(SHA256.HashData(Encoding.Unicode.GetBytes(text)));

    internal string ReviewText(string? currentText)
    {
        if (!string.Equals(Hash(currentText), this.BaselineHash, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("The saved note changed since this draft was prepared. Ask for a new draft.");
        }

        return this.Replace || currentText is null ? this.Note.Text : currentText + "\n\n" + this.Note.Text;
    }
}
