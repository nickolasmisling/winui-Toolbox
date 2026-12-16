using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Toolbox.App.Services;

namespace Toolbox.App.Views;

internal static class ExtensionScaffoldDialog
{
    private static readonly (string Label, string Glyph, string Code)[] GlyphPresets =
    [
        ("Extension Puzzle", "\uE74C", @"\uE74C"),
        ("Wrench / Tool", "\uE90F", @"\uE90F"),
        ("Code Brackets", "\uE943", @"\uE943"),
        ("Globe / API", "\uE774", @"\uE774"),
        ("Terminal Prompt", "\uE756", @"\uE756"),
        ("Folder / Files", "\uE8B7", @"\uE8B7"),
        ("Analytics Chart", "\uE9D9", @"\uE9D9"),
        ("Quick Notes", "\uE8F1", @"\uE8F1")
    ];

    public static async Task ShowAsync(
        XamlRoot xamlRoot,
        ElementTheme theme,
        ExtensionScaffoldService scaffoldService,
        Action onReloadExtensions,
        Action<string, string, Toolbox.Contracts.NotificationLevel> notify)
    {
        var nameBox = new TextBox
        {
            Header = "Extension Name",
            PlaceholderText = "e.g. SQL Scratchpad"
        };

        var idBox = new TextBox
        {
            Header = "Extension ID",
            PlaceholderText = "e.g. toolbox.sql-scratchpad"
        };

        var idManuallyEdited = false;
        nameBox.TextChanged += (_, _) =>
        {
            if (!idManuallyEdited)
            {
                var slug = ExtensionScaffoldService.ToSlug(nameBox.Text);
                idBox.Text = string.IsNullOrWhiteSpace(nameBox.Text) ? string.Empty : $"toolbox.{slug}";
            }
        };
        idBox.GotFocus += (_, _) => idManuallyEdited = true;

        var authorBox = new TextBox
        {
            Header = "Author",
            Text = Environment.UserName
        };

        var descBox = new TextBox
        {
            Header = "Description",
            PlaceholderText = "Short description shown in Extensions Manager and Welcome tab"
        };

        var glyphCombo = new ComboBox
        {
            Header = "Activity Bar Icon Glyph",
            HorizontalAlignment = HorizontalAlignment.Stretch,
            SelectedIndex = 0
        };
        foreach (var (label, glyph, code) in GlyphPresets)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            sp.Children.Add(new FontIcon { FontFamily = ThemeHelper.IconFont, Glyph = glyph, FontSize = 14 });
            sp.Children.Add(new TextBlock { Text = $"{label} ({code})", VerticalAlignment = VerticalAlignment.Center });
            glyphCombo.Items.Add(sp);
        }

        var targetFolderBox = new TextBox
        {
            Header = "Target Parent Folder",
            Text = ExtensionScaffoldService.DefaultExtensionsSourceFolder
        };

        var buildAndHotLoadCheck = new CheckBox
        {
            Content = "Build (dotnet build -p:Platform=x64) & hot-load immediately into live Workbench",
            IsChecked = true
        };

        var statusBar = new InfoBar
        {
            IsOpen = false,
            IsClosable = false
        };

        var formStack = new StackPanel
        {
            Spacing = 10,
            MinWidth = 460
        };
        formStack.Children.Add(new TextBlock
        {
            Text = "Generates a complete pure-C# WinUI 3 extension project (.csproj, extension.json, IToolboxExtension, Sidebar & Tab views) ready to compile and drop in.",
            FontSize = 12,
            Opacity = 0.8,
            TextWrapping = TextWrapping.Wrap
        });
        formStack.Children.Add(nameBox);
        formStack.Children.Add(idBox);
        formStack.Children.Add(authorBox);
        formStack.Children.Add(descBox);
        formStack.Children.Add(glyphCombo);
        formStack.Children.Add(targetFolderBox);
        formStack.Children.Add(buildAndHotLoadCheck);
        formStack.Children.Add(statusBar);

        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            RequestedTheme = theme,
            Title = "Create New Extension Wizard",
            PrimaryButtonText = "Create Extension",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            Content = new ScrollViewer
            {
                Content = formStack,
                MaxHeight = 520,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto
            }
        };

        dialog.PrimaryButtonClick += async (sender, args) =>
        {
            var deferral = args.GetDeferral();
            try
            {
                var idx = Math.Clamp(glyphCombo.SelectedIndex, 0, GlyphPresets.Length - 1);
                var req = new ExtensionScaffoldRequest(
                    Name: nameBox.Text.Trim(),
                    Id: idBox.Text.Trim(),
                    Author: authorBox.Text.Trim(),
                    Description: descBox.Text.Trim(),
                    IconGlyph: GlyphPresets[idx].Code,
                    TargetParentFolder: targetFolderBox.Text.Trim());

                var scaffoldResult = scaffoldService.Scaffold(req);
                if (!scaffoldResult.Success)
                {
                    statusBar.Severity = InfoBarSeverity.Error;
                    statusBar.Title = "Validation Error";
                    statusBar.Message = scaffoldResult.ErrorMessage ?? "Could not scaffold extension.";
                    statusBar.IsOpen = true;
                    args.Cancel = true;
                    return;
                }

                if (buildAndHotLoadCheck.IsChecked == true)
                {
                    sender.IsPrimaryButtonEnabled = false;
                    statusBar.Severity = InfoBarSeverity.Informational;
                    statusBar.Title = "Building extension...";
                    statusBar.Message = $"Compiling {Path.GetFileName(scaffoldResult.ProjectFilePath)}...";
                    statusBar.IsOpen = true;

                    var buildResult = await scaffoldService.BuildExtensionAsync(scaffoldResult.ProjectFilePath);
                    if (!buildResult.Success)
                    {
                        sender.IsPrimaryButtonEnabled = true;
                        statusBar.Severity = InfoBarSeverity.Error;
                        statusBar.Title = $"Scaffolded, but dotnet build failed (exit {buildResult.ExitCode})";
                        statusBar.Message = buildResult.Output.Length > 320
                            ? buildResult.Output[^320..]
                            : buildResult.Output;
                        statusBar.IsOpen = true;
                        args.Cancel = true;
                        return;
                    }

                    onReloadExtensions();
                    notify(
                        "Extension Created & Hot-Loaded",
                        $"'{req.Name}' was scaffolded, built, and loaded live into WinUI Toolbox!",
                        Toolbox.Contracts.NotificationLevel.Success);
                }
                else
                {
                    notify(
                        "Extension Scaffolded",
                        $"Created project at {scaffoldResult.ProjectDirectory}",
                        Toolbox.Contracts.NotificationLevel.Success);
                }
            }
            catch (Exception ex)
            {
                sender.IsPrimaryButtonEnabled = true;
                statusBar.Severity = InfoBarSeverity.Error;
                statusBar.Title = "Error";
                statusBar.Message = ex.Message;
                statusBar.IsOpen = true;
                args.Cancel = true;
            }
            finally
            {
                deferral.Complete();
            }
        };

        await dialog.ShowAsync();
    }
}
