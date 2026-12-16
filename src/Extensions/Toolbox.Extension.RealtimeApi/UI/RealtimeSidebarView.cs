using System;
using System.Collections.Generic;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Toolbox.Extension.RealtimeApi.Core;

namespace Toolbox.Extension.RealtimeApi.UI;

/// <summary>
/// Pure-C# WinUI 3 Sidebar view for Realtime &amp; GraphQL Studio:
/// Mode launchers (WebSocket, SSE, GraphQL), built-in presets, and saved endpoints.
/// </summary>
public sealed class RealtimeSidebarView : UserControl
{
    private readonly Action<RealtimeMode> _onOpenMode;
    private readonly Action<RealtimePreset, bool> _onOpenPreset;
    private readonly Action<SavedEndpointItem> _onOpenSaved;
    private readonly Action<string> _onRemoveSaved;
    private readonly Func<IReadOnlyList<SavedEndpointItem>> _getSavedEndpoints;

    private readonly StackPanel _rootStack;
    private readonly StackPanel _savedPanel;
    private readonly StackPanel _presetsPanel;
    private readonly StackPanel _launchersPanel;

    public RealtimeSidebarView(
        Action<RealtimeMode> onOpenMode,
        Action<RealtimePreset, bool> onOpenPreset,
        Action<SavedEndpointItem> onOpenSaved,
        Action<string> onRemoveSaved,
        Func<IReadOnlyList<SavedEndpointItem>> getSavedEndpoints)
    {
        _onOpenMode = onOpenMode;
        _onOpenPreset = onOpenPreset;
        _onOpenSaved = onOpenSaved;
        _onRemoveSaved = onRemoveSaved;
        _getSavedEndpoints = getSavedEndpoints;

        _launchersPanel = new StackPanel { Spacing = 4 };
        _presetsPanel = new StackPanel { Spacing = 6 };
        _savedPanel = new StackPanel { Spacing = 6 };

        _rootStack = new StackPanel
        {
            Spacing = 8,
            Padding = new Thickness(10, 10, 10, 16)
        };

        _rootStack.Children.Add(RealtimeTheme.CreateSectionHeader(this, "New Session"));
        _rootStack.Children.Add(_launchersPanel);
        _rootStack.Children.Add(RealtimeTheme.CreateSectionHeader(this, "Built-In Presets"));
        _rootStack.Children.Add(_presetsPanel);
        _rootStack.Children.Add(RealtimeTheme.CreateSectionHeader(this, "Saved Endpoints"));
        _rootStack.Children.Add(_savedPanel);

        Content = new ScrollViewer
        {
            Content = _rootStack,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };

        Loaded += (_, _) => RenderAll();
        ActualThemeChanged += (_, _) => RenderAll();
        RenderAll();
    }

    public void RefreshSavedEndpoints()
    {
        RenderSavedEndpoints();
    }

    private void RenderAll()
    {
        bool isLight = RealtimeTheme.IsLight(this);
        _launchersPanel.Children.Clear();
        _launchersPanel.Children.Add(CreateLauncherButton("\uEC05", "WebSocket Client", "ws:// & wss:// live frames", RealtimeMode.WebSocket, isLight));
        _launchersPanel.Children.Add(CreateLauncherButton("\uE95A", "SSE Event Streamer", "text/event-stream parser", RealtimeMode.Sse, isLight));
        _launchersPanel.Children.Add(CreateLauncherButton("\uE943", "GraphQL Studio", "Queries, variables & schema", RealtimeMode.GraphQl, isLight));

        _presetsPanel.Children.Clear();
        foreach (RealtimePreset preset in RealtimePresets.GetBuiltInPresets())
        {
            _presetsPanel.Children.Add(CreatePresetCard(preset, isLight));
        }

        RenderSavedEndpoints();
    }

