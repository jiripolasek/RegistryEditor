// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using System.ComponentModel;
using System.Text.Json;
using CommunityToolkit.WinUI.Controls;
using JPSoftworks.Regedit.Dialogs;
using JPSoftworks.Regedit.Infrastructure.Input;
using JPSoftworks.Regedit.Models.Settings;
using JPSoftworks.Regedit.Services;
using JPSoftworks.Regedit.Views.Tools;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Windows.System;

namespace JPSoftworks.Regedit.Views.Pages;

public sealed partial class SettingsPage
{
    private AgentWorkspace? _agentWorkspace;
    private Func<bool>? _restoreRegistryAccess;

    private void AddAgentSettings(AgentChatStore store, WindowDialogPresenter dialogs, Section section)
    {
        this._agentWorkspace = ((App)Application.Current).AgentChats;
        this.AgentChatShortcutButton.Click += async (_, _) => await this.ChangeAgentChatShortcutAsync(dialogs);
        List<Item> chat =
        [
            this.Editor(
                SettingsTarget.AgentEnterKey, this.AgentEnterKeyCard, "AgentChatEnterBehavior",
                options: [AppStrings.AgentSettings_NewLine, AppStrings.AgentSettings_SendMessage])
        ];
        this.AgentChatOptions.Children.Add(this.CreateRegistryAccessSettings(this._agentWorkspace, chat));
        this.AgentChatOptions.Children.Add(CreateAgentInstructionsSettings(store, chat));
        section.AddGroup(SettingsTarget.ChatHeading, this.ChatHeading, [.. chat]);

        List<Item> providers = [];
        foreach (var provider in AgentProviderInfo.All)
        {
            section.Panel.Children.Add(CreateAgentSettings(provider, store, providers));
        }

        section.Panel.Children.Add(CreateCustomAgentSettings(store, this._agentWorkspace, dialogs, providers));
        section.AddGroup(SettingsTarget.ProvidersHeading, this.ProvidersHeading, [.. providers]);
    }

    private async Task ChangeAgentChatShortcutAsync(WindowDialogPresenter dialogs)
    {
        var saved = this.ViewModel.AgentChatShortcut;
        var candidate = saved;
        var recorder = new TextBox { IsReadOnly = true, Text = this.ViewModel.AgentChatShortcutLabel };
        AutomationProperties.SetName(recorder, AppStrings.Settings_AgentChatShortcut);
        AutomationProperties.SetAutomationId(recorder, "RecordAgentChatShortcut");
        var status = new InfoBar { IsClosable = false, Severity = InfoBarSeverity.Warning };
        var dialog = new ContentDialog
        {
            Title = AppStrings.Shortcut_OpenAgentChatShortcut,
            Content = new StackPanel { Spacing = 8, Children = { recorder, status } },
            PrimaryButtonText = AppStrings.Dialog_Save,
            SecondaryButtonText = AppStrings.AgentSettings_ResetToDefault,
            CloseButtonText = AppStrings.Dialog_Cancel,
            IsPrimaryButtonEnabled = false,
            IsSecondaryButtonEnabled = saved is not null
        };
        dialog.Opened += (_, _) => recorder.Focus(FocusState.Keyboard);
        recorder.PreviewKeyDown += (_, args) =>
        {
            if (args.Key is VirtualKey.Tab or VirtualKey.Escape or VirtualKey.Enter or VirtualKey.Control or VirtualKey.LeftControl
                or VirtualKey.RightControl or VirtualKey.Menu or VirtualKey.LeftMenu or VirtualKey.RightMenu or VirtualKey.Shift
                or VirtualKey.LeftShift or VirtualKey.RightShift or VirtualKey.LeftWindows or VirtualKey.RightWindows)
            {
                return;
            }

            args.Handled = true;
            var shortcut = new AgentChatShortcut((ConsoleKey)args.Key, RegistryKeyboardShortcuts.Modifiers);
            var error = RegistryKeyboardShortcuts.IsWindowsDown || RegistryKeyboardShortcuts.IsAltGraphDown
                ? AppStrings.AgentShortcut_InvalidHint
                : shortcut.ValidationError();
            status.Message = error ?? string.Empty;
            status.IsOpen = error is not null;
            dialog.IsPrimaryButtonEnabled = error is null && shortcut != saved;
            if (error is null)
            {
                candidate = shortcut;
                recorder.Text = shortcut.ToString();
            }
        };

        var result = await dialogs.ShowAsync(dialog);
        if (result == ContentDialogResult.Primary)
        {
            this.ViewModel.AgentChatShortcut = candidate;
        }
        else if (result == ContentDialogResult.Secondary)
        {
            this.ViewModel.AgentChatShortcut = null;
        }
    }

