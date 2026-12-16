#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Toolbox.Extension.FileExplorer.Core;

namespace Toolbox.Extension.FileExplorer.UI;

internal static class FileExplorerDialogs
{
    private static readonly SemaphoreSlim DialogLock = new(1, 1);

    public static async Task<string?> PromptNameAsync(
        FrameworkElement host,
        string title,
        string promptLabel,
        string initialValue,
        string primaryButtonText,
        bool selectNameWithoutExtension = false)
    {
        if (host.XamlRoot is null)
        {
            return null;
        }

        if (!await DialogLock.WaitAsync(0))
        {
            return null;
        }

        try
        {
            var input = new TextBox
            {
                Text = initialValue,
                PlaceholderText = "Enter name...",
                MinWidth = 340
            };

            var content = new StackPanel
            {
                Spacing = 8
            };

            content.Children.Add(new TextBlock
            {
                Text = promptLabel,
                TextWrapping = TextWrapping.Wrap,
                Foreground = UiThemeHelper.GetSecondaryTextBrush(host)
            });
            content.Children.Add(input);

            var dialog = new ContentDialog
            {
                XamlRoot = host.XamlRoot,
                RequestedTheme = host.ActualTheme,
                Title = title,
                Content = content,
                PrimaryButtonText = primaryButtonText,
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Primary
            };

            dialog.Opened += (_, _) =>
            {
                input.Focus(FocusState.Programmatic);
                if (!string.IsNullOrEmpty(initialValue))
                {
                    if (selectNameWithoutExtension)
                    {
                        var extLen = Path.GetExtension(initialValue).Length;
                        var selectLen = extLen > 0 && extLen < initialValue.Length
                            ? initialValue.Length - extLen
                            : initialValue.Length;
                        input.Select(0, selectLen);
                    }
                    else
                    {
                        input.SelectAll();
                    }
                }
            };

            var result = await dialog.ShowAsync();
            if (result != ContentDialogResult.Primary)
            {
                return null;
            }

            var trimmed = input.Text?.Trim();
            return string.IsNullOrWhiteSpace(trimmed) ? null : trimmed;
        }
        finally
        {
            DialogLock.Release();
        }
    }

    public static async Task<bool> ConfirmDeleteAsync(FrameworkElement host, FileEntryItem item)
    {
        if (host.XamlRoot is null)
        {
            return false;
        }

        if (!await DialogLock.WaitAsync(0))
        {
            return false;
        }

        try
        {
            var panel = new StackPanel { Spacing = 8, MaxWidth = 420 };

            panel.Children.Add(new TextBlock
            {
                Text = item.IsDirectory
                    ? $"Are you sure you want to permanently delete the folder \"{item.Name}\" and all of its contents?"
                    : $"Are you sure you want to permanently delete the file \"{item.Name}\"?",
                TextWrapping = TextWrapping.Wrap
            });

            panel.Children.Add(new TextBlock
            {
                Text = item.FullPath,
                TextWrapping = TextWrapping.Wrap,
                FontFamily = UiThemeHelper.MonospaceFont,
                FontSize = 11,
                Foreground = UiThemeHelper.GetSecondaryTextBrush(host)
            });

            var dialog = new ContentDialog
            {
                XamlRoot = host.XamlRoot,
                RequestedTheme = host.ActualTheme,
                Title = item.IsDirectory ? "Delete Folder" : "Delete File",
                Content = panel,
                PrimaryButtonText = "Delete",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Close
            };

            var result = await dialog.ShowAsync();
            return result == ContentDialogResult.Primary;
        }
        finally
        {
            DialogLock.Release();
        }
    }

