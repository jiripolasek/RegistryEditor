// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using CommunityToolkit.WinUI.Controls;
using JPSoftworks.Regedit.Dialogs;
using JPSoftworks.Regedit.Services;
using JPSoftworks.Regedit.Views.Tools;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace JPSoftworks.Regedit.Views.Pages;

public sealed partial class SettingsPage
{
    private static StackPanel CreateCustomAgentSettings(AgentChatStore store, AgentWorkspace workspace, WindowDialogPresenter dialogs)
    {
        var add = new Button { Content = "Add agent" };
        AutomationProperties.SetAutomationId(add, "AddCustomAgent");
        AutomationProperties.SetName(add, "Add custom agent");
        add.Click += async (_, _) => await ShowCustomAgentEditorAsync(store, workspace, dialogs, existing: null);
        var list = new StackPanel { Spacing = 4 };
        var panel = new StackPanel
        {
            Spacing = 4,
            Children =
            {
                new SettingsCard
                {
                    Header = "Custom agents",
                    Description = "Connect a local agent that supports ACP over standard input and output.",
                    Content = add
                },
                list
            }
        };
        panel.Loaded += (_, _) =>
        {
            workspace.ProvidersChanged += Refresh;
            Refresh(null, EventArgs.Empty);
        };
        panel.Unloaded += (_, _) => workspace.ProvidersChanged -= Refresh;
        return panel;

        void Refresh(object? sender, EventArgs args)
        {
            list.Children.Clear();
            foreach (var provider in workspace.Providers.Where(provider => provider.CustomId is not null))
            {
                var edit = new Button { Content = "Edit" };
                AutomationProperties.SetName(edit, $"Edit {provider.Name}");
                edit.Click += async (_, _) => await ShowCustomAgentEditorAsync(store, workspace, dialogs, provider);
                var remove = new Button { Content = "Remove" };
                AutomationProperties.SetName(remove, $"Remove {provider.Name}");
                remove.Click += async (_, _) => await ConfirmRemoveCustomAgentAsync(store, workspace, dialogs, provider);
                var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { edit, remove } };
                list.Children.Add(new SettingsCard { Header = provider.Name, Content = actions });
            }
        }
    }

    private static async Task ConfirmRemoveCustomAgentAsync(
        AgentChatStore store,
        AgentWorkspace workspace,
        WindowDialogPresenter dialogs,
        AgentProviderInfo provider)
    {
        var dialog = new AppDialog(
            $"Remove “{provider.Name}”?",
            "This deletes the agent’s configuration. You can still open its saved chats and review their proposals.", "Remove",
            defaultButton: ContentDialogButton.Close);
        if (provider.CustomId is not { } id || await dialogs.ShowAsync(dialog) != ContentDialogResult.Primary)
        {
            return;
        }

        try
        {
            store.RemoveCustomAgent(provider);
            workspace.RefreshCustomAgents(id);
        }
        catch (Exception ex) when (IsAgentSettingsError(ex))
        {
            await dialogs.ShowAsync(
                new AppDialog("Could not remove the agent", ex.Message, close: "Close", defaultButton: ContentDialogButton.Close));
        }
    }

    private static async Task ShowCustomAgentEditorAsync(
        AgentChatStore store,
        AgentWorkspace workspace,
        WindowDialogPresenter dialogs,
        AgentProviderInfo? existing)
    {
        var id = existing?.CustomId ?? Guid.NewGuid();
        var provider = existing ?? AgentProviderInfo.Custom(id);
        AgentProviderSettings original;
        try
        {
            original = store.ReadSettings(provider);
        }
        catch (Exception ex) when (IsAgentSettingsError(ex))
        {
            await dialogs.ShowAsync(
                new AppDialog("Could not read agent settings", ex.Message, close: "Close", defaultButton: ContentDialogButton.Close));
            return;
        }

        var name = Field("CustomAgentName", "Name", original.Name, 64);
        var executable = Field("CustomAgentExecutable", "ACP executable path", original.Executable, 1024);
        var arguments = Field("CustomAgentArguments", "Launch arguments (optional)", original.Arguments, 4096);
        var model = Field("CustomAgentModel", "Default model ID", original.Model, 128);
        model.PlaceholderText = original.LastModelId is { } last ? $"Last used: {last}" : "Agent default";
        var effort = Field("CustomAgentEffort", "Default reasoning effort ID", original.Effort, 64);
        effort.PlaceholderText = "Model default";
        var instructions = CreateInstructionsEditor("CustomAgentInstructions", "Additional instructions", original.Instructions);
        var error = new InfoBar { IsClosable = false, Severity = InfoBarSeverity.Error };
        var connection = CreateAgentConnectionTest(
            provider, "CustomAgent",
            () => original with
            {
                Executable = OptionalAgentSetting(executable.Text),
                Arguments = OptionalAgentSetting(arguments.Text),
                Model = OptionalAgentSetting(model.Text)
            }, executable, model);
        var form = new StackPanel
        {
            Spacing = 8,
            Children =
            {
                name,
                executable,
                arguments,
                model,
                effort,
                instructions,
                connection.Button,
                connection.Status,
                error
            }
        };
        var dialog = new AppDialog(existing is null ? "Add custom agent" : "Edit custom agent", form, existing is null ? "Add" : "Save");
        dialog.FocusOnOpen(name);
        name.TextChanged += (_, _) => UpdateSaveState();
        executable.TextChanged += (_, _) =>
        {
            UpdateSaveState();
            connection.Reset();
        };
        arguments.TextChanged += (_, _) => connection.Reset();
        model.TextChanged += (_, _) => connection.Reset();
        UpdateSaveState();
        dialog.PrimaryButtonClick += (_, args) =>
        {
            try
            {
                var editedInstructions = ReadInstructionsText(instructions);
                store.UpdateSettings(
                    provider, latest =>
                    {
                        var edited = latest with
                        {
                            Name = FieldValue(name, original.Name, latest.Name),
                            Executable = FieldValue(executable, original.Executable, latest.Executable),
                            Arguments = FieldValue(arguments, original.Arguments, latest.Arguments),
                            Model = FieldValue(model, original.Model, latest.Model),
                            Effort = FieldValue(effort, original.Effort, latest.Effort),
                            Instructions = editedInstructions != original.Instructions ? editedInstructions : latest.Instructions
                        };
                        provider.ValidateCustomSettings(edited);
                        return edited;
                    }, allowCustomCreation: existing is null);
                workspace.RefreshCustomAgents(id);
            }
            catch (Exception ex) when (IsAgentSettingsError(ex))
            {
                error.Message = ex.Message;
                error.IsOpen = true;
                args.Cancel = true;
            }
        };
        await dialogs.ShowAsync(dialog);

        void UpdateSaveState() => dialog.IsPrimaryButtonEnabled
            = !string.IsNullOrWhiteSpace(name.Text) && !string.IsNullOrWhiteSpace(executable.Text);

        static TextBox Field(string id, string header, string? value, int maxLength)
        {
            var input = new TextBox { Header = header, Text = value ?? string.Empty, MaxLength = maxLength };
            AutomationProperties.SetAutomationId(input, id);
            return input;
        }

        static string? FieldValue(TextBox field, string? original, string? latest)
        {
            var value = OptionalAgentSetting(field.Text);
            return value != original ? value : latest;
        }
    }
}
