using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Toolbox.Extension.ApiClient.Core;

namespace Toolbox.Extension.ApiClient.UI;

/// <summary>
/// Pure-C# WinUI 3 ContentDialogs for Import cURL, Save to Collection, and Manage Environments.
/// </summary>
internal static class ApiDialogs
{
    public static async Task<HttpRequestDefinition?> ShowImportCurlDialogAsync(FrameworkElement host)
    {
        if (host.XamlRoot is null)
        {
            return null;
        }

        var container = new StackPanel { Spacing = 10, MinWidth = 520 };

        container.Children.Add(new TextBlock
        {
            Text = "Paste a cURL command (supports -X, -H, -d/--data-raw, -u, -A, multi-line \\ continuations):",
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12.5,
            Foreground = ApiThemeHelper.SecondaryText(host)
        });

        var inputBox = new TextBox
        {
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            FontFamily = ApiThemeHelper.MonospaceFont,
            FontSize = 12.5,
            Height = 160,
            PlaceholderText = "curl -X POST 'https://httpbin.org/post' \\\n  -H 'Content-Type: application/json' \\\n  -H 'Authorization: Bearer my-token' \\\n  -d '{\"hello\": \"winui\"}'"
        };
        ScrollViewer.SetVerticalScrollBarVisibility(inputBox, ScrollBarVisibility.Auto);
        container.Children.Add(inputBox);

        var previewBorder = new Border
        {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 8, 10, 8),
            Background = ApiThemeHelper.SubtleSurface(host),
            BorderBrush = ApiThemeHelper.CardBorder(host),
            BorderThickness = new Thickness(1)
        };
        var previewText = new TextBlock
        {
            Text = "Paste a cURL command above to preview the parsed request.",
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Foreground = ApiThemeHelper.SecondaryText(host)
        };
        previewBorder.Child = previewText;
        container.Children.Add(previewBorder);

        var sampleBtn = ApiThemeHelper.MakeIconTextButton("\uE8A5", "Insert Sample cURL", accent: false);
        sampleBtn.HorizontalAlignment = HorizontalAlignment.Left;
        sampleBtn.Click += (_, _) =>
        {
            inputBox.Text =
                "curl -X POST 'https://httpbin.org/post?source=curl-import' \\\n" +
                "  -H 'Content-Type: application/json' \\\n" +
                "  -H 'Authorization: Bearer {{apiToken}}' \\\n" +
                "  -d '{\"tool\":\"WinUI Toolbox API Studio\",\"active\":true}'";
        };
        container.Children.Add(sampleBtn);

        var dialog = new ContentDialog
        {
            Title = "Import cURL Command",
            Content = container,
            PrimaryButtonText = "Import Request",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            IsPrimaryButtonEnabled = false,
            XamlRoot = host.XamlRoot
        };

        HttpRequestDefinition? parsedRequest = null;

        void UpdatePreview()
        {
            string raw = inputBox.Text ?? string.Empty;
            if (string.IsNullOrWhiteSpace(raw))
            {
                parsedRequest = null;
                dialog.IsPrimaryButtonEnabled = false;
                previewText.Text = "Paste a cURL command above to preview the parsed request.";
                previewText.Foreground = ApiThemeHelper.SecondaryText(host);
                return;
            }

            if (CurlConverter.TryParse(raw, out HttpRequestDefinition? parsed, out string? error) && parsed is not null)
            {
                parsedRequest = parsed;
                dialog.IsPrimaryButtonEnabled = true;
                string bodyNote = parsed.BodyMode == HttpBodyMode.None ? "No body" : $"{parsed.BodyMode} body";
                string authNote = parsed.AuthType == ApiAuthType.None ? "No auth" : $"{parsed.AuthType} auth";
                previewText.Text = $"✓ {parsed.Method} {parsed.Url}\n{parsed.Headers.Count} header(s) • {parsed.QueryParams.Count} param(s) • {bodyNote} • {authNote}";
                previewText.Foreground = ApiThemeHelper.SuccessBrush(host);
            }
            else
            {
                parsedRequest = null;
                dialog.IsPrimaryButtonEnabled = false;
                previewText.Text = $"✗ {error ?? "Could not parse cURL command."}";
                previewText.Foreground = ApiThemeHelper.ErrorBrush(host);
            }
        }

        inputBox.TextChanged += (_, _) => UpdatePreview();