    private StackPanel CreateRegistryAccessSettings(AgentWorkspace workspace, List<Item> items)
    {
        var title = AppStrings.AgentSettings_RegistryAccess;
        string[] policies =
        [
            AppStrings.AgentSettings_AskBeforeExpanding, AppStrings.AgentSettings_StayWithinContext,
            AppStrings.AgentAccess_AllowAllLocalRegistryReads
        ];
        var picker = new ComboBox { ItemsSource = policies };
        items.Add(
            new Item(
                SettingsTarget.RegistryAccess, title, picker,
                $"{AppStrings.SettingsSearch_AccessKeywords} {AppStrings.AgentSettings_RegistryAccessDescription} "
                + AppStrings.AgentSettings_AllRegistryReadsDescription, Options: policies));
        AutomationProperties.SetName(picker, title);
        AutomationProperties.SetAutomationId(picker, "AgentRegistryAccessPolicy");
        var card = new SettingsCard { Header = title, Content = picker };
        AutomationProperties.SetAutomationId(card, "RegistryAccessCard");
        var status = new InfoBar { IsClosable = false, Severity = InfoBarSeverity.Error };
        this._restoreRegistryAccess = () => TrySave(AgentRegistryAccess.AskBeforeExpanding);
        this.Loaded += (_, _) =>
        {
            workspace.RefreshRegistryAccess();
            workspace.RegistryAccessChanged += RegistryAccessChanged;
            ShowChoice();
        };
        this.Unloaded += (_, _) => workspace.RegistryAccessChanged -= RegistryAccessChanged;
        picker.SelectionChanged += (_, _) =>
        {
            if (picker.SelectedIndex >= 0 && (AgentRegistryAccess)picker.SelectedIndex != workspace.RegistryAccess)
            {
                TrySave((AgentRegistryAccess)picker.SelectedIndex);
            }
        };
        return new StackPanel { Spacing = 4, Children = { card, status } };

        bool TrySave(AgentRegistryAccess access)
        {
            try
            {
                workspace.SaveRegistryAccess(access);
                return true;
            }
            catch (Exception ex) when (IsAgentSettingsError(ex))
            {
                picker.SelectedIndex = (int)workspace.RegistryAccess;
                status.Message = ex.Message;
                status.IsOpen = true;
                return false;
            }
        }

        void RegistryAccessChanged(object? sender, EventArgs args)
        {
            ShowChoice();
            if (this.ModifiedOnly)
            {
                this.QueueSearchRefresh();
            }
        }

        void ShowChoice()
        {
            picker.SelectedIndex = (int)workspace.RegistryAccess;
            card.Description = workspace.RegistryAccess == AgentRegistryAccess.AllowAllLocalReads
                ? AppStrings.AgentSettings_AllRegistryReadsDescription
                : AppStrings.AgentSettings_RegistryAccessDescription;
            status.Message = workspace.RegistryAccessError ?? string.Empty;
            status.IsOpen = workspace.RegistryAccessError is not null;
        }
    }

