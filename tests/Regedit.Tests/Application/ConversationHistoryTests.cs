// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using JPSoftworks.Regedit.Controls.Conversation;

namespace JPSoftworks.Regedit.Tests.Application;

internal static class ConversationHistoryTests
{
    internal static void Run(Action<bool, string> check)
    {
        var history = new ConversationHistory { Draft = "Unsent follow-up" };
        var question = history.AddMessage("You", "Change the timeout", isUser: true);
        var reply = history.AddMessage("Copilot", string.Empty, isUser: false);
        var proposal = new ConversationArtifact("Proposal 1", "Timeout", "Review proposal", new object(), DateTimeOffset.Now);
        history.Entries.Add(proposal);
        check(history.LatestMessage == question, "An empty reply or an artifact does not displace the latest text message");

        var updates = 0;
        reply.TextChanged += (_, _) => updates++;
        reply.Append("Proposed ");
        reply.Append("a timeout change.");
        check(
            history.Entries is [var first, var second, var third] && first == question && second == reply && third == proposal,
            "A streaming reply stays before its inline proposal");
        check(
            history.LatestMessage == reply && reply.Text == "Proposed a timeout change.",
            "The copy affordance follows the latest nonempty text");
        check(updates == 2, "Another sidebar observing the same reply receives each streamed update");
        check(ReferenceEquals(history.Artifacts.Single(), proposal), "The quick list references the same artifact as the transcript");

        var other = new ConversationHistory { Draft = "Another draft" };
        other.AddMessage("You", "Change a different value", isUser: true);
        check(
            history.Draft == "Unsent follow-up" && other.Draft == "Another draft" && !other.Artifacts.Any(),
            "Each chat keeps its own draft and proposals");

        var drafts = new List<string>();
        history.DraftChanged += (_, _) => drafts.Add(history.Draft);
        history.Draft = "Continue from another window";
        history.Draft = "Continue from another window";
        check(drafts.SequenceEqual(["Continue from another window"]), "A shared draft notifies other sidebars once per edit");
    }
}
