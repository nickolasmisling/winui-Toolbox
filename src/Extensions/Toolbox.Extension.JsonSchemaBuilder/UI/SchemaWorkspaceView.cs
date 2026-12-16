using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Toolbox.Contracts;
using Toolbox.Extension.JsonSchemaBuilder.Core;
using Windows.Storage;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace Toolbox.Extension.JsonSchemaBuilder.UI;

internal enum WorkspaceMode
{
    GenerateFromSample = 0,
    VisualBuilder = 1,
    ValidateJson = 2,
    Codegen = 3,
    MockData = 4,
    SchemaDiff = 5
}

/// <summary>
/// Main pure-C# WinUI 3 tab view implementing the interactive JSON Schema Studio:
/// Sample JSON Inference, Visual Builder (with $defs/$ref), JSON Validator,
/// Multi-Language Codegen (C#/TypeScript/Zod/Pydantic), Mock Data Generator, and Breaking-Change Schema Diff.
/// </summary>
internal sealed class SchemaWorkspaceView : Grid
{
    private sealed record TreeRowEntry(
        SchemaNode Node,
        SchemaNode? Parent,
        int Depth,
        string DisplayPath,
        bool IsRoot,
        bool IsArrayItems,
        bool IsDefinition,
        string? DefinitionKey);

    private readonly IExtensionContext _context;
    private readonly JsonSchemaInferrer _inferrer = new();
    private readonly JsonSchemaSerializer _serializer = new();
    private readonly JsonSchemaParser _parser = new();
    private readonly JsonSchemaValidator _validator = new();
    private readonly JsonMockDataGenerator _mockGenerator = new();
    private readonly SchemaCodeGenerator _codeGenerator = new();
    private readonly JsonSchemaDiffer _differ = new();
    private readonly Action<SchemaDraft, int> _onWorkspaceUpdated;
    private readonly string? _tabId;

    private SchemaNode _rootNode = new() { Type = SchemaTypes.Object };
    private SchemaDraft _draft;
    private SchemaNode _selectedNode;
    private SchemaNode? _selectedParent;
    private bool _selectedIsArrayItems;
    private bool _selectedIsDefinition;
    private string? _selectedDefinitionKey;
    private readonly HashSet<SchemaNode> _collapsedNodes = new();
    private WorkspaceMode _currentMode = WorkspaceMode.GenerateFromSample;
    private bool _isUpdatingUi;
    private bool _schemaManuallyEdited;

    // Top toolbar controls
    private readonly Border _topToolbarBorder;
    private readonly TextBox _titleBox;
    private readonly ComboBox _draftCombo;

    // Mode tab buttons & panels
    private readonly Border _modeBarBorder;
    private readonly Dictionary<WorkspaceMode, (Button Button, Border Indicator, Grid Panel)> _modeTabs = new();

    // Mode 1: Sample JSON -> Generate
    private readonly TextBox _sampleJsonBox;
    private readonly CheckBox _optRequireAll;
    private readonly CheckBox _optInferFormats;
    private readonly CheckBox _optDisallowAdditional;
    private readonly CheckBox _optIncludeExamples;
    private readonly CheckBox _optMergeArrayObjects;
    private readonly InfoBar _generateInfoBar;

    // Mode 2: Visual Schema Builder
    private readonly Border _treeHeaderBorder;
    private readonly Border _defsBadge;
    private readonly TextBlock _defsBadgeText;
    private readonly Button _addPropBtn;
    private readonly Button _addChildPropBtn;
    private readonly Button _addDefBtn;
    private readonly Button _deletePropBtn;
    private readonly ListView _schemaTreeList;
    private readonly Border _inspectorContainerBorder;
    private readonly TextBlock _inspectorPathLabel;
    private readonly TextBox _propNameBox;
    private readonly ComboBox _propTypeCombo;
    private readonly ComboBox _propRefCombo;
    private readonly CheckBox _propRequiredCheck;
    private readonly CheckBox _propNullableCheck;
    private readonly TextBox _propDescriptionBox;
    private readonly TextBox _propEnumBox;
    private readonly TextBox _propDefaultBox;
    private readonly TextBox _propExampleBox;

    // Type-specific inspector panels
    private readonly StackPanel _stringConstraintsPanel;
    private readonly ComboBox _propFormatCombo;
    private readonly TextBox _propPatternBox;
    private readonly TextBox _propMinLengthBox;
    private readonly TextBox _propMaxLengthBox;

    private readonly StackPanel _numberConstraintsPanel;
    private readonly TextBox _propMinimumBox;
    private readonly TextBox _propMaximumBox;
    private readonly TextBox _propMultipleOfBox;

    private readonly StackPanel _objectConstraintsPanel;
    private readonly ComboBox _propAdditionalPropsCombo;

    private readonly StackPanel _arrayConstraintsPanel;
    private readonly ComboBox _propArrayItemTypeCombo;
    private readonly TextBox _propMinItemsBox;
    private readonly TextBox _propMaxItemsBox;
    private readonly CheckBox _propUniqueItemsCheck;

    // Mode 3: Validate JSON
    private readonly TextBox _validateJsonBox;
    private readonly InfoBar _validateInfoBar;
    private readonly ListView _validationIssuesList;

    // Mode 4: Multi-Language Codegen
    private readonly ComboBox _codegenLangCombo;
    private readonly TextBox _codegenTypeNameBox;
    private readonly StackPanel _codegenCSharpOptionsPanel;
    private readonly TextBox _codegenNamespaceBox;
    private readonly CheckBox _codegenUseRecordsCheck;
    private readonly TextBlock _codegenStatsText;
    private readonly TextBox _codegenOutputBox;

    // Mode 5: Mock Data Generator
    private readonly ComboBox _mockCountCombo;
    private readonly TextBox _mockSeedBox;
    private readonly CheckBox _mockIncludeOptionalCheck;
    private readonly CheckBox _mockPreferExamplesCheck;
    private readonly InfoBar _mockInfoBar;
    private readonly TextBox _mockOutputBox;

    // Mode 6: Schema Diff & Breaking-Change Analyzer
    private readonly TextBox _diffBaselineBox;
    private readonly InfoBar _diffSummaryBar;
    private readonly Border _diffBreakingBadge;
    private readonly TextBlock _diffBreakingText;
    private readonly Border _diffNonBreakingBadge;
    private readonly TextBlock _diffNonBreakingText;
    private readonly ListView _diffChangesList;

    // Right pane: Live Generated JSON Schema
    private readonly Border _verticalSplitter;
    private readonly Border _rightPaneHeaderBorder;
    private readonly TextBlock _schemaStatsText;
    private readonly Border _schemaStatsBadge;
    private readonly TextBlock _manualEditIndicator;
    private readonly InfoBar _schemaParseInfoBar;
    private readonly TextBox _schemaOutputBox;

    // Themed collections
    private readonly List<Border> _surfaceBorders = new();
    private readonly List<TextBlock> _secondaryTextBlocks = new();

    public SchemaWorkspaceView(
        IExtensionContext context,
        SchemaDraft initialDraft,
        Action<SchemaDraft, int> onWorkspaceUpdated,
        string? tabId = null)
    {
        _context = context;
        _draft = initialDraft;
        _onWorkspaceUpdated = onWorkspaceUpdated;
        _tabId = tabId;
        _selectedNode = _rootNode;

        HorizontalAlignment = HorizontalAlignment.Stretch;
        VerticalAlignment = VerticalAlignment.Stretch;

        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // ============================================================
        // 1. TOP TOOLBAR
        // ============================================================
        _topToolbarBorder = new Border
        {
            Padding = new Thickness(12, 8, 12, 8),
            BorderThickness = new Thickness(0, 0, 0, 1)
        };

        var toolbarGrid = new Grid { ColumnSpacing = 10 };
        toolbarGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        toolbarGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        toolbarGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var titleStack = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center
        };
        titleStack.Children.Add(WinUiThemeHelper.MakeIcon("\uE943", 16));

        _titleBox = new TextBox
        {
            PlaceholderText = "Schema Title (e.g. UserProfile)",
            MinWidth = 180,
            MaxWidth = 320,
            VerticalAlignment = VerticalAlignment.Center
        };
        _titleBox.TextChanged += OnSchemaTitleChanged;
        titleStack.Children.Add(_titleBox);
        SetColumn(titleStack, 0);
        toolbarGrid.Children.Add(titleStack);