    private static SettingsCard CreateAgentInstructionsSettings(AgentChatStore store, List<Item> items)
    {
        var title = AppStrings.AgentSettings_CustomInstructions;
        var editor = CreateInstructionsEditor("AgentInstructions");
        items.Add(
            new Item(
                SettingsTarget.AgentInstructions, title, editor, AppStrings.SettingsSearch_InstructionsKeywords,
                Description: AppStrings.AgentSettings_InstructionsHint));
        var save = new Button { Content = AppStrings.AgentSettings_SaveInstructions, IsEnabled = false };
        var status = new InfoBar { IsClosable = false };
        AutomationProperties.SetName(editor, title);
        AutomationProperties.SetAutomationId(save, "SaveAgentInstructions");
        var card = new SettingsCard
        {
            Header = title,
            Description = AppStrings.AgentSettings_InstructionsHint,
            ContentAlignment = ContentAlignment.Vertical,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Content = new StackPanel { Spacing = 8, Children = { editor, save, status } }
        };

        AutomationProperties.SetAutomationId(card, "AgentInstructionsCard");
        var saved = string.Empty;
        card.Loaded += (_, _) =>
        {
            if (save.IsEnabled)
            {
                return;
            }

            try
            {
                saved = store.ReadInstructions();
                editor.Text = saved;
                status.IsOpen = false;
            }
            catch (Exception ex) when (IsAgentSettingsError(ex))
            {
                ShowStatus(ex.Message, InfoBarSeverity.Error);
            }
        };
        editor.TextChanged += (_, _) =>
        {
            save.IsEnabled = ReadEditor() != saved;
            if (save.IsEnabled)
            {
                status.IsOpen = false;
            }
        };
        save.Click += (_, _) =>
        {
            var instructions = ReadEditor();
            try
            {
                store.SaveInstructions(instructions);
                saved = instructions;
                save.IsEnabled = false;
                ShowStatus(AppStrings.AgentSettings_InstructionsSaved, InfoBarSeverity.Success);
            }
            catch (Exception ex) when (IsAgentSettingsError(ex))
            {
                ShowStatus(ex.Message, InfoBarSeverity.Error);
            }
        };
        return card;

        string ReadEditor() => ReadInstructionsText(editor) ?? string.Empty;

        void ShowStatus(string message, InfoBarSeverity severity)
        {
            status.Message = message;
            status.Severity = severity;
            status.IsOpen = true;
        }
    }

