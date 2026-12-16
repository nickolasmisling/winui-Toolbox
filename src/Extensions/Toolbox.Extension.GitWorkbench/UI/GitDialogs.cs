using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Toolbox.Extension.GitWorkbench.Core;

namespace Toolbox.Extension.GitWorkbench.UI;

/// <summary>
/// Pure-C# WinUI 3 ContentDialogs for Create Branch, Stash Push, Discard File confirmation,
/// and Drop Stash confirmation.
/// </summary>
internal static class GitDialogs
{
    public static async Task<(string BranchName, bool Checkout)?> ShowCreateBranchDialogAsync(
        FrameworkElement host,
        string currentBranch)
    {
        if (host.XamlRoot is null)
        {
            return null;
        }

        var panel = new StackPanel { Spacing = 10, MinWidth = 380 };

        panel.Children.Add(new TextBlock
        {
            Text = $"Create a new branch starting from '{currentBranch}':",
            FontSize = 12.5,
            TextWrapping = TextWrapping.Wrap,
            Foreground = GitThemeHelper.SecondaryText(host)
        });

        var branchBox = new TextBox
        {
            Header = "Branch Name",
            PlaceholderText = "e.g. feature/my-change"
        };
        panel.Children.Add(branchBox);

        var checkoutCheck = new CheckBox
        {
            Content = "Switch to new branch immediately (git checkout -b)",
            IsChecked = true
        };
        panel.Children.Add(checkoutCheck);

        var validationText = new TextBlock
        {
            FontSize = 11.5,
            Foreground = GitThemeHelper.ErrorBrush(host),
            Visibility = Visibility.Collapsed,
            TextWrapping = TextWrapping.Wrap
        };
        panel.Children.Add(validationText);

        var dialog = new ContentDialog
        {
            Title = "Create Git Branch",
            Content = panel,
            PrimaryButtonText = "Create Branch",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            IsPrimaryButtonEnabled = false,
            XamlRoot = host.XamlRoot
        };

        branchBox.TextChanged += (_, _) =>
        {
            string val = branchBox.Text?.Trim() ?? string.Empty;
            if (string.IsNullOrEmpty(val))
            {
                dialog.IsPrimaryButtonEnabled = false;
                validationText.Visibility = Visibility.Collapsed;
            }
            else if (val.Any(char.IsWhiteSpace) || val.Contains("..", StringComparison.Ordinal) || val.StartsWith('-'))
            {
                dialog.IsPrimaryButtonEnabled = false;
                validationText.Text = "Branch name cannot contain spaces, '..', or begin with '-'.";
                validationText.Visibility = Visibility.Visible;
            }
            else
            {
                dialog.IsPrimaryButtonEnabled = true;
                validationText.Visibility = Visibility.Collapsed;
            }
        };

        ContentDialogResult res = await dialog.ShowAsync();
        if (res != ContentDialogResult.Primary)
        {
            return null;
        }

        return (branchBox.Text.Trim(), checkoutCheck.IsChecked == true);
    }

    public static async Task<(string? Message, bool IncludeUntracked)?> ShowStashPushDialogAsync(FrameworkElement host)
    {
        if (host.XamlRoot is null)
        {
            return null;
        }

        var panel = new StackPanel { Spacing = 10, MinWidth = 380 };

        panel.Children.Add(new TextBlock
        {
            Text = "Save your current working tree and staged changes to a Git stash entry:",
            FontSize = 12.5,
            TextWrapping = TextWrapping.Wrap,
            Foreground = GitThemeHelper.SecondaryText(host)
        });

        var msgBox = new TextBox
        {
            Header = "Stash Message (optional)",
            PlaceholderText = "e.g. WIP: refactor diff viewer"
        };
        panel.Children.Add(msgBox);

        var includeUntrackedCheck = new CheckBox
        {
            Content = "Include untracked files (-u)",
            IsChecked = true
        };
        panel.Children.Add(includeUntrackedCheck);

        var dialog = new ContentDialog
        {
            Title = "Stash Working Changes",
            Content = panel,
            PrimaryButtonText = "Stash Changes",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = host.XamlRoot
        };

        ContentDialogResult res = await dialog.ShowAsync();
        if (res != ContentDialogResult.Primary)
        {
            return null;
        }

        string? msg = string.IsNullOrWhiteSpace(msgBox.Text) ? null : msgBox.Text.Trim();
        return (msg, includeUntrackedCheck.IsChecked == true);
    }

    public static async Task<bool> ShowConfirmDiscardDialogAsync(FrameworkElement host, GitFileChange file)
    {
        if (host.XamlRoot is null)
        {
            return false;
        }

        string warning = file.IsUntracked
            ? $"This will permanently DELETE the untracked file:\n\n{file.Path}\n\nThis cannot be undone."
            : $"This will discard all unstaged working tree modifications in:\n\n{file.Path}\n\nUncommitted edits in this file will be lost.";

        var dialog = new ContentDialog
        {
            Title = file.IsUntracked ? "Delete Untracked File?" : "Discard Working Changes?",
            Content = new TextBlock
            {
                Text = warning,
                TextWrapping = TextWrapping.Wrap,
                FontSize = 13,
                MaxWidth = 420
            },
            PrimaryButtonText = file.IsUntracked ? "Delete File" : "Discard Changes",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = host.XamlRoot
        };

        ContentDialogResult res = await dialog.ShowAsync();
        return res == ContentDialogResult.Primary;
    }

    public static async Task<bool> ShowConfirmDropStashDialogAsync(FrameworkElement host, GitStashEntry stash)
    {
        if (host.XamlRoot is null)
        {
            return false;
        }

        var dialog = new ContentDialog
        {
            Title = "Drop Git Stash?",
            Content = new TextBlock
            {
                Text = $"Permanently drop {stash.Ref}?\n\n{stash.Message}",
                TextWrapping = TextWrapping.Wrap,
                FontSize = 13,
                MaxWidth = 420
            },
            PrimaryButtonText = "Drop Stash",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = host.XamlRoot
        };

        ContentDialogResult res = await dialog.ShowAsync();
        return res == ContentDialogResult.Primary;
    }
}
