// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using JPSoftworks.Regedit.Infrastructure;
using JPSoftworks.Regedit.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace JPSoftworks.Regedit.Views.Pages;

public sealed partial class SettingsPage
{
    private static (Button Button, InfoBar Status, Action Reset) CreateAgentConnectionTest(
        AgentProviderInfo provider,
        string id,
        Func<AgentProviderSettings> readSettings,
        TextBox executable,
        TextBox model,
        TextBox? apiModel = null,
        TextBox? apiEndpoint = null,
        PasswordBox? apiKey = null)
    {
        var test = new Button { Content = AppStrings.AgentTest_TestConnection };
        var status = new InfoBar { IsClosable = false };
        AutomationProperties.SetAutomationId(test, id + "TestConnection");
        AutomationProperties.SetName(test, string.Format(AppStrings.AgentTest_TestConnectionToFormat, provider.Name));
        AutomationProperties.SetAutomationId(status, id + "ConnectionResult");
        ToolTipService.SetToolTip(test, AppStrings.AgentTest_PromptDescription);
        CancellationTokenSource? active = null;
        test.Unloaded += (_, _) => Reset();
        test.Click += async (_, _) =>
        {
            if (active is not null)
            {
                return;
            }

            using var request = new CancellationTokenSource();
            active = request;
            test.IsEnabled = false;
            Show(AppStrings.AgentTest_TestingConnectionEllipsis, AppStrings.AgentTest_CredentialsInProgress, InfoBarSeverity.Informational);
            try
            {
                var settings = readSettings();
                var result = await Task.Run(
                    () => RegistryAgentSession.TestConnectionAsync(provider, settings, request.Token), request.Token);
                if (!request.IsCancellationRequested)
                {
                    ShowResult(result, settings.Byok is not null);
                }
            }
            catch (OperationCanceledException) when (request.IsCancellationRequested)
            {
            }
            catch (Exception ex) when (IsAgentSettingsError(ex) || ex is InvalidOperationException)
            {
                if (!request.IsCancellationRequested)
                {
                    Show(AppStrings.AgentTest_CheckAgentSettings, ex.Message, InfoBarSeverity.Error);
                }
            }
            finally
            {
                active = null;
                test.IsEnabled = true;
            }
        };
        return (test, status, Reset);

        void Reset()
        {
            active?.Cancel();
            status.IsOpen = false;
            status.ActionButton = null;
        }

        void Show(string title, string message, InfoBarSeverity severity, Button? action = null)
        {
            status.Title = title;
            status.Message = message;
            status.Severity = severity;
            status.ActionButton = action;
            status.IsOpen = true;
        }

        void ShowResult(AgentConnectionResult result, bool byok)
        {
            var message = result.Message;
            var modelField = byok && provider.Id == AgentProvider.Copilot ? apiModel ?? model : model;
            var login = provider.Id switch
            {
                AgentProvider.Copilot => "copilot login",
                AgentProvider.Codex => "codex login",
                AgentProvider.Claude => "claude auth login",
                _ => null
            };
            Button? action = result.Issue switch
            {
                AgentConnectionIssue.Executable => FocusField(AppStrings.AgentSettings_EditExecutablePath, executable),
                AgentConnectionIssue.Authentication when byok && apiKey is not null => FocusField(
                    AppStrings.AgentSettings_EditAPIKey, apiKey),
                AgentConnectionIssue.Authentication when login is not null => ActionButton(
                    AppStrings.AgentSetup_CopySignInCommand, () => ClipboardText.Set(login)),
                AgentConnectionIssue.ApiEndpoint or AgentConnectionIssue.Reply when byok && apiEndpoint is not null => FocusField(
                    AppStrings.AgentSettings_EditAPIEndpoint, apiEndpoint),
                AgentConnectionIssue.Model when result.Choices is { Length: > 0 } choices => ChooseModel(choices, modelField),
                AgentConnectionIssue.Model => FocusField(AppStrings.AgentSettings_EditModelID, modelField),
                _ => null
            };
            if (result.Issue == AgentConnectionIssue.Authentication && !byok && login is not null)
            {
                message = string.Format(AppStrings.AgentTest_RunCommandHint, login);
            }

            Show(
                result.Title, message, result.Issue == AgentConnectionIssue.None ? InfoBarSeverity.Success : InfoBarSeverity.Error, action);
        }

        Button ChooseModel(AgentChoice[] choices, TextBox field)
        {
            var menu = new MenuFlyout();
            foreach (var choice in choices)
            {
                var item = new MenuFlyoutItem { Text = choice.Name == choice.Id ? choice.Id : $"{choice.Name} · {choice.Id}" };
                item.Click += (_, _) => field.DispatcherQueue.TryEnqueue(() =>
                {
                    field.Text = choice.Id;
                    field.Focus(FocusState.Programmatic);
                    field.StartBringIntoView();
                });
                menu.Items.Add(item);
            }

            return new DropDownButton { Content = AppStrings.AgentTest_ChooseModel, Flyout = menu };
        }

        Button FocusField(string label, Control target) => ActionButton(
            label, () =>
            {
                target.Focus(FocusState.Programmatic);
                target.StartBringIntoView();
            });

        static Button ActionButton(string label, Action click)
        {
            var button = new Button { Content = label };
            button.Click += (_, _) => click();
            return button;
        }
    }
}