    private static SettingsExpander CreateAgentSettings(AgentProviderInfo provider, AgentChatStore store, List<Item> items)
    {
        var id = $"AgentSettings{provider.Id}";
        var expander = new SettingsExpander { Header = provider.Name };
        AutomationProperties.SetAutomationId(expander, id);
        var executable = new TextBox
        {
            Header = provider.Id == AgentProvider.Copilot
                ? AppStrings.AgentSettings_CLIExecutablePath
                : AppStrings.AgentSettings_ACPAdapterPath,
            PlaceholderText = AppStrings.AgentSettings_DetectAutomatically,
            MaxLength = 1024
        };
        var model = new TextBox
        {
            Header = AppStrings.AgentSettings_DefaultModelID,
            PlaceholderText = AppStrings.AgentSettings_ProviderDefault,
            MaxLength = 128
        };
        var effort = new TextBox
        {
            Header = AppStrings.AgentSettings_DefaultReasoningEffortID,
            PlaceholderText = AppStrings.AgentSettings_ModelDefault,
            MaxLength = 64
        };
        var instructions = CreateInstructionsEditor(id + "Instructions", header: AppStrings.AgentSettings_AdditionalInstructions);
        var useByok = new CheckBox { Content = AppStrings.AgentSettings_BringYourOwnKeyBYOK };
        var apiUrl = new TextBox
        {
            Header = provider.Id switch
            {
                AgentProvider.Copilot => AppStrings.AgentSettings_OpenAICompatibleAPIBaseURL,
                AgentProvider.Codex => AppStrings.AgentSettings_ResponsesAPIBaseURL,
                _ => AppStrings.AgentSettings_AnthropicAPIBaseURL
            },
            PlaceholderText = provider.DefaultApiBaseUrl,
            MaxLength = 1024
        };
        var isCopilot = provider.Id == AgentProvider.Copilot;
        var apiModel = new TextBox
        {
            Header = AppStrings.AgentSettings_APIModelID,
            MaxLength = 128,
            Visibility = isCopilot ? Visibility.Visible : Visibility.Collapsed
        };
        string[] formats = [AppStrings.AgentSettings_ChatCompletions, AppStrings.AgentSettings_Responses];
        var apiFormat = new ComboBox
        {
            Header = AppStrings.AgentSettings_APIFormat,
            ItemsSource = formats,
            SelectedIndex = 0,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Visibility = apiModel.Visibility
        };
        var password = new PasswordBox
        {
            Header = AppStrings.AgentSettings_ApiKeyLabel, MaxLength = 4096, PasswordRevealMode = PasswordRevealMode.Hidden
        };
        var apiFields = new StackPanel
        {
            Spacing = 8, Visibility = Visibility.Collapsed, Children = { apiUrl, apiFormat, apiModel, password }
        };
        var save = new Button { Content = AppStrings.Dialog_Save, IsEnabled = false };
        var status = new InfoBar { IsClosable = false };
        AgentProviderSettings? saved = null;
        AutomationProperties.SetAutomationId(executable, id + "Path");
        AutomationProperties.SetAutomationId(model, id + "Model");
        AutomationProperties.SetAutomationId(effort, id + "Effort");
        AutomationProperties.SetAutomationId(useByok, id + "Byok");
        AutomationProperties.SetAutomationId(apiUrl, id + "ApiUrl");
        AutomationProperties.SetAutomationId(apiFormat, id + "ApiFormat");
        AutomationProperties.SetAutomationId(apiModel, id + "ApiModel");
        AutomationProperties.SetAutomationId(password, id + "ApiKey");
        AutomationProperties.SetAutomationId(save, id + "Save");
        AutomationProperties.SetAutomationId(status, id + "Status");
        AutomationProperties.SetName(save, string.Format(AppStrings.AgentSettings_SaveSettingsFormat, provider.Name));
        var connection = CreateAgentConnectionTest(provider, id, ReadTestSettings, executable, model, apiModel, apiUrl, password);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { save, connection.Button } };
        var card = new SettingsCard
        {
            ContentAlignment = ContentAlignment.Vertical,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Content = new StackPanel
            {
                Spacing = 8,
                Children =
                {
                    executable,
                    model,
                    effort,
                    instructions,
                    useByok,
                    apiFields,
                    actions,
                    status,
                    connection.Status
                }
            }
        };
        AutomationProperties.SetAutomationId(card, id + "Card");
        expander.Items.Add(card);

        var target = provider.Id switch
        {
            AgentProvider.Copilot => SettingsTarget.Copilot,
            AgentProvider.Codex => SettingsTarget.Codex,
            AgentProvider.Claude => SettingsTarget.Claude,
            _ => throw new ArgumentOutOfRangeException(nameof(provider))
        };
        var keywords = string.Join(
            " ", AppStrings.SettingsSearch_ProviderKeywords, executable.Header, model.Header, effort.Header, instructions.Header,
            useByok.Content, apiUrl.Header, password.Header);
        if (isCopilot)
        {
            keywords += $" {apiFormat.Header} {apiModel.Header}";
        }

        items.Add(new Item(target, provider.Name, executable, keywords, Expander: expander, Options: isCopilot ? formats : null));