    public static async Task<bool> ConfirmBulkDeleteAsync(FrameworkElement host, IReadOnlyList<FileEntryItem> items)
    {
        if (host.XamlRoot is null || items.Count == 0)
        {
            return false;
        }

        if (items.Count == 1)
        {
            return await ConfirmDeleteAsync(host, items[0]);
        }

        if (!await DialogLock.WaitAsync(0))
        {
            return false;
        }

        try
        {
            var panel = new StackPanel { Spacing = 8, MaxWidth = 440 };

            var folderCount = items.Count(i => i.IsDirectory);
            var fileCount = items.Count - folderCount;
            panel.Children.Add(new TextBlock
            {
                Text = $"Are you sure you want to permanently delete {items.Count} selected items ({folderCount} folders, {fileCount} files)?",
                TextWrapping = TextWrapping.Wrap
            });

            var previewNames = string.Join("\n", items.Take(8).Select(i => $"• {i.Name}"));
            if (items.Count > 8)
            {
                previewNames += $"\n... and {items.Count - 8} more";
            }

            panel.Children.Add(new TextBlock
            {
                Text = previewNames,
                FontFamily = UiThemeHelper.MonospaceFont,
                FontSize = 11.5,
                Foreground = UiThemeHelper.GetSecondaryTextBrush(host)
            });

            var dialog = new ContentDialog
            {
                XamlRoot = host.XamlRoot,
                RequestedTheme = host.ActualTheme,
                Title = $"Delete {items.Count} Items",
                Content = panel,
                PrimaryButtonText = "Delete All",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Close
            };

            var result = await dialog.ShowAsync();
            return result == ContentDialogResult.Primary;
        }
        finally
        {
            DialogLock.Release();
        }
    }

    public static async Task ShowHashInspectorDialogAsync(
        FrameworkElement host,
        FileOperationsService operations,
        string filePath,
        Action<string, string> onCopyHash)
    {
        if (host.XamlRoot is null || string.IsNullOrWhiteSpace(filePath))
        {
            return;
        }

        if (!await DialogLock.WaitAsync(0))
        {
            return;
        }

        using var cts = new CancellationTokenSource();

        try
        {
            var root = new StackPanel
            {
                Spacing = 10,
                MinWidth = 480,
                MaxWidth = 540
            };

            root.Children.Add(new TextBlock
            {
                Text = Path.GetFileName(filePath),
                FontWeight = FontWeights.SemiBold,
                FontSize = 14
            });

            root.Children.Add(new TextBlock
            {
                Text = filePath,
                FontFamily = UiThemeHelper.MonospaceFont,
                FontSize = 11,
                TextWrapping = TextWrapping.Wrap,
                Foreground = UiThemeHelper.GetSecondaryTextBrush(host)
            });

            var bodyHost = new StackPanel { Spacing = 8 };
            bodyHost.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 10,
                Children =
                {
                    new ProgressRing { IsActive = true, Width = 20, Height = 20 },
                    new TextBlock
                    {
                        Text = "Computing MD5, SHA-1, SHA-256, and SHA-512 checksums...",
                        VerticalAlignment = VerticalAlignment.Center,
                        FontSize = 12
                    }
                }
            });
            root.Children.Add(bodyHost);

            var dialog = new ContentDialog
            {
                XamlRoot = host.XamlRoot,
                RequestedTheme = host.ActualTheme,
                Title = "File Checksum Inspector",
                Content = root,
                CloseButtonText = "Close",
                DefaultButton = ContentDialogButton.Close
            };

