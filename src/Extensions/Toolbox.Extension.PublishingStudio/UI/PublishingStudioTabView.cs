using System;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Toolbox.Contracts;
using Toolbox.Extension.PublishingStudio.Core;

namespace Toolbox.Extension.PublishingStudio.UI;

public sealed class PublishingStudioTabView : UserControl
{
    private readonly IExtensionContext _context;
    private readonly ReportStore _reportStore;
    private readonly DesignReferenceStore _refStore;

    private PublishingMode _currentMode = PublishingMode.ReportComposer;

    private readonly Button _composerTabBtn;
    private readonly Button _transcriptTabBtn;
    private readonly Button _referencesTabBtn;
    private readonly Grid _contentHost;

    private readonly ReportComposerPanel _composerPanel;
    private readonly TranscriptWorkspacePanel _transcriptPanel;
    private readonly DesignReferencesPanel _referencesPanel;

    private Grid? _rootGrid;
    private Border? _headerBar;
    private FontIcon? _brandIcon;

    public PublishingStudioTabView(
        IExtensionContext context,
        ReportStore reportStore,
        DesignReferenceStore refStore,
        Action onCountsChanged,
        Action<string> recordRecentTranscript)
    {
        _context = context;
        _reportStore = reportStore;
        _refStore = refStore;

        _composerPanel = new ReportComposerPanel(context, reportStore, onCountsChanged);
        _transcriptPanel = new TranscriptWorkspacePanel(
            context,
            sendSummaryToComposer: (heading, md) =>
            {
                _composerPanel.AddGeneratedSection(heading, md);
                SwitchMode(PublishingMode.ReportComposer);
                _context.Workbench.ShowNotification("Summary Added", $"Added '{heading}' to Report Composer.", NotificationLevel.Success);
            },
            recordRecentTranscript: recordRecentTranscript);
        _referencesPanel = new DesignReferencesPanel(context, refStore, onCountsChanged);

        _composerTabBtn = PublishingStudioTheme.MakeIconTextButton("\uE8A5", "Report Composer");
        _transcriptTabBtn = PublishingStudioTheme.MakeIconTextButton("\uE8BD", "Transcript Workspace");
        _referencesTabBtn = PublishingStudioTheme.MakeIconTextButton("\uE82D", "Design References");

        _composerTabBtn.Click += (_, _) => SwitchMode(PublishingMode.ReportComposer);
        _transcriptTabBtn.Click += (_, _) => SwitchMode(PublishingMode.TranscriptWorkspace);
        _referencesTabBtn.Click += (_, _) => SwitchMode(PublishingMode.DesignReferences);

        _contentHost = new Grid();
        _contentHost.Children.Add(_composerPanel);
        _contentHost.Children.Add(_transcriptPanel);
        _contentHost.Children.Add(_referencesPanel);

        BuildLayout();
        SwitchMode(PublishingMode.ReportComposer);

        Loaded += (_, _) =>
        {
            ApplyTheme();
            UpdateModeVisuals();
        };
        ActualThemeChanged += (_, _) =>
        {
            ApplyTheme();
            UpdateModeVisuals();
        };
    }

    public void SwitchMode(PublishingMode mode)
    {
        _currentMode = mode;
        _composerPanel.Visibility = mode == PublishingMode.ReportComposer ? Visibility.Visible : Visibility.Collapsed;
        _transcriptPanel.Visibility = mode == PublishingMode.TranscriptWorkspace ? Visibility.Visible : Visibility.Collapsed;
        _referencesPanel.Visibility = mode == PublishingMode.DesignReferences ? Visibility.Visible : Visibility.Collapsed;
        UpdateModeVisuals();
    }

    public void NewTemplate(ReportTemplateKind kind)
    {
        _composerPanel.LoadTemplate(kind);
        SwitchMode(PublishingMode.ReportComposer);
    }

    public void OpenSavedReport(string filePath)
    {
        _composerPanel.LoadReportFromPath(filePath);
        SwitchMode(PublishingMode.ReportComposer);
    }

    public void OpenTranscriptFile(string filePath)
    {
        _transcriptPanel.LoadFromFile(filePath);
        SwitchMode(PublishingMode.TranscriptWorkspace);
    }

    private void BuildLayout()
    {
        var root = new Grid
        {
            Background = PublishingStudioTheme.PageBackground(this)
        };
        _rootGrid = root;
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var headerBar = new Border
        {
            Background = PublishingStudioTheme.CardBackground(this),
            BorderBrush = PublishingStudioTheme.DividerBrush(this),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(12, 8, 12, 8)
        };
        _headerBar = headerBar;

        var headerGrid = new Grid { ColumnSpacing = 12 };
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var brand = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        _brandIcon = PublishingStudioTheme.MakeIcon("\uE82D", 16, PublishingStudioTheme.AccentText(this));
        brand.Children.Add(_brandIcon);
        brand.Children.Add(new TextBlock
        {
            Text = "Publishing Studio",
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        });

        var modeSwitcher = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        modeSwitcher.Children.Add(_composerTabBtn);
        modeSwitcher.Children.Add(_transcriptTabBtn);
        modeSwitcher.Children.Add(_referencesTabBtn);
        Grid.SetColumn(modeSwitcher, 1);

        headerGrid.Children.Add(brand);
        headerGrid.Children.Add(modeSwitcher);
        headerBar.Child = headerGrid;

        root.Children.Add(headerBar);
        Grid.SetRow(_contentHost, 1);
        root.Children.Add(_contentHost);

        Content = root;
    }

    private void ApplyTheme()
    {
        if (_rootGrid is not null) _rootGrid.Background = PublishingStudioTheme.PageBackground(this);
        if (_headerBar is not null)
        {
            _headerBar.Background = PublishingStudioTheme.CardBackground(this);
            _headerBar.BorderBrush = PublishingStudioTheme.DividerBrush(this);
        }
        if (_brandIcon is not null) _brandIcon.Foreground = PublishingStudioTheme.AccentText(this);
    }

    private void UpdateModeVisuals()
    {
        SetTabButtonState(_composerTabBtn, _currentMode == PublishingMode.ReportComposer);
        SetTabButtonState(_transcriptTabBtn, _currentMode == PublishingMode.TranscriptWorkspace);
        SetTabButtonState(_referencesTabBtn, _currentMode == PublishingMode.DesignReferences);
    }

    private void SetTabButtonState(Button btn, bool active)
    {
        btn.Background = active ? PublishingStudioTheme.SelectedRowBackground(this) : PublishingStudioTheme.SubtleSurface(this);
        btn.BorderBrush = active ? PublishingStudioTheme.AccentBrush(this) : PublishingStudioTheme.CardBorder(this);
        btn.BorderThickness = new Thickness(1);
    }
}