        executable.TextChanged += Inputs_Changed;
        model.TextChanged += Inputs_Changed;
        effort.TextChanged += Inputs_Changed;
        instructions.TextChanged += Inputs_Changed;
        apiUrl.TextChanged += Inputs_Changed;
        apiModel.TextChanged += Inputs_Changed;
        apiFormat.SelectionChanged += (_, _) => UpdateEditState();
        password.PasswordChanged += (_, _) => UpdateEditState();
        useByok.Checked += (_, _) => UpdateEditState();
        useByok.Unchecked += (_, _) => UpdateEditState();
        expander.Collapsed += (_, _) => connection.Reset();
        expander.Expanded += (_, _) =>
        {
            if (HasEdits())
            {
                return;
            }

            try
            {
                ShowSettings(store.ReadSettings(provider));
                status.IsOpen = false;
            }
            catch (Exception ex) when (IsAgentSettingsError(ex))
            {
                ShowStatus(ex.Message, InfoBarSeverity.Error);
            }
        };

        save.Click += (_, _) =>
        {
            if (saved is not { } original)
            {
                return;
            }

            var edited = ReadInputs(original);
            if (edited.Executable != original.Executable && edited.Executable is { } path && !provider.IsExecutablePath(path))
            {
                ShowStatus(AppStrings.AgentSettings_ExecutablePathRequired, InfoBarSeverity.Error);
                executable.Focus(FocusState.Programmatic);
                return;
            }

            try
            {
                var key = ReadKey(edited);
                var changeByok = edited.Byok != original.Byok || key is not null;
                if (changeByok && edited.Byok is { } byok)
                {
                    provider.ValidateByok(byok, key is not null || byok.ProtectedKey is not null);
                    edited = PrepareCredentials(original, edited, key);
                }

                ShowSettings(
                    store.UpdateSettings(
                        provider, latest =>
                        {
                            if (changeByok && latest.Byok != original.Byok)
                            {
                                throw new IOException(AppStrings.AgentSettings_ApiSettingsConflict);
                            }

                            return latest with
                            {
                                Executable = edited.Executable != original.Executable ? edited.Executable : latest.Executable,
                                Model = edited.Model != original.Model ? edited.Model : latest.Model,
                                Effort = edited.Effort != original.Effort ? edited.Effort : latest.Effort,
                                Instructions = edited.Instructions != original.Instructions ? edited.Instructions : latest.Instructions,
                                Byok = changeByok ? edited.Byok : latest.Byok
                            };
                        }));
                ShowStatus(AppStrings.Preferences_Saved, InfoBarSeverity.Success);
            }
            catch (Exception ex) when (IsAgentSettingsError(ex))
            {
                ShowStatus(ex.Message, InfoBarSeverity.Error);
            }
        };
        return expander;

        AgentProviderSettings ReadTestSettings()
        {
            var baseline = saved ?? store.ReadSettings(provider);
            var edited = ReadInputs(baseline);
            return PrepareCredentials(baseline, edited, ReadKey(edited));
        }

        string? ReadKey(AgentProviderSettings settings)
        {
            var key = settings.Byok is null ? null : OptionalAgentSetting(password.Password);
            if (key?.Any(char.IsControl) == true)
            {
                throw new ArgumentException(AppStrings.AgentSettings_SingleLineKeyRequired);
            }

            return key;
        }

        AgentProviderSettings PrepareCredentials(AgentProviderSettings original, AgentProviderSettings edited, string? key)
        {
            if (edited.Byok is not { } byok || (byok == original.Byok && key is null))
            {
                return edited;
            }

            if (key is null
                && original.Byok is { ProtectedKey: not null } previous
                && provider.GetApiEndpoint(previous).GetLeftPart(UriPartial.Authority)
                != provider.GetApiEndpoint(byok).GetLeftPart(UriPartial.Authority))
            {
                throw new ArgumentException(AppStrings.AgentSettings_NewHostRequiresKey);
            }

            return edited with
            {
                Byok = byok with
                {
                    Revision = Guid.NewGuid(), ProtectedKey = key is null ? byok.ProtectedKey : AgentApiKeyProtection.Protect(key)
                }
            };
        }