        ContentDialogResult result = await dialog.ShowAsync();
        return result == ContentDialogResult.Primary ? parsedRequest : null;
    }

    public static async Task<(string CollectionName, string RequestName)?> ShowSaveToCollectionDialogAsync(
        FrameworkElement host,
        IReadOnlyList<ApiCollection> existingCollections,
        string initialRequestName)
    {
        if (host.XamlRoot is null)
        {
            return null;
        }

        var container = new StackPanel { Spacing = 10, MinWidth = 400 };

        var nameBox = new TextBox
        {
            Header = "Request Name",
            Text = string.IsNullOrWhiteSpace(initialRequestName) ? "New Request" : initialRequestName,
            PlaceholderText = "e.g. Get User Profile"
        };
        container.Children.Add(nameBox);

        var collectionCombo = new ComboBox
        {
            Header = "Collection",
            IsEditable = true,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            PlaceholderText = "Select or type a new collection name"
        };

        foreach (ApiCollection col in existingCollections)
        {
            collectionCombo.Items.Add(col.Name);
        }

        if (existingCollections.Count > 0)
        {
            collectionCombo.SelectedIndex = 0;
        }
        else
        {
            collectionCombo.Text = "Saved Requests";
        }

        container.Children.Add(collectionCombo);

        var dialog = new ContentDialog
        {
            Title = "Save Request to Collection",
            Content = container,
            PrimaryButtonText = "Save",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = host.XamlRoot
        };

        ContentDialogResult result = await dialog.ShowAsync();
        if (result != ContentDialogResult.Primary)
        {
            return null;
        }

        string chosenCol = !string.IsNullOrWhiteSpace(collectionCombo.Text)
            ? collectionCombo.Text.Trim()
            : collectionCombo.SelectedItem as string ?? "Saved Requests";

        string chosenName = !string.IsNullOrWhiteSpace(nameBox.Text)
            ? nameBox.Text.Trim()
            : "Untitled Request";

        return (chosenCol, chosenName);
    }

    public static async Task<bool> ShowManageEnvironmentsDialogAsync(FrameworkElement host, ApiStateStore store)
    {
        if (host.XamlRoot is null)
        {
            return false;
        }

        List<ApiEnvironment> workingEnvs = store.Environments.Select(e => e.Clone()).ToList();
        if (workingEnvs.Count == 0)
        {
            workingEnvs = ApiPresets.CreateDefaultEnvironments();
        }

        int currentIndex = Math.Max(0, workingEnvs.FindIndex(e =>
            string.Equals(e.Id, store.ActiveEnvironment.Id, StringComparison.OrdinalIgnoreCase)));

        var root = new StackPanel { Spacing = 10, MinWidth = 540 };

        // Top toolbar: Environment selector + Add + Delete
        var envBar = new Grid { ColumnSpacing = 8 };
        envBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        envBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        envBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var envCombo = new ComboBox
        {
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        Grid.SetColumn(envCombo, 0);
        envBar.Children.Add(envCombo);

        Button addEnvBtn = ApiThemeHelper.MakeIconTextButton("\uE710", "New Env", accent: false, tooltip: "Create a new environment");
        Grid.SetColumn(addEnvBtn, 1);
        envBar.Children.Add(addEnvBtn);

        Button deleteEnvBtn = ApiThemeHelper.MakeIconButton("\uE74D", "Delete selected environment");
        Grid.SetColumn(deleteEnvBtn, 2);
        envBar.Children.Add(deleteEnvBtn);

        root.Children.Add(envBar);

        var envNameBox = new TextBox
        {
            Header = "Environment Name",
            PlaceholderText = "e.g. Production"
        };
        root.Children.Add(envNameBox);

        var varsEditor = new KeyValueEditorControl(
            keyHeader: "VARIABLE NAME",
            valueHeader: "VALUE",
            keyPlaceholder: "e.g. baseUrl",
            valuePlaceholder: "e.g. https://api.example.com",
            emptyHintText: "Add environment variables and reference them with {{variableName}}.");
        varsEditor.Height = 250;

        var varsBorder = new Border
        {
            CornerRadius = new CornerRadius(6),
            BorderBrush = ApiThemeHelper.CardBorder(host),
            BorderThickness = new Thickness(1),
            Child = varsEditor
        };
        root.Children.Add(varsBorder);

        var tipText = new TextBlock
        {
            Text = "Tip: Built-in dynamic variables {{$guid}}, {{$timestamp}}, and {{$isoTimestamp}} work in every environment.",
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap,
            Foreground = ApiThemeHelper.SecondaryText(host)
        };
        root.Children.Add(tipText);

        bool suppressSync = false;

        void CommitCurrentToWorking()
        {
            if (currentIndex < 0 || currentIndex >= workingEnvs.Count)
            {
                return;
            }

            ApiEnvironment env = workingEnvs[currentIndex];
            string trimmedName = envNameBox.Text?.Trim() ?? string.Empty;
            if (!string.IsNullOrEmpty(trimmedName))
            {
                env.Name = trimmedName;
            }

            var updatedVars = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (KeyValueEntry entry in varsEditor.GetEntries())
            {
                if (entry.Enabled && !string.IsNullOrWhiteSpace(entry.Key))
                {
                    updatedVars[entry.Key.Trim()] = entry.Value ?? string.Empty;
                }
            }

            env.Variables = updatedVars;
        }

        void RefreshComboItems(int selectIdx)
        {
            suppressSync = true;
            try
            {
                envCombo.Items.Clear();
                foreach (ApiEnvironment env in workingEnvs)
                {
                    envCombo.Items.Add(env.Name);
                }

                currentIndex = Math.Clamp(selectIdx, 0, workingEnvs.Count - 1);
                envCombo.SelectedIndex = currentIndex;
                deleteEnvBtn.IsEnabled = workingEnvs.Count > 1;
            }
            finally
            {
                suppressSync = false;
            }
        }

        void LoadSelectedIntoEditor()
        {
            if (currentIndex < 0 || currentIndex >= workingEnvs.Count)
            {
                return;
            }

            suppressSync = true;
            try
            {
                ApiEnvironment env = workingEnvs[currentIndex];
                envNameBox.Text = env.Name;
                varsEditor.SetEntries(env.Variables.Select(kv => new KeyValueEntry(kv.Key, kv.Value, enabled: true)));
            }
            finally
            {
                suppressSync = false;
            }
        }

        RefreshComboItems(currentIndex);
        LoadSelectedIntoEditor();

        envCombo.SelectionChanged += (_, _) =>
        {
            if (suppressSync || envCombo.SelectedIndex < 0)
            {
                return;
            }

            CommitCurrentToWorking();
            currentIndex = envCombo.SelectedIndex;
            LoadSelectedIntoEditor();
        };

        envNameBox.TextChanged += (_, _) =>
        {
            if (suppressSync || currentIndex < 0 || currentIndex >= workingEnvs.Count)
            {
                return;
            }

            string newName = envNameBox.Text?.Trim() ?? string.Empty;
            if (!string.IsNullOrEmpty(newName))
            {
                workingEnvs[currentIndex].Name = newName;
                suppressSync = true;
                try
                {
                    envCombo.Items[currentIndex] = newName;
                    envCombo.SelectedIndex = currentIndex;
                }
                finally
                {
                    suppressSync = false;
                }
            }
        };

        addEnvBtn.Click += (_, _) =>
        {
            CommitCurrentToWorking();
            var newEnv = new ApiEnvironment
            {
                Name = $"Custom {workingEnvs.Count + 1}",
                Variables = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["baseUrl"] = "https://api.example.com"
                }
            };
            workingEnvs.Add(newEnv);
            RefreshComboItems(workingEnvs.Count - 1);
            LoadSelectedIntoEditor();
            envNameBox.Focus(FocusState.Programmatic);
        };

        deleteEnvBtn.Click += (_, _) =>
        {
            if (workingEnvs.Count <= 1)
            {
                return;
            }

            workingEnvs.RemoveAt(currentIndex);
            RefreshComboItems(Math.Max(0, currentIndex - 1));
            LoadSelectedIntoEditor();
        };

        var dialog = new ContentDialog
        {
            Title = "Manage Environments & Variables",
            Content = root,
            PrimaryButtonText = "Save Changes",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = host.XamlRoot
        };

        ContentDialogResult result = await dialog.ShowAsync();
        if (result != ContentDialogResult.Primary)
        {
            return false;
        }

        CommitCurrentToWorking();
        string selectedId = workingEnvs[Math.Clamp(currentIndex, 0, workingEnvs.Count - 1)].Id;
        store.SaveEnvironments(workingEnvs, selectedId);
        return true;
    }
}