        var draftRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center
        };
        var draftCaption = new TextBlock
        {
            Text = "Draft:",
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center
        };
        _secondaryTextBlocks.Add(draftCaption);
        draftRow.Children.Add(draftCaption);

        _draftCombo = new ComboBox { MinWidth = 128 };
        _draftCombo.Items.Add(new ComboBoxItem { Content = SchemaDraft.Draft202012.GetDisplayName(), Tag = SchemaDraft.Draft202012 });
        _draftCombo.Items.Add(new ComboBoxItem { Content = SchemaDraft.Draft201909.GetDisplayName(), Tag = SchemaDraft.Draft201909 });
        _draftCombo.Items.Add(new ComboBoxItem { Content = SchemaDraft.Draft07.GetDisplayName(), Tag = SchemaDraft.Draft07 });
        _draftCombo.SelectionChanged += OnDraftComboChanged;
        draftRow.Children.Add(_draftCombo);
        SetColumn(draftRow, 1);
        toolbarGrid.Children.Add(draftRow);

        var toolbarActions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center
        };

        Button copyTopBtn = WinUiThemeHelper.MakeIconTextButton("\uE8C8", "Copy Schema", tooltip: "Copy generated JSON Schema to clipboard");
        copyTopBtn.Click += (_, _) => CopySchemaToClipboard();
        toolbarActions.Children.Add(copyTopBtn);

        Button saveTopBtn = WinUiThemeHelper.MakeIconTextButton("\uE74E", "Save .schema.json", tooltip: "Save schema to disk");
        saveTopBtn.Click += async (_, _) => await SaveSchemaToFileAsync();
        toolbarActions.Children.Add(saveTopBtn);

        Button importTopBtn = WinUiThemeHelper.MakeIconTextButton("\uE8B5", "Import Schema", tooltip: "Import an existing JSON Schema file");
        importTopBtn.Click += async (_, _) => await ImportSchemaFromFileAsync();
        toolbarActions.Children.Add(importTopBtn);

        SetColumn(toolbarActions, 2);
        toolbarGrid.Children.Add(toolbarActions);

        _topToolbarBorder.Child = toolbarGrid;
        SetRow(_topToolbarBorder, 0);
        Children.Add(_topToolbarBorder);

        // ============================================================
        // 2. MAIN SPLIT BODY (LEFT WORKSPACE | SPLITTER | RIGHT LIVE SCHEMA)
        // ============================================================
        var mainSplit = new Grid();
        mainSplit.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.12, GridUnitType.Star), MinWidth = 400 });
        mainSplit.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        mainSplit.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.88, GridUnitType.Star), MinWidth = 320 });

        // ---------- LEFT WORKSPACE ----------
        var leftGrid = new Grid();
        leftGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        leftGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // Mode tabs bar inside horizontal ScrollViewer so 6 tabs never clip even in split view
        _modeBarBorder = new Border
        {
            Padding = new Thickness(8, 5, 8, 0),
            BorderThickness = new Thickness(0, 0, 0, 1)
        };

        var modeRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 2
        };

        var modeScroller = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            HorizontalScrollMode = ScrollMode.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollMode = ScrollMode.Disabled,
            Content = modeRow
        };
        _modeBarBorder.Child = modeScroller;
        SetRow(_modeBarBorder, 0);
        leftGrid.Children.Add(_modeBarBorder);

        var modeHost = new Grid();
        SetRow(modeHost, 1);
        leftGrid.Children.Add(modeHost);

        // ---------- MODE 1: SAMPLE JSON -> GENERATE ----------
        var generatePanel = new Grid
        {
            Padding = new Thickness(12),
            RowSpacing = 10
        };
        generatePanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        generatePanel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        generatePanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        generatePanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var sampleToolbar = new Grid();
        sampleToolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        sampleToolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var sampleTitle = new TextBlock
        {
            Text = "Sample JSON Input",
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        };
        SetColumn(sampleTitle, 0);
        sampleToolbar.Children.Add(sampleTitle);

        var sampleActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        Button loadSampleFileBtn = WinUiThemeHelper.MakeIconTextButton("\uE8E5", "Load File...", tooltip: "Load sample JSON from disk");
        loadSampleFileBtn.Click += async (_, _) => await LoadSampleJsonFromFileAsync();
        sampleActions.Children.Add(loadSampleFileBtn);

        Button formatSampleBtn = WinUiThemeHelper.MakeIconTextButton("\uE8D2", "Format JSON", tooltip: "Pretty-print sample JSON");
        formatSampleBtn.Click += (_, _) => FormatSampleJson();
        sampleActions.Children.Add(formatSampleBtn);

        SetColumn(sampleActions, 1);
        sampleToolbar.Children.Add(sampleActions);
        SetRow(sampleToolbar, 0);
        generatePanel.Children.Add(sampleToolbar);

        _sampleJsonBox = CreateCodeEditorTextBox("Paste or load sample JSON here...");
        SetRow(_sampleJsonBox, 1);
        generatePanel.Children.Add(_sampleJsonBox);

        var optionsCard = new Border
        {
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 10, 12, 10)
        };
        _surfaceBorders.Add(optionsCard);

        var optionsRoot = new StackPanel { Spacing = 8 };
        TextBlock optionsHeader = WinUiThemeHelper.MakeSectionLabel("Inference Options", this);
        _secondaryTextBlocks.Add(optionsHeader);
        optionsRoot.Children.Add(optionsHeader);

        var checksGrid = new Grid { ColumnSpacing = 12, RowSpacing = 2 };
        checksGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        checksGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        checksGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        checksGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        checksGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        _optRequireAll = new CheckBox { Content = "Require all properties", IsChecked = true, MinWidth = 0 };
        _optInferFormats = new CheckBox { Content = "Infer formats (email, uuid, uri, date, ipv4)", IsChecked = true, MinWidth = 0 };
        _optDisallowAdditional = new CheckBox { Content = "Disallow additionalProperties", IsChecked = false, MinWidth = 0 };
        _optIncludeExamples = new CheckBox { Content = "Include examples", IsChecked = false, MinWidth = 0 };
        _optMergeArrayObjects = new CheckBox { Content = "Merge array object schemas", IsChecked = true, MinWidth = 0 };

        SetRow(_optRequireAll, 0); SetColumn(_optRequireAll, 0); checksGrid.Children.Add(_optRequireAll);
        SetRow(_optInferFormats, 0); SetColumn(_optInferFormats, 1); checksGrid.Children.Add(_optInferFormats);
        SetRow(_optDisallowAdditional, 1); SetColumn(_optDisallowAdditional, 0); checksGrid.Children.Add(_optDisallowAdditional);
        SetRow(_optIncludeExamples, 1); SetColumn(_optIncludeExamples, 1); checksGrid.Children.Add(_optIncludeExamples);
        SetRow(_optMergeArrayObjects, 2); SetColumn(_optMergeArrayObjects, 0); SetColumnSpan(_optMergeArrayObjects, 2); checksGrid.Children.Add(_optMergeArrayObjects);

        optionsRoot.Children.Add(checksGrid);

        var generateActionBar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Margin = new Thickness(0, 4, 0, 0)
        };
        Button generateBtn = WinUiThemeHelper.MakeIconTextButton("\uE945", "Generate Schema", accent: true, tooltip: "Infer JSON Schema from sample JSON");
        generateBtn.Click += (_, _) => RunInferenceFromSample(showNotification: true);
        generateActionBar.Children.Add(generateBtn);

        Button editInBuilderBtn = WinUiThemeHelper.MakeIconTextButton("\uE8FD", "Visual Builder", tooltip: "Edit properties and constraints visually");
        editInBuilderBtn.Click += (_, _) => SwitchMode(WorkspaceMode.VisualBuilder);
        generateActionBar.Children.Add(editInBuilderBtn);

        Button openCodegenQuickBtn = WinUiThemeHelper.MakeIconTextButton("\uE943", "Codegen", tooltip: "Generate C#, TypeScript, Zod, or Pydantic models");
        openCodegenQuickBtn.Click += (_, _) => SwitchMode(WorkspaceMode.Codegen);
        generateActionBar.Children.Add(openCodegenQuickBtn);

        optionsRoot.Children.Add(generateActionBar);
        optionsCard.Child = optionsRoot;
        SetRow(optionsCard, 2);
        generatePanel.Children.Add(optionsCard);

        _generateInfoBar = new InfoBar
        {
            IsOpen = false,
            IsClosable = true
        };
        SetRow(_generateInfoBar, 3);
        generatePanel.Children.Add(_generateInfoBar);

        RegisterModeTab(modeRow, modeHost, WorkspaceMode.GenerateFromSample, "\uE945", "Generate", "Sample JSON → Generate Schema", generatePanel);

        // ---------- MODE 2: VISUAL SCHEMA BUILDER ----------
        var builderPanel = new Grid
        {
            Padding = new Thickness(12),
            RowSpacing = 10,
            Visibility = Visibility.Collapsed
        };
        builderPanel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(0.44, GridUnitType.Star), MinHeight = 160 });
        builderPanel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(0.56, GridUnitType.Star), MinHeight = 200 });

        var treeCard = new Border
        {
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1)
        };
        _surfaceBorders.Add(treeCard);

        var treeGrid = new Grid();
        treeGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        treeGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        _treeHeaderBorder = new Border
        {
            Padding = new Thickness(10, 7, 10, 7),
            BorderThickness = new Thickness(0, 0, 0, 1)
        };
        var treeHeaderRow = new Grid { ColumnSpacing = 8 };
        treeHeaderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        treeHeaderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var treeTitleGroup = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center
        };
        treeTitleGroup.Children.Add(new TextBlock
        {
            Text = "Schema Structure",
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        });

        _defsBadgeText = new TextBlock
        {
            Text = "$defs: 0",
            FontSize = 10.5,
            FontWeight = FontWeights.SemiBold
        };
        _defsBadge = new Border
        {
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(6, 1.5, 6, 1.5),
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            Child = _defsBadgeText
        };
        treeTitleGroup.Children.Add(_defsBadge);
        SetColumn(treeTitleGroup, 0);
        treeHeaderRow.Children.Add(treeTitleGroup);

        var treeBtnPanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        _addPropBtn = WinUiThemeHelper.MakeIconTextButton("\uE710", "Prop", tooltip: "Add a property to the current object level");
        _addPropBtn.Click += (_, _) => AddSiblingOrRootProperty();
        treeBtnPanel.Children.Add(_addPropBtn);

        _addChildPropBtn = WinUiThemeHelper.MakeIconTextButton("\uE8F4", "Child", tooltip: "Add a nested property inside the selected object or array");
        _addChildPropBtn.Click += (_, _) => AddChildProperty();
        treeBtnPanel.Children.Add(_addChildPropBtn);

        _addDefBtn = WinUiThemeHelper.MakeIconTextButton("\uE8F1", "$def", tooltip: "Add a reusable $defs definition");
        _addDefBtn.Click += (_, _) => AddNewDefinition();
        treeBtnPanel.Children.Add(_addDefBtn);

        Button builderMockBtn = WinUiThemeHelper.MakeIconTextButton("\uE8B1", "Mock", tooltip: "Generate realistic Mock JSON from this schema");
        builderMockBtn.Click += (_, _) =>
        {
            SwitchMode(WorkspaceMode.MockData);
            RunMockDataGeneration();
        };
        treeBtnPanel.Children.Add(builderMockBtn);

        _deletePropBtn = WinUiThemeHelper.MakeIconTextButton("\uE74D", "Del", tooltip: "Delete selected property or $def");
        _deletePropBtn.Click += (_, _) => DeleteSelectedPropertyOrDef();
        treeBtnPanel.Children.Add(_deletePropBtn);

        SetColumn(treeBtnPanel, 1);
        treeHeaderRow.Children.Add(treeBtnPanel);
        _treeHeaderBorder.Child = treeHeaderRow;
        SetRow(_treeHeaderBorder, 0);
        treeGrid.Children.Add(_treeHeaderBorder);

        _schemaTreeList = new ListView
        {
            SelectionMode = ListViewSelectionMode.Single,
            Padding = new Thickness(4)
        };
        _schemaTreeList.SelectionChanged += OnTreeSelectionChanged;
        SetRow(_schemaTreeList, 1);
        treeGrid.Children.Add(_schemaTreeList);

        treeCard.Child = treeGrid;
        SetRow(treeCard, 0);
        builderPanel.Children.Add(treeCard);

        // Property Inspector
        _inspectorContainerBorder = new Border
        {
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1)
        };
        _surfaceBorders.Add(_inspectorContainerBorder);

        var inspectorStack = new StackPanel
        {
            Padding = new Thickness(12, 10, 12, 14),
            Spacing = 10
        };

        var inspectorHeaderRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center
        };
        TextBlock inspectorHeading = WinUiThemeHelper.MakeSectionLabel("Property Inspector", this);
        _secondaryTextBlocks.Add(inspectorHeading);
        inspectorHeaderRow.Children.Add(inspectorHeading);

        _inspectorPathLabel = new TextBlock
        {
            Text = "$ (root)",
            FontFamily = WinUiThemeHelper.MonospaceFont,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        };
        inspectorHeaderRow.Children.Add(_inspectorPathLabel);
        inspectorStack.Children.Add(inspectorHeaderRow);

        var nameTypeGrid = new Grid { ColumnSpacing = 10 };
        nameTypeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.1, GridUnitType.Star) });
        nameTypeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.8, GridUnitType.Star) });
        nameTypeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.9, GridUnitType.Star) });

        _propNameBox = new TextBox { Header = "Name", PlaceholderText = "e.g. email" };
        _propNameBox.TextChanged += OnInspectorFieldEdited;
        SetColumn(_propNameBox, 0);
        nameTypeGrid.Children.Add(_propNameBox);

        _propTypeCombo = new ComboBox
        {
            Header = "Type",
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        foreach (string schemaType in SchemaTypes.All)
        {
            _propTypeCombo.Items.Add(schemaType);
        }
        _propTypeCombo.SelectionChanged += OnInspectorTypeChanged;
        SetColumn(_propTypeCombo, 1);
        nameTypeGrid.Children.Add(_propTypeCombo);

        _propRefCombo = new ComboBox
        {
            Header = "$ref (Definition)",
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        _propRefCombo.SelectionChanged += OnInspectorRefChanged;
        SetColumn(_propRefCombo, 2);
        nameTypeGrid.Children.Add(_propRefCombo);
        inspectorStack.Children.Add(nameTypeGrid);

        var flagsRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 20 };
        _propRequiredCheck = new CheckBox { Content = "Required", MinWidth = 0 };
        _propRequiredCheck.Checked += OnInspectorFlagChanged;
        _propRequiredCheck.Unchecked += OnInspectorFlagChanged;
        flagsRow.Children.Add(_propRequiredCheck);

        _propNullableCheck = new CheckBox { Content = "Nullable (allow null)", MinWidth = 0 };
        _propNullableCheck.Checked += OnInspectorFlagChanged;
        _propNullableCheck.Unchecked += OnInspectorFlagChanged;
        flagsRow.Children.Add(_propNullableCheck);
        inspectorStack.Children.Add(flagsRow);

        _propDescriptionBox = new TextBox
        {
            Header = "Description",
            PlaceholderText = "Describe this field's purpose and semantics..."
        };
        _propDescriptionBox.TextChanged += OnInspectorFieldEdited;
        inspectorStack.Children.Add(_propDescriptionBox);

        // String constraints
        _stringConstraintsPanel = new StackPanel { Spacing = 8 };
        var strRow1 = new Grid { ColumnSpacing = 10 };
        strRow1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        strRow1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.3, GridUnitType.Star) });

        _propFormatCombo = new ComboBox { Header = "Format", HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (string fmt in SchemaFormats.All)
        {
            _propFormatCombo.Items.Add(new ComboBoxItem
            {
                Content = string.IsNullOrEmpty(fmt) ? "(none)" : fmt,
                Tag = fmt
            });
        }
        _propFormatCombo.SelectionChanged += OnInspectorComboEdited;
        SetColumn(_propFormatCombo, 0);
        strRow1.Children.Add(_propFormatCombo);

        _propPatternBox = new TextBox
        {
            Header = "Pattern (Regex)",
            PlaceholderText = "e.g. ^[A-Z]{3}-\\d{3}$",
            FontFamily = WinUiThemeHelper.MonospaceFont
        };
        _propPatternBox.TextChanged += OnInspectorFieldEdited;
        SetColumn(_propPatternBox, 1);
        strRow1.Children.Add(_propPatternBox);
        _stringConstraintsPanel.Children.Add(strRow1);

        var strRow2 = new Grid { ColumnSpacing = 10 };
        strRow2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        strRow2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        _propMinLengthBox = new TextBox { Header = "Min Length", PlaceholderText = "e.g. 1" };
        _propMinLengthBox.TextChanged += OnInspectorFieldEdited;
        SetColumn(_propMinLengthBox, 0);
        strRow2.Children.Add(_propMinLengthBox);

        _propMaxLengthBox = new TextBox { Header = "Max Length", PlaceholderText = "e.g. 128" };
        _propMaxLengthBox.TextChanged += OnInspectorFieldEdited;
        SetColumn(_propMaxLengthBox, 1);
        strRow2.Children.Add(_propMaxLengthBox);
        _stringConstraintsPanel.Children.Add(strRow2);
        inspectorStack.Children.Add(_stringConstraintsPanel);

        // Numeric constraints
        _numberConstraintsPanel = new StackPanel { Spacing = 8, Visibility = Visibility.Collapsed };
        var numRow = new Grid { ColumnSpacing = 10 };
        numRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        numRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        numRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        _propMinimumBox = new TextBox { Header = "Minimum", PlaceholderText = "e.g. 0" };
        _propMinimumBox.TextChanged += OnInspectorFieldEdited;
        SetColumn(_propMinimumBox, 0);
        numRow.Children.Add(_propMinimumBox);

        _propMaximumBox = new TextBox { Header = "Maximum", PlaceholderText = "e.g. 100" };
        _propMaximumBox.TextChanged += OnInspectorFieldEdited;
        SetColumn(_propMaximumBox, 1);
        numRow.Children.Add(_propMaximumBox);

        _propMultipleOfBox = new TextBox { Header = "Multiple Of", PlaceholderText = "e.g. 0.5" };
        _propMultipleOfBox.TextChanged += OnInspectorFieldEdited;
        SetColumn(_propMultipleOfBox, 2);
        numRow.Children.Add(_propMultipleOfBox);

        _numberConstraintsPanel.Children.Add(numRow);
        inspectorStack.Children.Add(_numberConstraintsPanel);

        // Object constraints
        _objectConstraintsPanel = new StackPanel { Spacing = 8, Visibility = Visibility.Collapsed };
        _propAdditionalPropsCombo = new ComboBox
        {
            Header = "Additional Properties",
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        _propAdditionalPropsCombo.Items.Add(new ComboBoxItem { Content = "Default (unspecified)", Tag = "unset" });
        _propAdditionalPropsCombo.Items.Add(new ComboBoxItem { Content = "Allow additionalProperties (true)", Tag = "true" });
        _propAdditionalPropsCombo.Items.Add(new ComboBoxItem { Content = "Disallow additionalProperties (false)", Tag = "false" });
        _propAdditionalPropsCombo.SelectionChanged += OnInspectorComboEdited;
        _objectConstraintsPanel.Children.Add(_propAdditionalPropsCombo);
        inspectorStack.Children.Add(_objectConstraintsPanel);

        // Array constraints
        _arrayConstraintsPanel = new StackPanel { Spacing = 8, Visibility = Visibility.Collapsed };
        _propArrayItemTypeCombo = new ComboBox
        {
            Header = "Array Item Type",
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        foreach (string schemaType in SchemaTypes.All)
        {
            _propArrayItemTypeCombo.Items.Add(schemaType);
        }
        _propArrayItemTypeCombo.SelectionChanged += OnArrayItemTypeChanged;
        _arrayConstraintsPanel.Children.Add(_propArrayItemTypeCombo);

        var arrRow = new Grid { ColumnSpacing = 10 };
        arrRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        arrRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        arrRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _propMinItemsBox = new TextBox { Header = "Min Items", PlaceholderText = "e.g. 0" };
        _propMinItemsBox.TextChanged += OnInspectorFieldEdited;
        SetColumn(_propMinItemsBox, 0);
        arrRow.Children.Add(_propMinItemsBox);

        _propMaxItemsBox = new TextBox { Header = "Max Items", PlaceholderText = "e.g. 50" };
        _propMaxItemsBox.TextChanged += OnInspectorFieldEdited;
        SetColumn(_propMaxItemsBox, 1);
        arrRow.Children.Add(_propMaxItemsBox);

        _propUniqueItemsCheck = new CheckBox
        {
            Content = "Unique Items",
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 0, 4),
            MinWidth = 0
        };
        _propUniqueItemsCheck.Checked += OnInspectorFlagChanged;
        _propUniqueItemsCheck.Unchecked += OnInspectorFlagChanged;
        SetColumn(_propUniqueItemsCheck, 2);
        arrRow.Children.Add(_propUniqueItemsCheck);

        _arrayConstraintsPanel.Children.Add(arrRow);
        inspectorStack.Children.Add(_arrayConstraintsPanel);

        // Common constraints
        _propEnumBox = new TextBox
        {
            Header = "Enum Values (comma-separated)",
            PlaceholderText = "e.g. active, pending, archived"
        };
        _propEnumBox.TextChanged += OnInspectorFieldEdited;
        inspectorStack.Children.Add(_propEnumBox);

        var defExRow = new Grid { ColumnSpacing = 10 };
        defExRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        defExRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        _propDefaultBox = new TextBox { Header = "Default Value", PlaceholderText = "Optional default" };
        _propDefaultBox.TextChanged += OnInspectorFieldEdited;
        SetColumn(_propDefaultBox, 0);
        defExRow.Children.Add(_propDefaultBox);

        _propExampleBox = new TextBox { Header = "Example Value", PlaceholderText = "Optional example" };
        _propExampleBox.TextChanged += OnInspectorFieldEdited;
        SetColumn(_propExampleBox, 1);
        defExRow.Children.Add(_propExampleBox);
        inspectorStack.Children.Add(defExRow);

        var inspectorScroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = inspectorStack
        };
        _inspectorContainerBorder.Child = inspectorScroll;
        SetRow(_inspectorContainerBorder, 1);
        builderPanel.Children.Add(_inspectorContainerBorder);

        RegisterModeTab(modeRow, modeHost, WorkspaceMode.VisualBuilder, "\uE8FD", "Builder", "Visual Schema Builder & $defs", builderPanel);

        // ---------- MODE 3: VALIDATE JSON ----------
        var validatePanel = new Grid
        {
            Padding = new Thickness(12),
            RowSpacing = 10,
            Visibility = Visibility.Collapsed
        };
        validatePanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        validatePanel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(0.55, GridUnitType.Star), MinHeight = 140 });
        validatePanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        validatePanel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(0.45, GridUnitType.Star), MinHeight = 120 });

        var valToolbar = new Grid();
        valToolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        valToolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var valTitle = new TextBlock
        {
            Text = "JSON Payload to Validate",
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        };
        SetColumn(valTitle, 0);
        valToolbar.Children.Add(valTitle);

        _validateJsonBox = CreateCodeEditorTextBox("Enter JSON to validate against the generated schema...");

        var valActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        Button useSampleBtn = WinUiThemeHelper.MakeIconTextButton("\uE8C8", "Use Sample JSON", tooltip: "Copy current Sample JSON into validator input");
        useSampleBtn.Click += (_, _) =>
        {
            _validateJsonBox.Text = _sampleJsonBox.Text;
            RunValidation();
        };
        valActions.Children.Add(useSampleBtn);

        Button formatValBtn = WinUiThemeHelper.MakeIconTextButton("\uE8D2", "Format", tooltip: "Pretty-print validation JSON");
        formatValBtn.Click += (_, _) => FormatValidationJson();
        valActions.Children.Add(formatValBtn);

        Button validateBtn = WinUiThemeHelper.MakeIconTextButton("\uE73E", "Validate", accent: true, tooltip: "Validate JSON payload against the active schema");
        validateBtn.Click += (_, _) => RunValidation();
        valActions.Children.Add(validateBtn);

        SetColumn(valActions, 1);
        valToolbar.Children.Add(valActions);
        SetRow(valToolbar, 0);
        validatePanel.Children.Add(valToolbar);

        SetRow(_validateJsonBox, 1);
        validatePanel.Children.Add(_validateJsonBox);

        _validateInfoBar = new InfoBar
        {
            IsOpen = false,
            IsClosable = false
        };
        SetRow(_validateInfoBar, 2);
        validatePanel.Children.Add(_validateInfoBar);

        var issuesCard = new Border
        {
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1)
        };
        _surfaceBorders.Add(issuesCard);

        _validationIssuesList = new ListView
        {
            SelectionMode = ListViewSelectionMode.None,
            Padding = new Thickness(6)
        };
        issuesCard.Child = _validationIssuesList;
        SetRow(issuesCard, 3);
        validatePanel.Children.Add(issuesCard);

        RegisterModeTab(modeRow, modeHost, WorkspaceMode.ValidateJson, "\uE73E", "Validate", "Validate JSON against Active Schema", validatePanel);

        // ---------- MODE 4: MULTI-LANGUAGE CODEGEN ----------
        var codegenPanel = new Grid
        {
            Padding = new Thickness(12),
            RowSpacing = 10,
            Visibility = Visibility.Collapsed
        };
        codegenPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        codegenPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        codegenPanel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var codegenControlsCard = new Border
        {
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 10, 12, 10)
        };
        _surfaceBorders.Add(codegenControlsCard);

        var codegenControlsStack = new StackPanel { Spacing = 8 };

        var codegenTopRow = new Grid { ColumnSpacing = 10 };
        codegenTopRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.1, GridUnitType.Star) });
        codegenTopRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.9, GridUnitType.Star) });

        _codegenLangCombo = new ComboBox
        {
            Header = "Target Language",
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        _codegenLangCombo.Items.Add(new ComboBoxItem { Content = CodegenLanguage.CSharp.GetDisplayName(), Tag = CodegenLanguage.CSharp });
        _codegenLangCombo.Items.Add(new ComboBoxItem { Content = CodegenLanguage.TypeScript.GetDisplayName(), Tag = CodegenLanguage.TypeScript });
        _codegenLangCombo.Items.Add(new ComboBoxItem { Content = CodegenLanguage.Zod.GetDisplayName(), Tag = CodegenLanguage.Zod });
        _codegenLangCombo.Items.Add(new ComboBoxItem { Content = CodegenLanguage.PythonPydantic.GetDisplayName(), Tag = CodegenLanguage.PythonPydantic });
        _codegenLangCombo.SelectedIndex = 0;
        _codegenLangCombo.SelectionChanged += (_, _) => RefreshCodegenOutput();
        SetColumn(_codegenLangCombo, 0);
        codegenTopRow.Children.Add(_codegenLangCombo);

        _codegenTypeNameBox = new TextBox
        {
            Header = "Root Type Name",
            PlaceholderText = "Auto from Schema Title"
        };
        _codegenTypeNameBox.TextChanged += (_, _) => RefreshCodegenOutput();
        SetColumn(_codegenTypeNameBox, 1);
        codegenTopRow.Children.Add(_codegenTypeNameBox);
        codegenControlsStack.Children.Add(codegenTopRow);

        _codegenCSharpOptionsPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 12,
            VerticalAlignment = VerticalAlignment.Center
        };
        _codegenNamespaceBox = new TextBox
        {
            Header = "C# Namespace",
            Text = "Generated.Schemas",
            MinWidth = 210
        };
        _codegenNamespaceBox.TextChanged += (_, _) => RefreshCodegenOutput();
        _codegenCSharpOptionsPanel.Children.Add(_codegenNamespaceBox);

        _codegenUseRecordsCheck = new CheckBox
        {
            Content = "Use C# records",
            IsChecked = true,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 0, 4),
            MinWidth = 0
        };
        _codegenUseRecordsCheck.Checked += (_, _) => RefreshCodegenOutput();
        _codegenUseRecordsCheck.Unchecked += (_, _) => RefreshCodegenOutput();
        _codegenCSharpOptionsPanel.Children.Add(_codegenUseRecordsCheck);
        codegenControlsStack.Children.Add(_codegenCSharpOptionsPanel);

        codegenControlsCard.Child = codegenControlsStack;
        SetRow(codegenControlsCard, 0);
        codegenPanel.Children.Add(codegenControlsCard);

        var codegenActionBar = new Grid();
        codegenActionBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        codegenActionBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _codegenStatsText = new TextBlock
        {
            Text = "0 lines",
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center
        };
        _secondaryTextBlocks.Add(_codegenStatsText);
        SetColumn(_codegenStatsText, 0);
        codegenActionBar.Children.Add(_codegenStatsText);

        var codegenBtns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        Button copyCodeBtn = WinUiThemeHelper.MakeIconTextButton("\uE8C8", "Copy Code", accent: true, tooltip: "Copy generated code to clipboard");
        copyCodeBtn.Click += (_, _) => CopyGeneratedCodeToClipboard();
        codegenBtns.Children.Add(copyCodeBtn);

        Button saveCodeBtn = WinUiThemeHelper.MakeIconTextButton("\uE74E", "Save to File...", tooltip: "Save generated code to disk");
        saveCodeBtn.Click += async (_, _) => await SaveGeneratedCodeToFileAsync();
        codegenBtns.Children.Add(saveCodeBtn);

        SetColumn(codegenBtns, 1);
        codegenActionBar.Children.Add(codegenBtns);
        SetRow(codegenActionBar, 1);
        codegenPanel.Children.Add(codegenActionBar);

        _codegenOutputBox = CreateCodeEditorTextBox("Generated code will appear here...");
        _codegenOutputBox.IsReadOnly = true;
        SetRow(_codegenOutputBox, 2);
        codegenPanel.Children.Add(_codegenOutputBox);

        RegisterModeTab(modeRow, modeHost, WorkspaceMode.Codegen, "\uE943", "Codegen", "Generate C#, TypeScript, Zod, or Python Pydantic", codegenPanel);

        // ---------- MODE 5: MOCK DATA GENERATOR ----------
        var mockPanel = new Grid
        {
            Padding = new Thickness(12),
            RowSpacing = 10,
            Visibility = Visibility.Collapsed
        };
        mockPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        mockPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        mockPanel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var mockControlsCard = new Border
        {
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 10, 12, 10)
        };
        _surfaceBorders.Add(mockControlsCard);

        var mockControlsStack = new StackPanel { Spacing = 8 };

        var mockInputsRow = new Grid { ColumnSpacing = 10 };
        mockInputsRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.7, GridUnitType.Star) });
        mockInputsRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.3, GridUnitType.Star) });

        _mockCountCombo = new ComboBox
        {
            Header = "Records",
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        foreach (int countVal in new[] { 1, 2, 3, 5, 10, 20 })
        {
            _mockCountCombo.Items.Add(new ComboBoxItem
            {
                Content = countVal == 1 ? "1 (Single object)" : $"{countVal} (Array of {countVal})",
                Tag = countVal
            });
        }
        _mockCountCombo.SelectedIndex = 0;
        SetColumn(_mockCountCombo, 0);
        mockInputsRow.Children.Add(_mockCountCombo);

        _mockSeedBox = new TextBox
        {
            Header = "Seed (optional)",
            PlaceholderText = "Random (or integer e.g. 42)"
        };
        SetColumn(_mockSeedBox, 1);
        mockInputsRow.Children.Add(_mockSeedBox);
        mockControlsStack.Children.Add(mockInputsRow);

        var mockChecksRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16 };
        _mockIncludeOptionalCheck = new CheckBox { Content = "Include optional properties", IsChecked = true, MinWidth = 0 };
        _mockPreferExamplesCheck = new CheckBox { Content = "Prefer examples & defaults", IsChecked = true, MinWidth = 0 };
        mockChecksRow.Children.Add(_mockIncludeOptionalCheck);
        mockChecksRow.Children.Add(_mockPreferExamplesCheck);
        mockControlsStack.Children.Add(mockChecksRow);

        var mockBtnsRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        Button genMockBtn = WinUiThemeHelper.MakeIconTextButton("\uE8B1", "Generate Mock JSON", accent: true, tooltip: "Synthesize realistic JSON matching this schema");
        genMockBtn.Click += (_, _) => RunMockDataGeneration();
        mockBtnsRow.Children.Add(genMockBtn);

        Button validateMockBtn = WinUiThemeHelper.MakeIconTextButton("\uE73E", "Validate Generated Data", tooltip: "Validate generated mock JSON against active schema");
        validateMockBtn.Click += (_, _) => ValidateGeneratedMockData();
        mockBtnsRow.Children.Add(validateMockBtn);

        Button copyMockBtn = WinUiThemeHelper.MakeIconTextButton("\uE8C8", "Copy", tooltip: "Copy mock JSON to clipboard");
        copyMockBtn.Click += (_, _) => CopyMockDataToClipboard();
        mockBtnsRow.Children.Add(copyMockBtn);

        Button saveMockBtn = WinUiThemeHelper.MakeIconTextButton("\uE74E", "Save", tooltip: "Save mock JSON to file");
        saveMockBtn.Click += async (_, _) => await SaveMockJsonToFileAsync();
        mockBtnsRow.Children.Add(saveMockBtn);

        mockControlsStack.Children.Add(mockBtnsRow);
        mockControlsCard.Child = mockControlsStack;
        SetRow(mockControlsCard, 0);
        mockPanel.Children.Add(mockControlsCard);

        _mockInfoBar = new InfoBar
        {
            IsOpen = false,
            IsClosable = true
        };
        SetRow(_mockInfoBar, 1);
        mockPanel.Children.Add(_mockInfoBar);

        _mockOutputBox = CreateCodeEditorTextBox("Click 'Generate Mock JSON' to create realistic sample payloads...");
        SetRow(_mockOutputBox, 2);
        mockPanel.Children.Add(_mockOutputBox);

        RegisterModeTab(modeRow, modeHost, WorkspaceMode.MockData, "\uE8B1", "Mock Data", "Generate Realistic Mock JSON from Schema", mockPanel);

        // ---------- MODE 6: SCHEMA DIFF & BREAKING-CHANGE ANALYZER ----------
        var diffPanel = new Grid
        {
            Padding = new Thickness(12),
            RowSpacing = 8,
            Visibility = Visibility.Collapsed
        };
        diffPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        diffPanel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(0.42, GridUnitType.Star), MinHeight = 130 });
        diffPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        diffPanel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(0.58, GridUnitType.Star), MinHeight = 150 });

        var diffToolbar = new Grid { ColumnSpacing = 8 };
        diffToolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        diffToolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var diffTitle = new TextBlock
        {
            Text = "Baseline Schema (v1) vs Active Schema (v2)",
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        SetColumn(diffTitle, 0);
        diffToolbar.Children.Add(diffTitle);

        var diffActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
        Button snapshotBtn = WinUiThemeHelper.MakeIconTextButton("\uE722", "Snapshot Active", tooltip: "Capture current live schema as Baseline v1");
        snapshotBtn.Click += (_, _) => SnapshotCurrentAsBaseline();
        diffActions.Children.Add(snapshotBtn);

        Button loadBaseBtn = WinUiThemeHelper.MakeIconTextButton("\uE8E5", "Load v1...", tooltip: "Load Baseline Schema v1 from file");
        loadBaseBtn.Click += async (_, _) => await LoadBaselineSchemaFromFileAsync();
        diffActions.Children.Add(loadBaseBtn);

        Button runDiffBtn = WinUiThemeHelper.MakeIconTextButton("\uE8AB", "Compare", accent: true, tooltip: "Analyze breaking & non-breaking changes");
        runDiffBtn.Click += (_, _) => RunSchemaDiff();
        diffActions.Children.Add(runDiffBtn);

        SetColumn(diffActions, 1);
        diffToolbar.Children.Add(diffActions);
        SetRow(diffToolbar, 0);
        diffPanel.Children.Add(diffToolbar);

        _diffBaselineBox = CreateCodeEditorTextBox("Paste Baseline Schema (v1) JSON here, load a .schema.json file, or click 'Snapshot Active'...");
        SetRow(_diffBaselineBox, 1);
        diffPanel.Children.Add(_diffBaselineBox);

        var diffStatusStack = new StackPanel { Spacing = 6 };
        var diffBadgesRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };

        _diffBreakingText = new TextBlock { Text = "Breaking: 0", FontSize = 11.5, FontWeight = FontWeights.SemiBold };
        _diffBreakingBadge = new Border
        {
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(8, 3, 8, 3),
            BorderThickness = new Thickness(1),
            Child = _diffBreakingText
        };
        diffBadgesRow.Children.Add(_diffBreakingBadge);

        _diffNonBreakingText = new TextBlock { Text = "Non-Breaking: 0", FontSize = 11.5, FontWeight = FontWeights.SemiBold };
        _diffNonBreakingBadge = new Border
        {
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(8, 3, 8, 3),
            BorderThickness = new Thickness(1),
            Child = _diffNonBreakingText
        };
        diffBadgesRow.Children.Add(_diffNonBreakingBadge);
        diffStatusStack.Children.Add(diffBadgesRow);

        _diffSummaryBar = new InfoBar
        {
            IsOpen = false,
            IsClosable = false
        };
        diffStatusStack.Children.Add(_diffSummaryBar);
        SetRow(diffStatusStack, 2);
        diffPanel.Children.Add(diffStatusStack);

        var diffListCard = new Border
        {
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1)
        };
        _surfaceBorders.Add(diffListCard);

        _diffChangesList = new ListView
        {
            SelectionMode = ListViewSelectionMode.None,
            Padding = new Thickness(6)
        };
        diffListCard.Child = _diffChangesList;
        SetRow(diffListCard, 3);
        diffPanel.Children.Add(diffListCard);

        RegisterModeTab(modeRow, modeHost, WorkspaceMode.SchemaDiff, "\uE8AB", "Diff", "Schema Diff & Breaking-Change Analyzer", diffPanel);

        SetColumn(leftGrid, 0);
        mainSplit.Children.Add(leftGrid);

        // ---------- SPLITTER ----------
        _verticalSplitter = new Border { Width = 1 };
        SetColumn(_verticalSplitter, 1);
        mainSplit.Children.Add(_verticalSplitter);

        // ---------- RIGHT PANE: LIVE GENERATED JSON SCHEMA ----------
        var rightGrid = new Grid();
        rightGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        rightGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        rightGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        _rightPaneHeaderBorder = new Border
        {
            Padding = new Thickness(12, 8, 12, 8),
            BorderThickness = new Thickness(0, 0, 0, 1)
        };

        var rightHeaderStack = new StackPanel { Spacing = 8 };

        var rightTopRow = new Grid();
        rightTopRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        rightTopRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var rightTitleGroup = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center
        };
        rightTitleGroup.Children.Add(new TextBlock
        {
            Text = "Generated JSON Schema",
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        });

        _manualEditIndicator = new TextBlock
        {
            Text = "(edited)",
            FontSize = 11.5,
            FontStyle = Windows.UI.Text.FontStyle.Italic,
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed
        };
        rightTitleGroup.Children.Add(_manualEditIndicator);
        SetColumn(rightTitleGroup, 0);
        rightTopRow.Children.Add(rightTitleGroup);

        _schemaStatsText = new TextBlock
        {
            Text = "0 props • 0 lines",
            FontSize = 11,
            FontWeight = FontWeights.SemiBold
        };
        _schemaStatsBadge = new Border
        {
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(7, 2, 7, 2),
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            Child = _schemaStatsText
        };
        SetColumn(_schemaStatsBadge, 1);
        rightTopRow.Children.Add(_schemaStatsBadge);
        rightHeaderStack.Children.Add(rightTopRow);

        var rightActionRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        Button rightCopyBtn = WinUiThemeHelper.MakeIconTextButton("\uE8C8", "Copy", tooltip: "Copy schema JSON");
        rightCopyBtn.Click += (_, _) => CopySchemaToClipboard();
        rightActionRow.Children.Add(rightCopyBtn);

        Button rightSaveBtn = WinUiThemeHelper.MakeIconTextButton("\uE74E", "Save", tooltip: "Save schema as .schema.json");
        rightSaveBtn.Click += async (_, _) => await SaveSchemaToFileAsync();
        rightActionRow.Children.Add(rightSaveBtn);

        Button parseBackBtn = WinUiThemeHelper.MakeIconTextButton("\uE72C", "Parse Edited Schema → Builder", tooltip: "Parse edits made in this schema editor back into the Visual Builder");
        parseBackBtn.Click += (_, _) => ParseEditedSchemaBackToBuilder();
        rightActionRow.Children.Add(parseBackBtn);

        rightHeaderStack.Children.Add(rightActionRow);
        _rightPaneHeaderBorder.Child = rightHeaderStack;
        SetRow(_rightPaneHeaderBorder, 0);
        rightGrid.Children.Add(_rightPaneHeaderBorder);

        _schemaParseInfoBar = new InfoBar
        {
            IsOpen = false,
            IsClosable = true,
            Margin = new Thickness(12, 8, 12, 0)
        };
        SetRow(_schemaParseInfoBar, 1);
        rightGrid.Children.Add(_schemaParseInfoBar);

        _schemaOutputBox = CreateCodeEditorTextBox("Generated JSON Schema will appear here...");
        _schemaOutputBox.Margin = new Thickness(12);
        _schemaOutputBox.TextChanged += OnSchemaOutputManualChanged;
        SetRow(_schemaOutputBox, 2);
        rightGrid.Children.Add(_schemaOutputBox);

        SetColumn(rightGrid, 2);
        mainSplit.Children.Add(rightGrid);

        SetRow(mainSplit, 1);
        Children.Add(mainSplit);

        // Initial state sync
        SetDraftComboVisual(_draft);
        RefreshAllViewsFromModel();
        ApplyThemeColors();
        UpdateModeVisuals();
        ActualThemeChanged += (_, _) =>
        {
            ApplyThemeColors();
            RebuildSchemaTree();
            UpdateModeVisuals();
        };
    }

    public SchemaDraft CurrentDraft => _draft;
    public int RootPropertyCount => _rootNode.Properties.Count;

    public void SetDraft(SchemaDraft draft)
    {
        if (_draft == draft)
        {
            return;
        }

        _draft = draft;
        SetDraftComboVisual(draft);
        RefreshSchemaOutputAndStats();
    }

    public void SwitchMode(WorkspaceMode mode)
    {
        _currentMode = mode;
        foreach ((WorkspaceMode m, var entry) in _modeTabs)
        {
            entry.Panel.Visibility = m == mode ? Visibility.Visible : Visibility.Collapsed;
        }

        if (mode == WorkspaceMode.ValidateJson &&
            string.IsNullOrWhiteSpace(_validateJsonBox.Text) &&
            !string.IsNullOrWhiteSpace(_sampleJsonBox.Text))
        {
            _validateJsonBox.Text = _sampleJsonBox.Text;
        }
        else if (mode == WorkspaceMode.Codegen)
        {
            RefreshCodegenOutput();
        }
        else if (mode == WorkspaceMode.MockData && string.IsNullOrWhiteSpace(_mockOutputBox.Text))
        {
            RunMockDataGeneration();
        }
        else if (mode == WorkspaceMode.SchemaDiff && string.IsNullOrWhiteSpace(_diffBaselineBox.Text))
        {
            _diffBaselineBox.Text = _schemaOutputBox.Text;
        }

        UpdateModeVisuals();
    }

    public void LoadFromTemplate(SchemaTemplate template)
    {
        _draft = template.DefaultDraft;
        SetDraftComboVisual(_draft);
        _isUpdatingUi = true;
        _titleBox.Text = template.Name;
        _isUpdatingUi = false;

        _sampleJsonBox.Text = template.SampleJson;
        _validateJsonBox.Text = template.SampleJson;

        if (string.Equals(template.Id, "blank-object", StringComparison.OrdinalIgnoreCase))
        {
            _rootNode = new SchemaNode
            {
                Title = "New Schema",
                Type = SchemaTypes.Object
            };
            ResetSelectionToRoot();
            RefreshAllViewsFromModel();
            SwitchMode(WorkspaceMode.VisualBuilder);
        }
        else
        {
            RunInferenceFromSample(showNotification: false);
            SwitchMode(WorkspaceMode.GenerateFromSample);
        }
    }

    public void LoadFromSampleJson(string sampleJson, string? title = null, bool runInference = true)
    {
        if (!string.IsNullOrWhiteSpace(title))
        {
            _isUpdatingUi = true;
            _titleBox.Text = title;
            _isUpdatingUi = false;
        }

        string formatted = sampleJson;
        try
        {
            formatted = JsonUtility.FormatJson(sampleJson);
        }
        catch
        {
            // Keep raw text so user can fix invalid JSON in editor.
        }

        _sampleJsonBox.Text = formatted;
        _validateJsonBox.Text = formatted;

        if (runInference)
        {
            RunInferenceFromSample(showNotification: false);
        }

        SwitchMode(WorkspaceMode.GenerateFromSample);
    }

    public void LoadFromSchemaJson(string schemaJson, string? fallbackTitle = null)
    {
        try
        {
            ParsedSchemaResult parsed = _parser.Parse(schemaJson);
            _rootNode = parsed.Root;
            _draft = parsed.Draft;

            if (string.IsNullOrWhiteSpace(_rootNode.Title) && !string.IsNullOrWhiteSpace(fallbackTitle))
            {
                _rootNode.Title = fallbackTitle;
            }

            ResetSelectionToRoot();
            SetDraftComboVisual(_draft);
            RefreshAllViewsFromModel();
            SwitchMode(WorkspaceMode.VisualBuilder);

            _schemaParseInfoBar.Severity = InfoBarSeverity.Success;
            _schemaParseInfoBar.Title = "Schema imported";
            _schemaParseInfoBar.Message = $"Loaded {_rootNode.CountAllProperties()} property node(s) and {_rootNode.Definitions.Count} $defs ({_draft.GetDisplayName()}).";
            _schemaParseInfoBar.IsOpen = true;
        }
        catch (Exception ex)
        {
            _schemaParseInfoBar.Severity = InfoBarSeverity.Error;
            _schemaParseInfoBar.Title = "Failed to parse JSON Schema";
            _schemaParseInfoBar.Message = ex.Message;
            _schemaParseInfoBar.IsOpen = true;
            _context.Workbench.ShowNotification("Schema Import Failed", ex.Message, NotificationLevel.Error);
        }
    }

    public void RunValidation(bool useSampleIfEmpty = false)
    {
        if (useSampleIfEmpty && string.IsNullOrWhiteSpace(_validateJsonBox.Text) && !string.IsNullOrWhiteSpace(_sampleJsonBox.Text))
        {
            _validateJsonBox.Text = _sampleJsonBox.Text;
        }

        string payload = _validateJsonBox.Text;
        SchemaValidationResult result = _schemaManuallyEdited
            ? _validator.Validate(payload, _schemaOutputBox.Text)
            : _validator.Validate(payload, _rootNode);

        _validationIssuesList.Items.Clear();

        if (result.IsValid)
        {
            _validateInfoBar.Severity = InfoBarSeverity.Success;
            _validateInfoBar.Title = "Validation Passed";
            _validateInfoBar.Message = $"JSON payload conforms to the active {_draft.GetDisplayName()} schema with 0 issues.";
            _validateInfoBar.IsOpen = true;

            var passRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                Padding = new Thickness(8, 10, 8, 10)
            };
            FontIcon checkIcon = WinUiThemeHelper.MakeIcon("\uE73E", 15);
            checkIcon.Foreground = WinUiThemeHelper.SuccessBrush(this);
            passRow.Children.Add(checkIcon);
            passRow.Children.Add(new TextBlock
            {
                Text = "All constraints, types, required properties, $refs, and formats passed.",
                FontSize = 12.5,
                VerticalAlignment = VerticalAlignment.Center
            });
            _validationIssuesList.Items.Add(new ListViewItem { Content = passRow });
        }
        else
        {
            _validateInfoBar.Severity = InfoBarSeverity.Error;
            _validateInfoBar.Title = $"Validation Failed ({result.Issues.Count} issue{(result.Issues.Count == 1 ? "" : "s")})";
            _validateInfoBar.Message = "Review the paths and rules listed below.";
            _validateInfoBar.IsOpen = true;

            foreach (SchemaValidationIssue issue in result.Issues)
            {
                _validationIssuesList.Items.Add(BuildValidationIssueItem(issue));
            }
        }
    }

    public void RunMockDataGeneration()
    {
        try
        {
            int count = _mockCountCombo.SelectedItem is ComboBoxItem ci && ci.Tag is int c ? c : 1;
            int? seed = TryParseNullableInt(_mockSeedBox.Text);

            var options = new MockGenerationOptions
            {
                RecordCount = count,
                Seed = seed,
                IncludeOptionalProperties = _mockIncludeOptionalCheck.IsChecked == true,
                PreferExamplesAndDefaults = _mockPreferExamplesCheck.IsChecked == true,
                Indented = true
            };

            string mockJson = _schemaManuallyEdited
                ? _mockGenerator.GenerateFromSchemaJson(_schemaOutputBox.Text, options)
                : _mockGenerator.Generate(_rootNode, options);

            _mockOutputBox.Text = mockJson;
            int lines = JsonUtility.CountLines(mockJson);
            string seedNote = seed.HasValue ? $"seed {seed.Value}" : "random seed";

            _mockInfoBar.Severity = InfoBarSeverity.Informational;
            _mockInfoBar.Title = "Mock Data Generated";
            _mockInfoBar.Message = $"Generated {count} record{(count == 1 ? "" : "s")} ({seedNote}, {lines} lines). Click 'Validate Generated Data' to verify.";
            _mockInfoBar.IsOpen = true;
        }
        catch (Exception ex)
        {
            _mockInfoBar.Severity = InfoBarSeverity.Error;
            _mockInfoBar.Title = "Mock Generation Failed";
            _mockInfoBar.Message = ex.Message;
            _mockInfoBar.IsOpen = true;
        }
    }

    // ============================================================
    // CODEGEN, MOCK VALIDATION, & SCHEMA DIFF LOGIC
    // ============================================================

    private void RefreshCodegenOutput()
    {
        CodegenLanguage lang = GetSelectedCodegenLanguage();
        _codegenCSharpOptionsPanel.Visibility = lang == CodegenLanguage.CSharp ? Visibility.Visible : Visibility.Collapsed;

        try
        {
            SchemaNode activeNode = _schemaManuallyEdited ? _parser.ParseNode(_schemaOutputBox.Text) : _rootNode;
            var opts = new CodegenOptions
            {
                Language = lang,
                RootTypeName = NullIfWhiteSpace(_codegenTypeNameBox.Text) ?? activeNode.Title,
                Namespace = NullIfWhiteSpace(_codegenNamespaceBox.Text) ?? "Generated.Schemas",
                UseCSharpRecords = _codegenUseRecordsCheck.IsChecked == true
            };

            string generated = _codeGenerator.Generate(activeNode, opts);
            _codegenOutputBox.Text = generated;
            int lines = JsonUtility.CountLines(generated);
            _codegenStatsText.Text = $"{lang.GetDisplayName()} • {lines} lines";
        }
        catch (Exception ex)
        {
            _codegenOutputBox.Text = $"// Could not generate code: {ex.Message}";
            _codegenStatsText.Text = "Generation error";
        }
    }

    private CodegenLanguage GetSelectedCodegenLanguage() =>
        _codegenLangCombo.SelectedItem is ComboBoxItem item && item.Tag is CodegenLanguage lang
            ? lang
            : CodegenLanguage.CSharp;

    private void ValidateGeneratedMockData()
    {
        string text = _mockOutputBox.Text;
        if (string.IsNullOrWhiteSpace(text))
        {
            RunMockDataGeneration();
            text = _mockOutputBox.Text;
        }

        try
        {
            SchemaNode schema = _schemaManuallyEdited ? _parser.ParseNode(_schemaOutputBox.Text) : _rootNode;
            using JsonDocument doc = JsonDocument.Parse(text);

            int totalRecords = 1;
            int failedRecords = 0;
            int totalIssues = 0;
            string? firstError = null;

            if (doc.RootElement.ValueKind == JsonValueKind.Array && !string.Equals(schema.Type, SchemaTypes.Array, StringComparison.Ordinal))
            {
                totalRecords = doc.RootElement.GetArrayLength();
                foreach (JsonElement item in doc.RootElement.EnumerateArray())
                {
                    SchemaValidationResult res = _validator.Validate(item.GetRawText(), schema);
                    if (!res.IsValid)
                    {
                        failedRecords++;
                        totalIssues += res.Issues.Count;
                        firstError ??= $"{res.Issues[0].Path}: {res.Issues[0].Message}";
                    }
                }
            }
            else
            {
                SchemaValidationResult res = _validator.Validate(text, schema);
                if (!res.IsValid)
                {
                    failedRecords = 1;
                    totalIssues = res.Issues.Count;
                    firstError = $"{res.Issues[0].Path}: {res.Issues[0].Message}";
                }
            }

            if (failedRecords == 0)
            {
                _mockInfoBar.Severity = InfoBarSeverity.Success;
                _mockInfoBar.Title = "Mock Data Validated";
                _mockInfoBar.Message = $"{totalRecords}/{totalRecords} generated record{(totalRecords == 1 ? "" : "s")} passed schema validation with 0 issues.";
            }
            else
            {
                _mockInfoBar.Severity = InfoBarSeverity.Warning;
                _mockInfoBar.Title = $"Validation found {totalIssues} issue(s) across {failedRecords}/{totalRecords} record(s)";
                _mockInfoBar.Message = firstError ?? "Check schema constraints such as custom regex patterns.";
            }
            _mockInfoBar.IsOpen = true;
        }
        catch (Exception ex)
        {
            _mockInfoBar.Severity = InfoBarSeverity.Error;
            _mockInfoBar.Title = "Validation Error";
            _mockInfoBar.Message = ex.Message;
            _mockInfoBar.IsOpen = true;
        }
    }

    private void SnapshotCurrentAsBaseline()
    {
        _diffBaselineBox.Text = _schemaOutputBox.Text;
        RunSchemaDiff();
        _context.Workbench.ShowNotification("Baseline Captured", "Active schema snapshotted as Baseline v1.", NotificationLevel.Info);
    }

    private void RunSchemaDiff()
    {
        _diffChangesList.Items.Clear();

        if (string.IsNullOrWhiteSpace(_diffBaselineBox.Text))
        {
            _diffSummaryBar.Severity = InfoBarSeverity.Warning;
            _diffSummaryBar.Title = "Baseline Schema (v1) required";
            _diffSummaryBar.Message = "Paste a Baseline Schema v1, load a file, or click 'Snapshot Active' first.";
            _diffSummaryBar.IsOpen = true;
            return;
        }

        try
        {
            SchemaDiffResult result = _differ.Diff(_diffBaselineBox.Text, _schemaOutputBox.Text);
            _diffBreakingText.Text = $"Breaking: {result.BreakingCount}";
            _diffNonBreakingText.Text = $"Non-Breaking: {result.NonBreakingCount}";

            if (result.IsIdentical)
            {
                _diffSummaryBar.Severity = InfoBarSeverity.Success;
                _diffSummaryBar.Title = "Schemas Are Identical";
                _diffSummaryBar.Message = "No structural, type, constraint, or metadata differences detected.";
                _diffSummaryBar.IsOpen = true;

                var emptyRow = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 8,
                    Padding = new Thickness(8, 10, 8, 10)
                };
                FontIcon okIcon = WinUiThemeHelper.MakeIcon("\uE73E", 15);
                okIcon.Foreground = WinUiThemeHelper.SuccessBrush(this);
                emptyRow.Children.Add(okIcon);
                emptyRow.Children.Add(new TextBlock
                {
                    Text = "Baseline v1 and Active Schema v2 match completely. Edit the schema to analyze changes.",
                    FontSize = 12,
                    TextWrapping = TextWrapping.Wrap
                });
                _diffChangesList.Items.Add(new ListViewItem { Content = emptyRow });
                return;
            }

            if (result.HasBreakingChanges)
            {
                _diffSummaryBar.Severity = InfoBarSeverity.Error;
                _diffSummaryBar.Title = $"{result.BreakingCount} Breaking Change{(result.BreakingCount == 1 ? "" : "s")} Detected";
                _diffSummaryBar.Message = $"{result.Changes.Count} total change(s) ({result.BreakingCount} breaking, {result.NonBreakingCount} non-breaking).";
            }
            else
            {
                _diffSummaryBar.Severity = InfoBarSeverity.Success;
                _diffSummaryBar.Title = "Backward-Compatible (0 Breaking Changes)";
                _diffSummaryBar.Message = $"{result.NonBreakingCount} non-breaking / additive change(s) found.";
            }
            _diffSummaryBar.IsOpen = true;

            foreach (SchemaDiffChange change in result.Changes)
            {
                _diffChangesList.Items.Add(BuildDiffChangeItem(change));
            }
        }
        catch (Exception ex)
        {
            _diffSummaryBar.Severity = InfoBarSeverity.Error;
            _diffSummaryBar.Title = "Schema Diff Failed";
            _diffSummaryBar.Message = ex.Message;
            _diffSummaryBar.IsOpen = true;
        }
    }

    private ListViewItem BuildDiffChangeItem(SchemaDiffChange change)
    {
        bool isBreaking = change.Severity == SchemaChangeSeverity.Breaking;
        Brush severityBrush = isBreaking ? WinUiThemeHelper.ErrorBrush(this) : WinUiThemeHelper.SuccessBrush(this);

        var container = new StackPanel
        {
            Spacing = 4,
            Padding = new Thickness(6, 6, 6, 6)
        };

        var header = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center
        };

        header.Children.Add(WinUiThemeHelper.MakePillBadge(isBreaking ? "BREAKING" : "NON-BREAKING", this, severityBrush));
        header.Children.Add(new TextBlock
        {
            Text = change.Path,
            FontFamily = WinUiThemeHelper.MonospaceFont,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        });
        header.Children.Add(WinUiThemeHelper.MakePillBadge(change.Kind.ToString(), this));
        container.Children.Add(header);

        container.Children.Add(new TextBlock
        {
            Text = change.Summary,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Foreground = WinUiThemeHelper.SecondaryText(this)
        });

        if (!string.IsNullOrEmpty(change.BaselineValue) || !string.IsNullOrEmpty(change.CandidateValue))
        {
            container.Children.Add(new TextBlock
            {
                Text = $"{change.BaselineValue ?? "(none)"}  →  {change.CandidateValue ?? "(none)"}",
                FontFamily = WinUiThemeHelper.MonospaceFont,
                FontSize = 11,
                Foreground = severityBrush
            });
        }

        return new ListViewItem
        {
            Content = container,
            HorizontalContentAlignment = HorizontalAlignment.Stretch
        };
    }

    // ============================================================
    // INFERENCE & SCHEMA PARSING
    // ============================================================

    private void RunInferenceFromSample(bool showNotification)
    {
        string rawJson = _sampleJsonBox.Text;
        if (string.IsNullOrWhiteSpace(rawJson))
        {
            _generateInfoBar.Severity = InfoBarSeverity.Warning;
            _generateInfoBar.Title = "Sample JSON required";
            _generateInfoBar.Message = "Paste valid JSON or load a .json file to generate a schema.";
            _generateInfoBar.IsOpen = true;
            return;
        }

        try
        {
            var options = new SchemaInferenceOptions
            {
                Draft = _draft,
                Title = string.IsNullOrWhiteSpace(_titleBox.Text) ? null : _titleBox.Text.Trim(),
                RequireAllProperties = _optRequireAll.IsChecked == true,
                InferFormats = _optInferFormats.IsChecked == true,
                DisallowAdditionalProperties = _optDisallowAdditional.IsChecked == true,
                IncludeExamples = _optIncludeExamples.IsChecked == true,
                MergeArrayObjectSchemas = _optMergeArrayObjects.IsChecked == true
            };

            _rootNode = _inferrer.Infer(rawJson, options);
            ResetSelectionToRoot();
            RefreshAllViewsFromModel();

            int rootCount = _rootNode.Properties.Count;
            int totalCount = _rootNode.CountAllProperties();
            string summary = $"Generated {_draft.GetDisplayName()} schema with {rootCount} root propert{(rootCount == 1 ? "y" : "ies")} ({totalCount} total).";

            _generateInfoBar.Severity = InfoBarSeverity.Success;
            _generateInfoBar.Title = "Schema Generated";
            _generateInfoBar.Message = summary;
            _generateInfoBar.IsOpen = true;

            if (showNotification)
            {
                _context.Workbench.ShowNotification("JSON Schema Generated", summary, NotificationLevel.Success);
            }
        }
        catch (Exception ex)
        {
            _generateInfoBar.Severity = InfoBarSeverity.Error;
            _generateInfoBar.Title = "Invalid Sample JSON";
            _generateInfoBar.Message = ex.Message;
            _generateInfoBar.IsOpen = true;
        }
    }

    private void ParseEditedSchemaBackToBuilder()
    {
        string schemaText = _schemaOutputBox.Text;
        try
        {
            ParsedSchemaResult parsed = _parser.Parse(schemaText);
            _rootNode = parsed.Root;
            _draft = parsed.Draft;
            ResetSelectionToRoot();

            SetDraftComboVisual(_draft);
            RefreshAllViewsFromModel();

            _schemaParseInfoBar.Severity = InfoBarSeverity.Success;
            _schemaParseInfoBar.Title = "Synced to Visual Builder";
            _schemaParseInfoBar.Message = $"Parsed {_rootNode.CountAllProperties()} property node(s) and {_rootNode.Definitions.Count} $defs ({_draft.GetDisplayName()}).";
            _schemaParseInfoBar.IsOpen = true;

            _context.Workbench.ShowNotification("Schema Synced", "Edited JSON Schema parsed back into Visual Builder.", NotificationLevel.Success);
        }
        catch (Exception ex)
        {
            _schemaParseInfoBar.Severity = InfoBarSeverity.Error;
            _schemaParseInfoBar.Title = "Cannot Parse Schema";
            _schemaParseInfoBar.Message = ex.Message;
            _schemaParseInfoBar.IsOpen = true;
        }
    }

    private void ResetSelectionToRoot()
    {
        _selectedNode = _rootNode;
        _selectedParent = null;
        _selectedIsArrayItems = false;
        _selectedIsDefinition = false;
        _selectedDefinitionKey = null;
        _collapsedNodes.Clear();
    }

    // ============================================================
    // VISUAL TREE & PROPERTY INSPECTOR (WITH $defs / $ref)
    // ============================================================

    private void RefreshAllViewsFromModel()
    {
        _isUpdatingUi = true;
        try
        {
            _titleBox.Text = _rootNode.Title ?? string.Empty;
        }
        finally
        {
            _isUpdatingUi = false;
        }

        RebuildSchemaTree();
        PopulateInspectorForSelectedNode();
        RefreshSchemaOutputAndStats();
    }

    private void RebuildSchemaTree()
    {
        _isUpdatingUi = true;
        try
        {
            _defsBadgeText.Text = $"$defs: {_rootNode.Definitions.Count}";

            var entries = new List<TreeRowEntry>();
            CollectTreeEntries(_rootNode, parent: null, depth: 0, path: "$", isRoot: true, isArrayItems: false, isDef: false, defKey: null, entries);

            foreach ((string defName, SchemaNode defNode) in _rootNode.Definitions)
            {
                CollectTreeEntries(defNode, parent: _rootNode, depth: 0, path: $"#/$defs/{defName}", isRoot: false, isArrayItems: false, isDef: true, defKey: defName, entries);
            }

            _schemaTreeList.Items.Clear();
            int selectedIndex = -1;

            for (int i = 0; i < entries.Count; i++)
            {
                TreeRowEntry entry = entries[i];
                var item = new ListViewItem
                {
                    Tag = entry,
                    Padding = new Thickness(4, 2, 6, 2),
                    MinHeight = 30,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    Content = BuildTreeRowContent(entry)
                };
                _schemaTreeList.Items.Add(item);

                if (ReferenceEquals(entry.Node, _selectedNode))
                {
                    selectedIndex = i;
                    _selectedParent = entry.Parent;
                    _selectedIsArrayItems = entry.IsArrayItems;
                    _selectedIsDefinition = entry.IsDefinition;
                    _selectedDefinitionKey = entry.DefinitionKey;
                }
            }

            if (selectedIndex < 0 && entries.Count > 0)
            {
                selectedIndex = 0;
                _selectedNode = entries[0].Node;
                _selectedParent = null;
                _selectedIsArrayItems = false;
                _selectedIsDefinition = false;
                _selectedDefinitionKey = null;
            }

            _schemaTreeList.SelectedIndex = selectedIndex;
            UpdateTreeToolbarButtons();
        }
        finally
        {
            _isUpdatingUi = false;
        }
    }

    private void CollectTreeEntries(
        SchemaNode node,
        SchemaNode? parent,
        int depth,
        string path,
        bool isRoot,
        bool isArrayItems,
        bool isDef,
        string? defKey,
        List<TreeRowEntry> output)
    {
        output.Add(new TreeRowEntry(node, parent, depth, path, isRoot, isArrayItems, isDef, defKey));

        if (_collapsedNodes.Contains(node) || !string.IsNullOrWhiteSpace(node.Ref))
        {
            return;
        }

        if (string.Equals(node.Type, SchemaTypes.Object, StringComparison.Ordinal))
        {
            foreach (SchemaNode child in node.Properties)
            {
                string childPath = string.IsNullOrWhiteSpace(child.Name) ? $"{path}.(unnamed)" : $"{path}.{child.Name}";
                CollectTreeEntries(child, parent: node, depth: depth + 1, path: childPath, isRoot: false, isArrayItems: false, isDef: false, defKey: null, output);
            }
        }
        else if (string.Equals(node.Type, SchemaTypes.Array, StringComparison.Ordinal) && node.Items is not null)
        {
            CollectTreeEntries(node.Items, parent: node, depth: depth + 1, path: $"{path}[]", isRoot: false, isArrayItems: true, isDef: false, defKey: null, output);
        }
    }

    private UIElement BuildTreeRowContent(TreeRowEntry entry)
    {
        var row = new Grid
        {
            Margin = new Thickness(entry.Depth * 16, 0, 0, 0),
            ColumnSpacing = 6
        };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(20) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        bool isRef = !string.IsNullOrWhiteSpace(entry.Node.Ref);
        bool hasChildren = !isRef && (
            (string.Equals(entry.Node.Type, SchemaTypes.Object, StringComparison.Ordinal) && entry.Node.Properties.Count > 0) ||
            (string.Equals(entry.Node.Type, SchemaTypes.Array, StringComparison.Ordinal) && entry.Node.Items is not null));

        if (hasChildren)
        {
            bool collapsed = _collapsedNodes.Contains(entry.Node);
            var chevronBtn = new Button
            {
                Content = WinUiThemeHelper.MakeIcon(collapsed ? "\uE76C" : "\uE70D", 10),
                Padding = new Thickness(2),
                Width = 20,
                Height = 20,
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                BorderThickness = new Thickness(0),
                VerticalAlignment = VerticalAlignment.Center
            };
            SchemaNode target = entry.Node;
            chevronBtn.Click += (_, _) =>
            {
                if (!_collapsedNodes.Add(target))
                {
                    _collapsedNodes.Remove(target);
                }
                RebuildSchemaTree();
            };
            SetColumn(chevronBtn, 0);
            row.Children.Add(chevronBtn);
        }

        string typeGlyph = entry.IsDefinition
            ? "\uE8F1"
            : isRef
                ? "\uE71B"
                : entry.Node.Type switch
                {
                    SchemaTypes.Object => "\uE943",
                    SchemaTypes.Array => "\uE8FD",
                    SchemaTypes.String => "\uE8D2",
                    SchemaTypes.Integer or SchemaTypes.Number => "\uE8EF",
                    SchemaTypes.Boolean => "\uE73A",
                    _ => "\uE711"
                };

        FontIcon icon = WinUiThemeHelper.MakeIcon(typeGlyph, 12.5);
        icon.Foreground = entry.IsDefinition || isRef
            ? WinUiThemeHelper.AccentText(this)
            : WinUiThemeHelper.GetTypeAccentBrush(this, entry.Node.Type);
        SetColumn(icon, 1);
        row.Children.Add(icon);

        var nameStack = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            VerticalAlignment = VerticalAlignment.Center
        };

        string displayName = entry.IsRoot
            ? (string.IsNullOrWhiteSpace(entry.Node.Title) ? "$ (root)" : $"$ ({entry.Node.Title})")
            : entry.IsDefinition
                ? $"$defs/{entry.DefinitionKey}"
                : entry.IsArrayItems
                    ? "[items]"
                    : (string.IsNullOrWhiteSpace(entry.Node.Name) ? "(unnamed)" : entry.Node.Name);

        nameStack.Children.Add(new TextBlock
        {
            Text = displayName,
            FontFamily = entry.IsRoot || entry.IsArrayItems ? FontFamily.XamlAutoFontFamily : WinUiThemeHelper.MonospaceFont,
            FontSize = 12.5,
            FontWeight = entry.IsRoot || entry.IsDefinition ? FontWeights.SemiBold : FontWeights.Normal,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        });

        if (!entry.IsRoot && !entry.IsArrayItems && !entry.IsDefinition && entry.Node.IsRequired)
        {
            nameStack.Children.Add(new TextBlock
            {
                Text = "*",
                FontSize = 13,
                FontWeight = FontWeights.Bold,
                Foreground = WinUiThemeHelper.ErrorBrush(this),
                VerticalAlignment = VerticalAlignment.Center
            });
        }

        SetColumn(nameStack, 2);
        row.Children.Add(nameStack);

        Border typePill = WinUiThemeHelper.MakePillBadge(
            entry.Node.GetTypeSummary(),
            this,
            isRef ? WinUiThemeHelper.AccentText(this) : WinUiThemeHelper.GetTypeAccentBrush(this, entry.Node.Type));
        SetColumn(typePill, 3);
        row.Children.Add(typePill);

        return row;
    }

    private void UpdateTreeToolbarButtons()
    {
        bool isRoot = ReferenceEquals(_selectedNode, _rootNode);
        bool isRef = !string.IsNullOrWhiteSpace(_selectedNode.Ref);
        bool canAddChild = !isRef && (
            string.Equals(_selectedNode.Type, SchemaTypes.Object, StringComparison.Ordinal) ||
            string.Equals(_selectedNode.Type, SchemaTypes.Array, StringComparison.Ordinal));

        _addChildPropBtn.IsEnabled = canAddChild;
        _deletePropBtn.IsEnabled = _selectedIsDefinition || (!isRoot && !_selectedIsArrayItems && _selectedParent is not null);
    }

    private void OnTreeSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isUpdatingUi)
        {
            return;
        }

        if (_schemaTreeList.SelectedItem is ListViewItem item && item.Tag is TreeRowEntry entry)
        {
            _selectedNode = entry.Node;
            _selectedParent = entry.Parent;
            _selectedIsArrayItems = entry.IsArrayItems;
            _selectedIsDefinition = entry.IsDefinition;
            _selectedDefinitionKey = entry.DefinitionKey;
            UpdateTreeToolbarButtons();
            PopulateInspectorForSelectedNode(entry.DisplayPath);
        }
    }

    private void PopulateInspectorForSelectedNode(string? pathOverride = null)
    {
        _isUpdatingUi = true;
        try
        {
            bool isRoot = ReferenceEquals(_selectedNode, _rootNode);
            _inspectorPathLabel.Text = pathOverride ?? (isRoot
                ? "$ (root)"
                : _selectedIsDefinition
                    ? $"#/$defs/{_selectedDefinitionKey}"
                    : (_selectedIsArrayItems ? "[items]" : _selectedNode.Name));

            _propNameBox.Text = isRoot
                ? "(root)"
                : _selectedIsDefinition
                    ? (_selectedDefinitionKey ?? string.Empty)
                    : (_selectedIsArrayItems ? "[items]" : _selectedNode.Name);
            _propNameBox.IsEnabled = !isRoot && !_selectedIsArrayItems;

            // Populate $ref options from root.Definitions
            _propRefCombo.Items.Clear();
            _propRefCombo.Items.Add(new ComboBoxItem { Content = "(none)", Tag = string.Empty });
            int selectedRefIdx = 0;
            string currentRefDef = SchemaNode.TryExtractDefinitionName(_selectedNode.Ref, out string dn) ? dn : string.Empty;

            foreach (string defKey in _rootNode.Definitions.Keys)
            {
                string refUri = $"#/$defs/{defKey}";
                _propRefCombo.Items.Add(new ComboBoxItem { Content = refUri, Tag = refUri });
                if (string.Equals(defKey, currentRefDef, StringComparison.Ordinal))
                {
                    selectedRefIdx = _propRefCombo.Items.Count - 1;
                }
            }

            if (!string.IsNullOrWhiteSpace(_selectedNode.Ref) && selectedRefIdx == 0)
            {
                _propRefCombo.Items.Add(new ComboBoxItem { Content = _selectedNode.Ref, Tag = _selectedNode.Ref });
                selectedRefIdx = _propRefCombo.Items.Count - 1;
            }
            _propRefCombo.SelectedIndex = selectedRefIdx;
            _propRefCombo.IsEnabled = !isRoot;

            bool hasRef = !string.IsNullOrWhiteSpace(_selectedNode.Ref);

            int typeIndex = -1;
            for (int i = 0; i < SchemaTypes.All.Count; i++)
            {
                if (string.Equals(SchemaTypes.All[i], _selectedNode.Type, StringComparison.Ordinal))
                {
                    typeIndex = i;
                    break;
                }
            }
            _propTypeCombo.SelectedIndex = typeIndex >= 0 ? typeIndex : 0;
            _propTypeCombo.IsEnabled = !hasRef;

            _propRequiredCheck.IsChecked = _selectedNode.IsRequired;
            _propRequiredCheck.IsEnabled = !isRoot && !_selectedIsArrayItems && !_selectedIsDefinition;

            _propNullableCheck.IsChecked = _selectedNode.Nullable;
            _propNullableCheck.IsEnabled = !string.Equals(_selectedNode.Type, SchemaTypes.Null, StringComparison.Ordinal);

            _propDescriptionBox.Text = _selectedNode.Description ?? string.Empty;
            _propEnumBox.Text = string.Join(", ", _selectedNode.EnumValues);
            _propDefaultBox.Text = _selectedNode.DefaultValue ?? string.Empty;
            _propExampleBox.Text = _selectedNode.ExampleValue ?? string.Empty;

            SelectFormatCombo(_selectedNode.Format);
            _propPatternBox.Text = _selectedNode.Pattern ?? string.Empty;
            _propMinLengthBox.Text = _selectedNode.MinLength?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
            _propMaxLengthBox.Text = _selectedNode.MaxLength?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;

            _propMinimumBox.Text = _selectedNode.Minimum?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
            _propMaximumBox.Text = _selectedNode.Maximum?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
            _propMultipleOfBox.Text = _selectedNode.MultipleOf?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;

            _propAdditionalPropsCombo.SelectedIndex = _selectedNode.AdditionalProperties switch
            {
                true => 1,
                false => 2,
                null => 0
            };

            if (string.Equals(_selectedNode.Type, SchemaTypes.Array, StringComparison.Ordinal))
            {
                string itemType = _selectedNode.Items?.Type ?? SchemaTypes.String;
                int itemIdx = -1;
                for (int i = 0; i < SchemaTypes.All.Count; i++)
                {
                    if (string.Equals(SchemaTypes.All[i], itemType, StringComparison.Ordinal))
                    {
                        itemIdx = i;
                        break;
                    }
                }
                _propArrayItemTypeCombo.SelectedIndex = itemIdx >= 0 ? itemIdx : 2;
            }
            _propMinItemsBox.Text = _selectedNode.MinItems?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
            _propMaxItemsBox.Text = _selectedNode.MaxItems?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
            _propUniqueItemsCheck.IsChecked = _selectedNode.UniqueItems == true;

            UpdateTypeSpecificConstraintVisibility(hasRef ? string.Empty : _selectedNode.Type);
        }
        finally
        {
            _isUpdatingUi = false;
        }
    }

    private void UpdateTypeSpecificConstraintVisibility(string type)
    {
        _stringConstraintsPanel.Visibility = string.Equals(type, SchemaTypes.String, StringComparison.Ordinal)
            ? Visibility.Visible : Visibility.Collapsed;

        _numberConstraintsPanel.Visibility =
            string.Equals(type, SchemaTypes.Number, StringComparison.Ordinal) ||
            string.Equals(type, SchemaTypes.Integer, StringComparison.Ordinal)
            ? Visibility.Visible : Visibility.Collapsed;

        _objectConstraintsPanel.Visibility = string.Equals(type, SchemaTypes.Object, StringComparison.Ordinal)
            ? Visibility.Visible : Visibility.Collapsed;

        _arrayConstraintsPanel.Visibility = string.Equals(type, SchemaTypes.Array, StringComparison.Ordinal)
            ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SelectFormatCombo(string? format)
    {
        string target = format ?? string.Empty;
        for (int i = 0; i < _propFormatCombo.Items.Count; i++)
        {
            if (_propFormatCombo.Items[i] is ComboBoxItem item &&
                string.Equals(item.Tag as string, target, StringComparison.OrdinalIgnoreCase))
            {
                _propFormatCombo.SelectedIndex = i;
                return;
            }
        }
        _propFormatCombo.SelectedIndex = 0;
    }

    private void ApplyInspectorEditsToNode(bool rebuildTree)
    {
        if (_isUpdatingUi)
        {
            return;
        }

        bool isRoot = ReferenceEquals(_selectedNode, _rootNode);

        if (_selectedIsDefinition && !string.IsNullOrEmpty(_selectedDefinitionKey))
        {
            string newKey = _propNameBox.Text.Trim();
            if (!string.IsNullOrWhiteSpace(newKey) &&
                !string.Equals(newKey, _selectedDefinitionKey, StringComparison.Ordinal) &&
                !_rootNode.Definitions.ContainsKey(newKey))
            {
                _rootNode.Definitions.Remove(_selectedDefinitionKey);
                _selectedNode.Name = newKey;
                _rootNode.Definitions[newKey] = _selectedNode;
                _selectedDefinitionKey = newKey;
                rebuildTree = true;
            }
        }
        else if (!isRoot && !_selectedIsArrayItems)
        {
            _selectedNode.Name = _propNameBox.Text.Trim();
            _selectedNode.IsRequired = _propRequiredCheck.IsChecked == true;
        }

        _selectedNode.Nullable = string.Equals(_selectedNode.Type, SchemaTypes.Null, StringComparison.Ordinal)
            || _propNullableCheck.IsChecked == true;

        _selectedNode.Description = NullIfWhiteSpace(_propDescriptionBox.Text);
        _selectedNode.DefaultValue = NullIfEmpty(_propDefaultBox.Text);
        _selectedNode.ExampleValue = NullIfEmpty(_propExampleBox.Text);

        _selectedNode.EnumValues.Clear();
        if (!string.IsNullOrWhiteSpace(_propEnumBox.Text))
        {
            foreach (string rawPart in _propEnumBox.Text.Split(',', StringSplitOptions.RemoveEmptyEntries))
            {
                string trimmed = rawPart.Trim();
                if (!string.IsNullOrEmpty(trimmed))
                {
                    _selectedNode.EnumValues.Add(trimmed);
                }
            }
        }

        if (_propFormatCombo.SelectedItem is ComboBoxItem fmtItem && fmtItem.Tag is string fmt)
        {
            _selectedNode.Format = string.IsNullOrWhiteSpace(fmt) ? null : fmt;
        }
        _selectedNode.Pattern = NullIfEmpty(_propPatternBox.Text);
        _selectedNode.MinLength = TryParseNullableInt(_propMinLengthBox.Text);
        _selectedNode.MaxLength = TryParseNullableInt(_propMaxLengthBox.Text);

        _selectedNode.Minimum = TryParseNullableDouble(_propMinimumBox.Text);
        _selectedNode.Maximum = TryParseNullableDouble(_propMaximumBox.Text);
        _selectedNode.MultipleOf = TryParseNullableDouble(_propMultipleOfBox.Text);

        if (_propAdditionalPropsCombo.SelectedItem is ComboBoxItem addItem && addItem.Tag is string addTag)
        {
            _selectedNode.AdditionalProperties = addTag switch
            {
                "true" => true,
                "false" => false,
                _ => null
            };
        }

        _selectedNode.MinItems = TryParseNullableInt(_propMinItemsBox.Text);
        _selectedNode.MaxItems = TryParseNullableInt(_propMaxItemsBox.Text);
        _selectedNode.UniqueItems = _propUniqueItemsCheck.IsChecked == true ? true : null;

        if (rebuildTree)
        {
            RebuildSchemaTree();
        }

        RefreshSchemaOutputAndStats();
    }

    private void OnInspectorFieldEdited(object sender, TextChangedEventArgs e)
    {
        bool affectsTreeLabel = ReferenceEquals(sender, _propNameBox);
        ApplyInspectorEditsToNode(rebuildTree: affectsTreeLabel);
    }

    private void OnInspectorFlagChanged(object sender, RoutedEventArgs e)
    {
        bool affectsTreeLabel = ReferenceEquals(sender, _propRequiredCheck) || ReferenceEquals(sender, _propNullableCheck);
        ApplyInspectorEditsToNode(rebuildTree: affectsTreeLabel);
    }

    private void OnInspectorComboEdited(object sender, SelectionChangedEventArgs e)
    {
        bool affectsTreeLabel = ReferenceEquals(sender, _propFormatCombo);
        ApplyInspectorEditsToNode(rebuildTree: affectsTreeLabel);
    }

    private void OnInspectorRefChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isUpdatingUi)
        {
            return;
        }

        if (_propRefCombo.SelectedItem is ComboBoxItem item && item.Tag is string refTag)
        {
            _selectedNode.Ref = string.IsNullOrWhiteSpace(refTag) ? null : refTag;
            PopulateInspectorForSelectedNode();
            RebuildSchemaTree();
            RefreshSchemaOutputAndStats();
        }
    }

    private void OnInspectorTypeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isUpdatingUi)
        {
            return;
        }

        if (_propTypeCombo.SelectedItem is string newType && !string.Equals(_selectedNode.Type, newType, StringComparison.Ordinal))
        {
            _selectedNode.Type = newType;
            if (string.Equals(newType, SchemaTypes.Array, StringComparison.Ordinal))
            {
                _selectedNode.EnsureArrayItems(SchemaTypes.String);
            }
            else if (string.Equals(newType, SchemaTypes.Null, StringComparison.Ordinal))
            {
                _selectedNode.Nullable = true;
            }

            PopulateInspectorForSelectedNode();
            RebuildSchemaTree();
            RefreshSchemaOutputAndStats();
        }
    }

    private void OnArrayItemTypeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isUpdatingUi)
        {
            return;
        }

        if (string.Equals(_selectedNode.Type, SchemaTypes.Array, StringComparison.Ordinal) &&
            _propArrayItemTypeCombo.SelectedItem is string itemType)
        {
            SchemaNode items = _selectedNode.EnsureArrayItems(itemType);
            items.Type = itemType;
            if (string.Equals(itemType, SchemaTypes.Array, StringComparison.Ordinal))
            {
                items.EnsureArrayItems(SchemaTypes.String);
            }

            RebuildSchemaTree();
            RefreshSchemaOutputAndStats();
        }
    }

    private void AddSiblingOrRootProperty()
    {
        SchemaNode targetObject;
        if (ReferenceEquals(_selectedNode, _rootNode))
        {
            if (!string.Equals(_rootNode.Type, SchemaTypes.Object, StringComparison.Ordinal))
            {
                _rootNode.Type = SchemaTypes.Object;
            }
            targetObject = _rootNode;
        }
        else if (_selectedIsDefinition && string.Equals(_selectedNode.Type, SchemaTypes.Object, StringComparison.Ordinal))
        {
            targetObject = _selectedNode;
        }
        else if (_selectedIsArrayItems && string.Equals(_selectedNode.Type, SchemaTypes.Object, StringComparison.Ordinal))
        {
            targetObject = _selectedNode;
        }
        else if (_selectedParent is not null && string.Equals(_selectedParent.Type, SchemaTypes.Object, StringComparison.Ordinal))
        {
            targetObject = _selectedParent;
        }
        else if (string.Equals(_rootNode.Type, SchemaTypes.Object, StringComparison.Ordinal))
        {
            targetObject = _rootNode;
        }
        else
        {
            return;
        }

        AddNewPropertyTo(targetObject);
    }

    private void AddChildProperty()
    {
        if (!string.IsNullOrWhiteSpace(_selectedNode.Ref))
        {
            return;
        }

        if (string.Equals(_selectedNode.Type, SchemaTypes.Object, StringComparison.Ordinal))
        {
            _collapsedNodes.Remove(_selectedNode);
            AddNewPropertyTo(_selectedNode);
        }
        else if (string.Equals(_selectedNode.Type, SchemaTypes.Array, StringComparison.Ordinal))
        {
            SchemaNode items = _selectedNode.EnsureArrayItems(SchemaTypes.Object);
            items.Type = SchemaTypes.Object;
            _collapsedNodes.Remove(_selectedNode);
            _collapsedNodes.Remove(items);
            AddNewPropertyTo(items);
        }
    }

    private void AddNewDefinition()
    {
        int idx = _rootNode.Definitions.Count + 1;
        string defName = $"SharedType{idx}";
        while (_rootNode.Definitions.ContainsKey(defName))
        {
            idx++;
            defName = $"SharedType{idx}";
        }

        var defNode = new SchemaNode
        {
            Name = defName,
            Type = SchemaTypes.Object,
            Properties = new List<SchemaNode>
            {
                new() { Name = "id", Type = SchemaTypes.String, IsRequired = true }
            }
        };

        _rootNode.Definitions[defName] = defNode;
        _selectedNode = defNode;
        _selectedParent = _rootNode;
        _selectedIsArrayItems = false;
        _selectedIsDefinition = true;
        _selectedDefinitionKey = defName;

        RebuildSchemaTree();
        PopulateInspectorForSelectedNode();
        RefreshSchemaOutputAndStats();
    }

    private void AddNewPropertyTo(SchemaNode parentObject)
    {
        string name = GenerateUniquePropertyName(parentObject);
        var newProp = new SchemaNode
        {
            Name = name,
            Type = SchemaTypes.String,
            IsRequired = false
        };

        parentObject.Properties.Add(newProp);
        _selectedNode = newProp;
        _selectedParent = parentObject;
        _selectedIsArrayItems = false;
        _selectedIsDefinition = false;
        _selectedDefinitionKey = null;

        RebuildSchemaTree();
        PopulateInspectorForSelectedNode();
        RefreshSchemaOutputAndStats();
        _propNameBox.Focus(FocusState.Programmatic);
        _propNameBox.SelectAll();
    }

    private void DeleteSelectedPropertyOrDef()
    {
        if (_selectedIsDefinition && !string.IsNullOrEmpty(_selectedDefinitionKey))
        {
            _rootNode.Definitions.Remove(_selectedDefinitionKey);
            ResetSelectionToRoot();
            RebuildSchemaTree();
            PopulateInspectorForSelectedNode();
            RefreshSchemaOutputAndStats();
            return;
        }

        if (ReferenceEquals(_selectedNode, _rootNode) || _selectedIsArrayItems || _selectedParent is null)
        {
            return;
        }

        _selectedParent.Properties.Remove(_selectedNode);
        _selectedNode = _selectedParent;
        _selectedParent = null;
        _selectedIsArrayItems = false;
        _selectedIsDefinition = false;
        _selectedDefinitionKey = null;

        RebuildSchemaTree();
        PopulateInspectorForSelectedNode();
        RefreshSchemaOutputAndStats();
    }

    private static string GenerateUniquePropertyName(SchemaNode parentObject)
    {
        int index = parentObject.Properties.Count + 1;
        while (parentObject.FindProperty($"property{index}") is not null)
        {
            index++;
        }
        return $"property{index}";
    }

    // ============================================================
    // LIVE SCHEMA OUTPUT, CLIPBOARD, & FILE I/O
    // ============================================================

    private void RefreshSchemaOutputAndStats()
    {
        string json = _serializer.Serialize(_rootNode, _draft, indented: true);
        int rootProps = _rootNode.Properties.Count;
        int totalProps = _rootNode.CountAllProperties();
        int lineCount = JsonUtility.CountLines(json);

        _isUpdatingUi = true;
        try
        {
            _schemaOutputBox.Text = json;
            _schemaManuallyEdited = false;
            _manualEditIndicator.Visibility = Visibility.Collapsed;
            string defsSuffix = _rootNode.Definitions.Count > 0 ? $" • {_rootNode.Definitions.Count} $defs" : string.Empty;
            _schemaStatsText.Text = rootProps == totalProps
                ? $"{rootProps} props{defsSuffix} • {lineCount} lines"
                : $"{rootProps} root ({totalProps} total){defsSuffix} • {lineCount} lines";
        }
        finally
        {
            _isUpdatingUi = false;
        }

        if (_currentMode == WorkspaceMode.Codegen)
        {
            RefreshCodegenOutput();
        }

        _onWorkspaceUpdated(_draft, rootProps);
    }

    private void OnSchemaOutputManualChanged(object sender, TextChangedEventArgs e)
    {
        if (_isUpdatingUi)
        {
            return;
        }

        _schemaManuallyEdited = true;
        _manualEditIndicator.Visibility = Visibility.Visible;
        int lineCount = JsonUtility.CountLines(_schemaOutputBox.Text);
        _schemaStatsText.Text = $"{_rootNode.Properties.Count} props • {lineCount} lines";
    }

    private void OnSchemaTitleChanged(object sender, TextChangedEventArgs e)
    {
        if (_isUpdatingUi)
        {
            return;
        }

        _rootNode.Title = NullIfWhiteSpace(_titleBox.Text);
        if (!string.IsNullOrEmpty(_tabId) && !string.IsNullOrWhiteSpace(_rootNode.Title))
        {
            _context.Workbench.UpdateTabTitle(_tabId, $"Schema: {_rootNode.Title}", _rootNode.Title);
        }

        RebuildSchemaTree();
        RefreshSchemaOutputAndStats();
    }

    private void OnDraftComboChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isUpdatingUi)
        {
            return;
        }

        if (_draftCombo.SelectedItem is ComboBoxItem item && item.Tag is SchemaDraft draft)
        {
            _draft = draft;
            RefreshSchemaOutputAndStats();
        }
    }

    private void SetDraftComboVisual(SchemaDraft draft)
    {
        _isUpdatingUi = true;
        try
        {
            for (int i = 0; i < _draftCombo.Items.Count; i++)
            {
                if (_draftCombo.Items[i] is ComboBoxItem item &&
                    item.Tag is SchemaDraft d &&
                    d == draft)
                {
                    _draftCombo.SelectedIndex = i;
                    return;
                }
            }
            _draftCombo.SelectedIndex = 0;
        }
        finally
        {
            _isUpdatingUi = false;
        }
    }

    private void CopySchemaToClipboard() => CopyTextToClipboard(_schemaOutputBox.Text, "JSON Schema copied to clipboard.");
    private void CopyGeneratedCodeToClipboard() => CopyTextToClipboard(_codegenOutputBox.Text, "Generated code copied to clipboard.");
    private void CopyMockDataToClipboard() => CopyTextToClipboard(_mockOutputBox.Text, "Mock JSON copied to clipboard.");

    private void CopyTextToClipboard(string text, string successMessage)
    {
        try
        {
            _context.Workbench.CopyToClipboard(text);
            _context.Workbench.ShowNotification("Copied", successMessage, NotificationLevel.Success);
        }
        catch (Exception ex)
        {
            _context.Logger.Error("JsonSchemaBuilder", "Failed to copy text to clipboard.", ex);
            _context.Workbench.ShowNotification("Copy Failed", ex.Message, NotificationLevel.Error);
        }
    }

    private async Task SaveSchemaToFileAsync()
    {
        try
        {
            var picker = new FileSavePicker
            {
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
                SuggestedFileName = BuildSuggestedFileName()
            };
            picker.FileTypeChoices.Add("JSON Schema (*.schema.json)", new List<string> { ".json" });

            if (_context.MainWindowHandle != IntPtr.Zero)
            {
                InitializeWithWindow.Initialize(picker, _context.MainWindowHandle);
            }

            StorageFile? file = await picker.PickSaveFileAsync();
            if (file is null)
            {
                return;
            }

            await File.WriteAllTextAsync(file.Path, _schemaOutputBox.Text);
            _context.Workbench.ShowNotification("Schema Saved", $"Saved to {file.Name}.", NotificationLevel.Success);
        }
        catch (Exception ex)
        {
            _context.Logger.Error("JsonSchemaBuilder", "Failed to save JSON schema file.", ex);
            _context.Workbench.ShowNotification("Save Failed", ex.Message, NotificationLevel.Error);
        }
    }

    private async Task SaveGeneratedCodeToFileAsync()
    {
        try
        {
            CodegenLanguage lang = GetSelectedCodegenLanguage();
            string baseSlug = BuildBaseSlug();

            var picker = new FileSavePicker
            {
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
                SuggestedFileName = baseSlug
            };
            picker.FileTypeChoices.Add(lang.GetFileTypeLabel(), new List<string> { lang.GetFileExtension() });

            if (_context.MainWindowHandle != IntPtr.Zero)
            {
                InitializeWithWindow.Initialize(picker, _context.MainWindowHandle);
            }

            StorageFile? file = await picker.PickSaveFileAsync();
            if (file is null)
            {
                return;
            }

            await File.WriteAllTextAsync(file.Path, _codegenOutputBox.Text);
            _context.Workbench.ShowNotification("Code Saved", $"Saved {lang.GetDisplayName()} to {file.Name}.", NotificationLevel.Success);
        }
        catch (Exception ex)
        {
            _context.Logger.Error("JsonSchemaBuilder", "Failed to save generated code.", ex);
            _context.Workbench.ShowNotification("Save Failed", ex.Message, NotificationLevel.Error);
        }
    }

    private async Task SaveMockJsonToFileAsync()
    {
        try
        {
            var picker = new FileSavePicker
            {
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
                SuggestedFileName = $"{BuildBaseSlug()}.mock"
            };
            picker.FileTypeChoices.Add("JSON File", new List<string> { ".json" });

            if (_context.MainWindowHandle != IntPtr.Zero)
            {
                InitializeWithWindow.Initialize(picker, _context.MainWindowHandle);
            }

            StorageFile? file = await picker.PickSaveFileAsync();
            if (file is null)
            {
                return;
            }

            await File.WriteAllTextAsync(file.Path, _mockOutputBox.Text);
            _context.Workbench.ShowNotification("Mock Data Saved", $"Saved to {file.Name}.", NotificationLevel.Success);
        }
        catch (Exception ex)
        {
            _context.Logger.Error("JsonSchemaBuilder", "Failed to save mock JSON.", ex);
            _context.Workbench.ShowNotification("Save Failed", ex.Message, NotificationLevel.Error);
        }
    }

    private async Task ImportSchemaFromFileAsync()
    {
        try
        {
            var picker = new FileOpenPicker
            {
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary
            };
            picker.FileTypeFilter.Add(".json");

            if (_context.MainWindowHandle != IntPtr.Zero)
            {
                InitializeWithWindow.Initialize(picker, _context.MainWindowHandle);
            }

            StorageFile? file = await picker.PickSingleFileAsync();
            if (file is null)
            {
                return;
            }

            string content = await File.ReadAllTextAsync(file.Path);
            string baseName = Path.GetFileNameWithoutExtension(file.Name);
            if (baseName.EndsWith(".schema", StringComparison.OrdinalIgnoreCase))
            {
                baseName = baseName[..^".schema".Length];
            }
            LoadFromSchemaJson(content, fallbackTitle: baseName);
        }
        catch (Exception ex)
        {
            _context.Logger.Error("JsonSchemaBuilder", "Failed to import JSON schema file.", ex);
            _context.Workbench.ShowNotification("Import Failed", ex.Message, NotificationLevel.Error);
        }
    }

    private async Task LoadBaselineSchemaFromFileAsync()
    {
        try
        {
            var picker = new FileOpenPicker
            {
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary
            };
            picker.FileTypeFilter.Add(".json");

            if (_context.MainWindowHandle != IntPtr.Zero)
            {
                InitializeWithWindow.Initialize(picker, _context.MainWindowHandle);
            }

            StorageFile? file = await picker.PickSingleFileAsync();
            if (file is null)
            {
                return;
            }

            _diffBaselineBox.Text = await File.ReadAllTextAsync(file.Path);
            RunSchemaDiff();
        }
        catch (Exception ex)
        {
            _context.Logger.Error("JsonSchemaBuilder", "Failed to load baseline schema file.", ex);
            _context.Workbench.ShowNotification("Load Failed", ex.Message, NotificationLevel.Error);
        }
    }

    private async Task LoadSampleJsonFromFileAsync()
    {
        try
        {
            var picker = new FileOpenPicker
            {
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary
            };
            picker.FileTypeFilter.Add(".json");

            if (_context.MainWindowHandle != IntPtr.Zero)
            {
                InitializeWithWindow.Initialize(picker, _context.MainWindowHandle);
            }

            StorageFile? file = await picker.PickSingleFileAsync();
            if (file is null)
            {
                return;
            }

            string content = await File.ReadAllTextAsync(file.Path);
            LoadFromSampleJson(content, Path.GetFileNameWithoutExtension(file.Name), runInference: true);
        }
        catch (Exception ex)
        {
            _context.Logger.Error("JsonSchemaBuilder", "Failed to load sample JSON file.", ex);
            _context.Workbench.ShowNotification("Load Failed", ex.Message, NotificationLevel.Error);
        }
    }

    private void FormatSampleJson()
    {
        try
        {
            _sampleJsonBox.Text = JsonUtility.FormatJson(_sampleJsonBox.Text);
            _generateInfoBar.IsOpen = false;
        }
        catch (Exception ex)
        {
            _generateInfoBar.Severity = InfoBarSeverity.Error;
            _generateInfoBar.Title = "Cannot Format JSON";
            _generateInfoBar.Message = ex.Message;
            _generateInfoBar.IsOpen = true;
        }
    }

    private void FormatValidationJson()
    {
        try
        {
            _validateJsonBox.Text = JsonUtility.FormatJson(_validateJsonBox.Text);
        }
        catch (Exception ex)
        {
            _validateInfoBar.Severity = InfoBarSeverity.Error;
            _validateInfoBar.Title = "Invalid JSON Syntax";
            _validateInfoBar.Message = ex.Message;
            _validateInfoBar.IsOpen = true;
        }
    }

    private string BuildBaseSlug()
    {
        string raw = string.IsNullOrWhiteSpace(_rootNode.Title) ? "schema" : _rootNode.Title.Trim();
        var cleanChars = raw.Select(c => char.IsLetterOrDigit(c) || c == '-' || c == '_' ? c : '-').ToArray();
        string slug = new string(cleanChars).Trim('-').ToLowerInvariant();
        return string.IsNullOrEmpty(slug) ? "schema" : slug;
    }

    private string BuildSuggestedFileName()
    {
        string slug = BuildBaseSlug();
        return slug.EndsWith(".schema", StringComparison.OrdinalIgnoreCase) ? slug : $"{slug}.schema";
    }

    // ============================================================
    // UI FACTORY & THEMING HELPERS
    // ============================================================

    private void RegisterModeTab(
        StackPanel modeRow,
        Grid modeHost,
        WorkspaceMode mode,
        string glyph,
        string label,
        string tooltip,
        Grid panel)
    {
        var content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 5,
            VerticalAlignment = VerticalAlignment.Center
        };
        content.Children.Add(WinUiThemeHelper.MakeIcon(glyph, 12.5));
        content.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center
        });

        var btn = new Button
        {
            Content = content,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(8, 5, 8, 5)
        };
        ToolTipService.SetToolTip(btn, tooltip);
        btn.Click += (_, _) => SwitchMode(mode);

        var indicator = new Border
        {
            Height = 2.5,
            CornerRadius = new CornerRadius(1.5),
            HorizontalAlignment = HorizontalAlignment.Stretch
        };

        var tabStack = new StackPanel { Spacing = 2 };
        tabStack.Children.Add(btn);
        tabStack.Children.Add(indicator);

        modeRow.Children.Add(tabStack);
        modeHost.Children.Add(panel);
        _modeTabs[mode] = (btn, indicator, panel);
    }

    private void UpdateModeVisuals()
    {
        Brush accent = WinUiThemeHelper.AccentBrush(this);
        Brush transparent = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        Brush primary = WinUiThemeHelper.PrimaryText(this);
        Brush secondary = WinUiThemeHelper.SecondaryText(this);

        foreach ((WorkspaceMode mode, var tab) in _modeTabs)
        {
            bool active = mode == _currentMode;
            tab.Indicator.Background = active ? accent : transparent;
            tab.Button.Foreground = active ? primary : secondary;
            tab.Button.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
        }
    }

    private ListViewItem BuildValidationIssueItem(SchemaValidationIssue issue)
    {
        var container = new StackPanel
        {
            Spacing = 4,
            Padding = new Thickness(6, 6, 6, 6)
        };

        var header = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center
        };

        FontIcon errIcon = WinUiThemeHelper.MakeIcon("\uEA39", 13);
        errIcon.Foreground = WinUiThemeHelper.ErrorBrush(this);
        header.Children.Add(errIcon);

        header.Children.Add(new TextBlock
        {
            Text = issue.Path,
            FontFamily = WinUiThemeHelper.MonospaceFont,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        });

        header.Children.Add(WinUiThemeHelper.MakePillBadge(issue.Rule, this, WinUiThemeHelper.ErrorBrush(this)));
        container.Children.Add(header);

        container.Children.Add(new TextBlock
        {
            Text = issue.Message,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Foreground = WinUiThemeHelper.SecondaryText(this),
            Margin = new Thickness(21, 0, 0, 0)
        });

        return new ListViewItem
        {
            Content = container,
            HorizontalContentAlignment = HorizontalAlignment.Stretch
        };
    }

    private static TextBox CreateCodeEditorTextBox(string placeholder)
    {
        var box = new TextBox
        {
            PlaceholderText = placeholder,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.NoWrap,
            FontFamily = WinUiThemeHelper.MonospaceFont,
            FontSize = 12.5,
            IsSpellCheckEnabled = false,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch
        };
        ScrollViewer.SetVerticalScrollBarVisibility(box, ScrollBarVisibility.Auto);
        ScrollViewer.SetHorizontalScrollBarVisibility(box, ScrollBarVisibility.Auto);
        return box;
    }

    private void ApplyThemeColors()
    {
        Brush divider = WinUiThemeHelper.DividerBrush(this);
        Brush cardBg = WinUiThemeHelper.CardBackground(this);
        Brush cardBorder = WinUiThemeHelper.CardBorder(this);
        Brush subtle = WinUiThemeHelper.SubtleSurface(this);
        Brush secondary = WinUiThemeHelper.SecondaryText(this);
        Brush accentText = WinUiThemeHelper.AccentText(this);

        _topToolbarBorder.Background = WinUiThemeHelper.LayerBackground(this);
        _topToolbarBorder.BorderBrush = divider;

        _modeBarBorder.BorderBrush = divider;
        _verticalSplitter.Background = divider;

        _rightPaneHeaderBorder.Background = WinUiThemeHelper.LayerBackground(this);
        _rightPaneHeaderBorder.BorderBrush = divider;

        _treeHeaderBorder.BorderBrush = divider;

        _defsBadge.Background = subtle;
        _defsBadge.BorderBrush = cardBorder;
        _defsBadgeText.Foreground = accentText;

        _diffBreakingBadge.Background = subtle;
        _diffBreakingBadge.BorderBrush = cardBorder;
        _diffBreakingText.Foreground = WinUiThemeHelper.ErrorBrush(this);

        _diffNonBreakingBadge.Background = subtle;
        _diffNonBreakingBadge.BorderBrush = cardBorder;
        _diffNonBreakingText.Foreground = WinUiThemeHelper.SuccessBrush(this);

        _schemaStatsBadge.Background = subtle;
        _schemaStatsBadge.BorderBrush = cardBorder;
        _schemaStatsText.Foreground = secondary;

        _manualEditIndicator.Foreground = WinUiThemeHelper.WarningBrush(this);
        _inspectorPathLabel.Foreground = accentText;

        foreach (Border surface in _surfaceBorders)
        {
            surface.Background = cardBg;
            surface.BorderBrush = cardBorder;
        }

        foreach (TextBlock tb in _secondaryTextBlocks)
        {
            tb.Foreground = secondary;
        }
    }

    private static string? NullIfWhiteSpace(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string? NullIfEmpty(string? value) =>
        string.IsNullOrEmpty(value) ? null : value;

    private static int? TryParseNullableInt(string? text) =>
        int.TryParse(text?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : null;

    private static double? TryParseNullableDouble(string? text) =>
        double.TryParse(text?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : null;
}