        AgentProviderSettings ReadInputs(AgentProviderSettings baseline) => baseline with
        {
            Executable = OptionalAgentSetting(executable.Text),
            Model = OptionalAgentSetting(model.Text),
            Effort = OptionalAgentSetting(effort.Text),
            Instructions = ReadInstructionsText(instructions),
            Byok = useByok.IsChecked == true
                ? new AgentByokSettings(
                    baseline.Byok?.Revision ?? Guid.Empty, OptionalAgentSetting(apiUrl.Text), OptionalAgentSetting(apiModel.Text),
                    baseline.Byok?.ProtectedKey, apiFormat.SelectedIndex == 1)
                : null
        };

        bool HasEdits() => saved is not null
                           && (ReadInputs(saved) != saved || useByok.IsChecked == true && !string.IsNullOrWhiteSpace(password.Password));

        void Inputs_Changed(object sender, TextChangedEventArgs args) => UpdateEditState();

        void UpdateEditState()
        {
            connection.Reset();
            var useApiModel = provider.Id == AgentProvider.Copilot && useByok.IsChecked == true;
            apiFields.Visibility = useByok.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            model.Visibility = useApiModel ? Visibility.Collapsed : Visibility.Visible;
            card.Description = useApiModel ? AppStrings.AgentSettings_ModelIdHint : AppStrings.AgentSettings_ReuseModelHint;
            save.IsEnabled = HasEdits();
            if (save.IsEnabled)
            {
                status.IsOpen = false;
            }
        }

        void ShowSettings(AgentProviderSettings settings)
        {
            saved = settings;
            executable.Text = settings.Executable ?? string.Empty;
            model.PlaceholderText = settings.LastModelId is { } last
                ? string.Format(AppStrings.AgentSettings_LastUsedModel, last)
                : AppStrings.AgentSettings_ProviderDefault;
            model.Text = settings.Model ?? string.Empty;
            effort.Text = settings.Effort ?? string.Empty;
            instructions.Text = settings.Instructions ?? string.Empty;
            useByok.IsChecked = settings.Byok is not null;
            apiUrl.Text = settings.Byok?.BaseUrl ?? string.Empty;
            apiModel.Text = settings.Byok?.Model ?? string.Empty;
            apiFormat.SelectedIndex = settings.Byok?.UseResponsesApi == true ? 1 : 0;
            password.Password = string.Empty;
            password.PlaceholderText = settings.Byok?.ProtectedKey is not null ? AppStrings.AgentSettings_KeepKeyHint :
                provider.Id == AgentProvider.Claude ? AppStrings.AgentSettings_EnterYourAnthropicAPIKey :
                AppStrings.AgentSettings_OptionalApiKeyHint;
            UpdateEditState();
        }

        void ShowStatus(string message, InfoBarSeverity severity)
        {
            status.Message = message;
            status.Severity = severity;
            status.IsOpen = true;
        }
    }

    private static string? OptionalAgentSetting(string value) => value.Trim() is { Length: > 0 } text ? text : null;

    private static TextBox CreateInstructionsEditor(string id, string? header = null, string? value = null)
    {
        var editor = new TextBox
        {
            Header = header,
            Text = value ?? string.Empty,
            AcceptsReturn = true,
            Height = 96,
            TextWrapping = TextWrapping.Wrap
        };
        AutomationProperties.SetAutomationId(editor, id);
        return editor;
    }

    private static string? ReadInstructionsText(TextBox editor) =>
        string.IsNullOrWhiteSpace(editor.Text) ? null : editor.Text.ReplaceLineEndings("\n");

    private static bool IsAgentSettingsError(Exception error) =>
        error is IOException or UnauthorizedAccessException or JsonException or ArgumentException or Win32Exception;
}
