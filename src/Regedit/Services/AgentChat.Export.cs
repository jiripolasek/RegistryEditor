// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using System.Globalization;
using System.Text;
using JPSoftworks.Regedit.Controls.Conversation;
using JPSoftworks.Regedit.Core.Import;
using JPSoftworks.Regedit.Core.Registry;
using Microsoft.Win32;

namespace JPSoftworks.Regedit.Services;

internal sealed partial class AgentChat
{
    internal string ExportMarkdown()
    {
        var text = new StringBuilder().AppendLine($"# {this.Title.ReplaceLineEndings(" ")}").AppendLine();
        Data(string.Format(AppStrings.ChatExport_Agent, this.ProviderInfo.Name));
        if (this.Target is { } target)
        {
            Data(string.Format(AppStrings.ChatExport_StartingKeyFormat, Key(target)));
        }

        foreach (var entry in this.History.Entries)
        {
            switch (entry)
            {
                case ConversationMessage { Text.Length: > 0 } message:
                    Heading(message.Author, message);
                    text.AppendLine(message.Text);
                    break;
                case ConversationDivider divider:
                    text.AppendLine().AppendLine("---").AppendLine().AppendLine(divider.Text);
                    break;
                case ConversationReferences references:
                    Heading(references.Summary ?? AppStrings.ChatMessage_ReferencedKeys, references);
                    if (references.Data is ReadActivityData activity)
                    {
                        // The sidebar groups successful reads by branch. Keep each recorded path in the transcript.
                        foreach (var read in activity.Report.Entries)
                        {
                            Data($"{Key(read.Key)} · {FormatReadEntry(read)}");
                        }

                        foreach (var key in activity.References.Where(key =>
                                     !activity.Report.Entries.Any(read => read.Key.IsSameLocation(key))))
                        {
                            Data(string.Format(AppStrings.ChatExport_ReferencedFormat, Key(key)));
                        }
                    }
                    else
                    {
                        foreach (var reference in references.Items)
                        {
                            Data(reference.Description);
                        }
                    }

                    if (references.Footer is { } footer)
                    {
                        Data(footer);
                    }

                    break;
                case ConversationArtifact { Data: RegistryProposal proposal } artifact:
                    Heading(artifact.Title, artifact);
                    Data(proposal.Outcome is null ? AppStrings.AgentProposalStatus_NotApplied : artifact.Detail);
                    if (proposal.Edits.Count > 0
                        && RegistryFileDocument.Parse(proposal.Source).Metadata.Description is { Length: > 0 } reason)
                    {
                        Data(reason);
                    }

                    foreach (var edit in proposal.Edits)
                    {
                        Data($"{Key(edit.Key)} · {edit.Before.DisplayName} ({edit.Before.TypeName})");
                        Data($"  {FormatProposalValue(edit.Before, preview: false)} → {FormatProposalValue(edit.After, preview: false)}");
                    }

                    if (proposal.RenameDestination is { } destination)
                    {
                        Data(string.Format(AppStrings.ChatExport_RenameKeyFormat, Key(proposal.Target), destination.Path));
                    }

                    break;
                case ConversationArtifact { Data: AgentNoteDraft draft } note:
                    Heading(note.Title, note);
                    Data(Key(draft.Note.Location));
                    if (draft.Note.ValueName is not null)
                    {
                        Data(string.Format(AppStrings.ChatExport_Value, note.Detail));
                    }

                    text.AppendLine().AppendLine(draft.Note.Text);
                    break;
            }
        }

        return text.ToString().ReplaceLineEndings("\r\n");

        void Heading(string label, ConversationEntry entry)
        {
            var time = entry.CreatedAt.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture);
            text.AppendLine().AppendLine($"## {label} · {time}").AppendLine();
        }

        void Data(string value) => text.Append("    ").AppendLine(value.ReplaceLineEndings("\r\n    "));

        static string Key(RegistryLocation key) =>
            $"{key.Path} · {(key.View == RegistryView.Registry32 ? AppStrings.RegistryView_Bits32 : AppStrings.RegistryView_Bits64)}";
    }
}