    private void RenderSavedEndpoints()
    {
        bool isLight = RealtimeTheme.IsLight(this);
        _savedPanel.Children.Clear();

        IReadOnlyList<SavedEndpointItem> saved = _getSavedEndpoints();
        if (saved.Count == 0)
        {
            _savedPanel.Children.Add(new TextBlock
            {
                Text = "No saved endpoints yet. Click 'Save' in any tab toolbar to bookmark an endpoint.",
                TextWrapping = TextWrapping.Wrap,
                FontSize = 12,
                Foreground = RealtimeTheme.SecondaryText(this),
                Margin = new Thickness(2, 4, 2, 4)
            });
            return;
        }

        foreach (SavedEndpointItem item in saved)
        {
            var card = new Border
            {
                Background = RealtimeTheme.CardBackground(this),
                BorderBrush = RealtimeTheme.CardBorder(this),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(8, 6, 8, 6)
            };

            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var info = new StackPanel { Spacing = 2 };
            var titleRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            titleRow.Children.Add(RealtimeTheme.CreateBadge(
                RealtimeTheme.ModeShortLabel(item.Mode),
                RealtimeTheme.ModeColor(item.Mode, isLight),
                isLight));
            titleRow.Children.Add(new TextBlock
            {
                Text = item.Name,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = RealtimeTheme.PrimaryText(this),
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            });
            info.Children.Add(titleRow);
            info.Children.Add(new TextBlock
            {
                Text = item.EndpointUrl,
                FontSize = 11,
                FontFamily = RealtimeTheme.MonospaceFont,
                Foreground = RealtimeTheme.SecondaryText(this),
                TextTrimming = TextTrimming.CharacterEllipsis
            });

            var openBtn = new Button
            {
                Content = info,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                BorderThickness = new Thickness(0),
                Padding = new Thickness(2)
            };
            openBtn.Click += (_, _) => _onOpenSaved(item);
            Grid.SetColumn(openBtn, 0);

            var delBtn = new Button
            {
                Content = RealtimeTheme.Icon("\uE74D", 12),
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                BorderThickness = new Thickness(0),
                Padding = new Thickness(6),
                VerticalAlignment = VerticalAlignment.Center
            };
            ToolTipService.SetToolTip(delBtn, "Remove saved endpoint");
            delBtn.Click += (_, _) => _onRemoveSaved(item.Id);
            Grid.SetColumn(delBtn, 1);

            row.Children.Add(openBtn);
            row.Children.Add(delBtn);
            card.Child = row;
            _savedPanel.Children.Add(card);
        }
    }

    private Button CreateLauncherButton(string glyph, string title, string subtitle, RealtimeMode mode, bool isLight)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        var iconBorder = new Border
        {
            Width = 28,
            Height = 28,
            CornerRadius = new CornerRadius(6),
            Background = RealtimeTheme.SubtleSurface(this),
            Child = RealtimeTheme.Icon(glyph, 14)
        };

        var textStack = new StackPanel { Spacing = 1 };
        textStack.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = RealtimeTheme.PrimaryText(this)
        });
        textStack.Children.Add(new TextBlock
        {
            Text = subtitle,
            FontSize = 11,
            Foreground = RealtimeTheme.SecondaryText(this)
        });

        row.Children.Add(iconBorder);
        row.Children.Add(textStack);

        var btn = new Button
        {
            Content = row,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(8, 6, 8, 6),
            Background = RealtimeTheme.CardBackground(this),
            BorderBrush = RealtimeTheme.CardBorder(this),
            BorderThickness = new Thickness(1)
        };
        btn.Click += (_, _) => _onOpenMode(mode);
        return btn;
    }

    private Border CreatePresetCard(RealtimePreset preset, bool isLight)
    {
        var stack = new StackPanel { Spacing = 4 };
        var topRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        topRow.Children.Add(RealtimeTheme.CreateBadge(
            RealtimeTheme.ModeShortLabel(preset.Mode),
            RealtimeTheme.ModeColor(preset.Mode, isLight),
            isLight));
        topRow.Children.Add(new TextBlock
        {
            Text = preset.Name,
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = RealtimeTheme.PrimaryText(this),
            VerticalAlignment = VerticalAlignment.Center
        });

        stack.Children.Add(topRow);
        stack.Children.Add(new TextBlock
        {
            Text = preset.Description,
            FontSize = 11,
            Foreground = RealtimeTheme.SecondaryText(this),
            TextWrapping = TextWrapping.Wrap
        });

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(0, 2, 0, 0) };
        var openBtn = new Button
        {
            Content = "Open",
            FontSize = 11,
            Padding = new Thickness(10, 3, 10, 3)
        };
        openBtn.Click += (_, _) => _onOpenPreset(preset, false);

        var splitBtn = new Button
        {
            Content = "Open in Split",
            FontSize = 11,
            Padding = new Thickness(8, 3, 8, 3)
        };
        splitBtn.Click += (_, _) => _onOpenPreset(preset, true);

        actions.Children.Add(openBtn);
        actions.Children.Add(splitBtn);
        stack.Children.Add(actions);

        return new Border
        {
            Background = RealtimeTheme.CardBackground(this),
            BorderBrush = RealtimeTheme.CardBorder(this),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(9, 7, 9, 7),
            Child = stack
        };
    }
}