            dialog.Opened += async (_, _) =>
            {
                try
                {
                    var result = await operations.ComputeFileHashesAsync(filePath, cts.Token);
                    if (cts.IsCancellationRequested)
                    {
                        return;
                    }

                    bodyHost.Children.Clear();
                    if (!result.Success)
                    {
                        bodyHost.Children.Add(new TextBlock
                        {
                            Text = $"Unable to compute hashes: {result.ErrorMessage}",
                            Foreground = UiThemeHelper.GetErrorBrush(host),
                            TextWrapping = TextWrapping.Wrap
                        });
                        return;
                    }

                    bodyHost.Children.Add(new TextBlock
                    {
                        Text = $"Size: {result.FormattedSize} ({result.SizeBytes:N0} bytes) · Computed in {result.Elapsed.TotalMilliseconds:0.#} ms",
                        FontSize = 11.5,
                        Foreground = UiThemeHelper.GetSecondaryTextBrush(host)
                    });

                    AddHashRow(host, bodyHost, "MD5", result.Md5, onCopyHash);
                    AddHashRow(host, bodyHost, "SHA-1", result.Sha1, onCopyHash);
                    AddHashRow(host, bodyHost, "SHA-256", result.Sha256, onCopyHash);
                    AddHashRow(host, bodyHost, "SHA-512", result.Sha512, onCopyHash);

                    var verifyBox = new TextBox
                    {
                        PlaceholderText = "Paste an expected hash to verify...",
                        FontFamily = UiThemeHelper.MonospaceFont,
                        FontSize = 11.5,
                        Margin = new Thickness(0, 6, 0, 0)
                    };
                    var verifyStatus = new TextBlock
                    {
                        FontSize = 12,
                        FontWeight = FontWeights.SemiBold,
                        Visibility = Visibility.Collapsed
                    };

                    verifyBox.TextChanged += (_, _) =>
                    {
                        var expected = verifyBox.Text?.Trim();
                        if (string.IsNullOrWhiteSpace(expected))
                        {
                            verifyStatus.Visibility = Visibility.Collapsed;
                            return;
                        }

                        verifyStatus.Visibility = Visibility.Visible;
                        string? matchedAlg = null;
                        if (string.Equals(expected, result.Md5, StringComparison.OrdinalIgnoreCase)) matchedAlg = "MD5";
                        else if (string.Equals(expected, result.Sha1, StringComparison.OrdinalIgnoreCase)) matchedAlg = "SHA-1";
                        else if (string.Equals(expected, result.Sha256, StringComparison.OrdinalIgnoreCase)) matchedAlg = "SHA-256";
                        else if (string.Equals(expected, result.Sha512, StringComparison.OrdinalIgnoreCase)) matchedAlg = "SHA-512";

                        if (matchedAlg is not null)
                        {
                            verifyStatus.Text = $"✓ Verified — exact {matchedAlg} match!";
                            verifyStatus.Foreground = UiThemeHelper.GetSuccessBrush(host);
                        }
                        else
                        {
                            verifyStatus.Text = "✗ Mismatch — does not match MD5, SHA-1, SHA-256, or SHA-512.";
                            verifyStatus.Foreground = UiThemeHelper.GetErrorBrush(host);
                        }
                    };

                    bodyHost.Children.Add(verifyBox);
                    bodyHost.Children.Add(verifyStatus);
                }
                catch (OperationCanceledException)
                {
                    // Dialog closed before hashing finished.
                }
                catch (Exception ex)
                {
                    bodyHost.Children.Clear();
                    bodyHost.Children.Add(new TextBlock
                    {
                        Text = ex.Message,
                        Foreground = UiThemeHelper.GetErrorBrush(host),
                        TextWrapping = TextWrapping.Wrap
                    });
                }
            };

            dialog.Closed += (_, _) => cts.Cancel();
            await dialog.ShowAsync();
        }
        finally
        {
            DialogLock.Release();
        }
    }

    private static void AddHashRow(
        FrameworkElement host,
        StackPanel container,
        string algorithm,
        string hash,
        Action<string, string> onCopyHash)
    {
        var row = new Grid { ColumnSpacing = 8 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(66) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var label = new TextBlock
        {
            Text = algorithm,
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = UiThemeHelper.GetSecondaryTextBrush(host)
        };
        Grid.SetColumn(label, 0);
        row.Children.Add(label);

        var hashBox = new TextBox
        {
            Text = hash,
            IsReadOnly = true,
            FontFamily = UiThemeHelper.MonospaceFont,
            FontSize = 11
        };
        Grid.SetColumn(hashBox, 1);
        row.Children.Add(hashBox);

        var copyBtn = UiThemeHelper.CreateIconButton("\uE8C8", $"Copy {algorithm}", 13);
        copyBtn.Click += (_, _) => onCopyHash(algorithm, hash);
        Grid.SetColumn(copyBtn, 2);
        row.Children.Add(copyBtn);

        container.Children.Add(row);
    }
}
