using System;
using System.Collections.Concurrent;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Input;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Toolbox.Contracts;
using Toolbox.Extension.TerminalRunner.Core;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.System;
using Windows.UI.Core;
using WinRT.Interop;

namespace Toolbox.Extension.TerminalRunner.UI;

/// <summary>
/// Interactive PowerShell / CMD terminal tab built 100% in pure C# WinUI 3 (zero XAML/XBF).
/// Supports real-time streaming output, working-directory browsing &amp; tracking, quick-task chips,
/// Up/Down command history, cancellation via process-tree kill, and clipboard export.
/// </summary>
internal sealed class TerminalTabView : UserControl
{
    private const int MaxRenderedBlocks = 1200;
    private const int MaxPlainLogChars = 512_000;

    private enum OutputChunkKind
    {
        Prompt,
        StdOut,
        StdErr,
        Info,
        Success,
        Warning
    }

    private readonly IExtensionContext _context;
    private readonly ShellRunnerService _runner;
    private readonly CommandHistoryBuffer _history = new();
    private readonly Action<string>? _onWorkingDirectoryChanged;
    private readonly Action? _onActivated;

    private readonly ConcurrentQueue<(OutputChunkKind Kind, string Text, string? SecondaryText)> _pendingOutput = new();
    private readonly StringBuilder _plainLog = new();

    private enum ExitBadgeKind
    {
        Neutral,
        Running,
        Success,
        Warning,
        Error
    }

    private ShellKind _selectedShell;
    private string _workingDirectory;
    private CancellationTokenSource? _activeRunCts;
    private bool _isRunning;
    private bool _disposed;
    private int _flushPending;
    private bool _suppressShellSelectionEvent;
    private ExitBadgeKind _exitBadgeKind = ExitBadgeKind.Neutral;

    // Layout & theme-sensitive containers
    private readonly Grid _rootGrid;
    private readonly Border _topBarBorder;
    private readonly Border _consoleBorder;
    private readonly Border _inputBarBorder;
    private readonly Border _promptBadge;
    private readonly Border _exitBadgeBorder;
    private readonly Border _statusDot;

    // Controls
    private readonly ComboBox _shellCombo;
    private readonly TextBox _workingDirBox;
    private readonly Button _browseButton;
    private readonly Button _stopButton;
    private readonly Button _copyButton;
    private readonly Button _clearButton;
    private readonly TextBlock _quickLabel;
    private readonly ScrollViewer _outputScrollViewer;
    private readonly RichTextBlock _outputRichText;
    private readonly ProgressRing _runningRing;
    private readonly TextBlock _statusText;
    private readonly TextBlock _exitBadgeText;
    private readonly TextBlock _promptLabel;
    private readonly TextBox _commandInput;
    private readonly Button _runButton;

    // Console brushes (fixed high-contrast terminal palette)
    private static readonly SolidColorBrush StdOutBrush = new(TerminalThemeHelper.ConsoleStdOutColor);
    private static readonly SolidColorBrush StdErrBrush = new(TerminalThemeHelper.ConsoleStdErrColor);
    private static readonly SolidColorBrush PromptBrush = new(TerminalThemeHelper.ConsolePromptColor);
    private static readonly SolidColorBrush CommandBrush = new(TerminalThemeHelper.ConsoleCommandColor);
    private static readonly SolidColorBrush MetaBrush = new(TerminalThemeHelper.ConsoleMetaColor);
    private static readonly SolidColorBrush SuccessConsoleBrush = new(TerminalThemeHelper.ConsoleSuccessColor);
    private static readonly SolidColorBrush WarningConsoleBrush = new(TerminalThemeHelper.ConsoleWarningColor);

    public TerminalTabView(
        IExtensionContext context,
        ShellRunnerService runner,
        string initialWorkingDirectory,
        ShellKind initialShell = ShellKind.PowerShell,
        Action<string>? onWorkingDirectoryChanged = null,
        Action? onActivated = null)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _runner = runner ?? throw new ArgumentNullException(nameof(runner));
        _onWorkingDirectoryChanged = onWorkingDirectoryChanged;
        _onActivated = onActivated;
        _selectedShell = initialShell;
        _workingDirectory = !string.IsNullOrWhiteSpace(initialWorkingDirectory) && Directory.Exists(initialWorkingDirectory)
            ? Path.GetFullPath(initialWorkingDirectory)
            : ShellRunnerService.GetDefaultWorkingDirectory();

        HorizontalAlignment = HorizontalAlignment.Stretch;
        VerticalAlignment = VerticalAlignment.Stretch;

        _rootGrid = new Grid
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch
        };
        _rootGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Top toolbar + quick tasks
        _rootGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // Terminal console
        _rootGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Status & exit badge
        _rootGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Bottom input bar

        // --- Row 0: Top Toolbar + Quick Task Chips ---
        var topStack = new StackPanel { Spacing = 8 };

        var controlsGrid = new Grid { ColumnSpacing = 8 };
        controlsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // Shell selector
        controlsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); // Working dir
        controlsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // Browse
        controlsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // Stop
        controlsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // Copy
        controlsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // Clear

        _shellCombo = new ComboBox
        {
            Width = 142,
            VerticalAlignment = VerticalAlignment.Center
        };
        _shellCombo.Items.Add("PowerShell");
        _shellCombo.Items.Add("CMD");
        _shellCombo.SelectedIndex = _selectedShell == ShellKind.Cmd ? 1 : 0;
        _shellCombo.SelectionChanged += OnShellComboSelectionChanged;
        UpdateShellToolTip();
        Grid.SetColumn(_shellCombo, 0);
        controlsGrid.Children.Add(_shellCombo);

        _workingDirBox = new TextBox
        {
            Text = _workingDirectory,
            PlaceholderText = "Working directory...",
            FontFamily = TerminalThemeHelper.MonospaceFont,
            FontSize = 12.5,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        _workingDirBox.KeyDown += OnWorkingDirKeyDown;
        _workingDirBox.LostFocus += (_, _) => CommitWorkingDirectoryFromInput(notifyOnInvalid: false);
        ToolTipService.SetToolTip(_workingDirBox, "Active working directory (press Enter to apply)");
        Grid.SetColumn(_workingDirBox, 1);
        controlsGrid.Children.Add(_workingDirBox);

        _browseButton = TerminalThemeHelper.MakeIconTextButton("\uE8B7", "Browse", tooltip: "Pick a working directory");
        _browseButton.Click += async (_, _) => await BrowseWorkingDirectoryAsync();
        Grid.SetColumn(_browseButton, 2);
        controlsGrid.Children.Add(_browseButton);

        _stopButton = TerminalThemeHelper.MakeIconTextButton("\uE71A", "Stop", tooltip: "Terminate running command (Ctrl+C)");
        _stopButton.IsEnabled = false;
        _stopButton.Click += (_, _) => CancelRunningCommand();
        Grid.SetColumn(_stopButton, 3);
        controlsGrid.Children.Add(_stopButton);

        _copyButton = TerminalThemeHelper.MakeIconOnlyButton("\uE8C8", "Copy terminal output to clipboard");
        _copyButton.Click += (_, _) => CopyOutputToClipboard();
        Grid.SetColumn(_copyButton, 4);
        controlsGrid.Children.Add(_copyButton);

        _clearButton = TerminalThemeHelper.MakeIconOnlyButton("\uE894", "Clear terminal output");
        _clearButton.Click += (_, _) => ClearOutput();
        Grid.SetColumn(_clearButton, 5);
        controlsGrid.Children.Add(_clearButton);

        topStack.Children.Add(controlsGrid);

        // Quick-task chips bar
        var quickRow = new Grid { ColumnSpacing = 8 };
        quickRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        quickRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        _quickLabel = TerminalThemeHelper.MakeSectionLabel("Quick", this);
        Grid.SetColumn(_quickLabel, 0);
        quickRow.Children.Add(_quickLabel);

        var chipsPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6
        };
        foreach (SavedTaskDefinition preset in SavedTaskPresets.All)
        {
            SavedTaskDefinition captured = preset;
            var chip = new Button
            {
                Content = captured.Name,
                FontSize = 11.5,
                Padding = new Thickness(9, 3, 9, 3),
                CornerRadius = new CornerRadius(12),
                MinHeight = 24
            };
            ToolTipService.SetToolTip(chip, $"{captured.Description}\n[{captured.Shell}] {captured.Command}");
            chip.Click += async (_, _) => await RunExternalCommandAsync(captured.Command, captured.Shell, captured.WorkingDirectory);
            chipsPanel.Children.Add(chip);
        }

        var chipsScroll = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollMode = ScrollMode.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollMode = ScrollMode.Disabled,
            Content = chipsPanel
        };
        Grid.SetColumn(chipsScroll, 1);
        quickRow.Children.Add(chipsScroll);
        topStack.Children.Add(quickRow);

        _topBarBorder = new Border
        {
            Padding = new Thickness(10, 8, 10, 8),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = topStack
        };
        Grid.SetRow(_topBarBorder, 0);
        _rootGrid.Children.Add(_topBarBorder);

        // --- Row 1: Dark Terminal Output Surface ---
        _outputRichText = new RichTextBlock
        {
            IsTextSelectionEnabled = true,
            TextWrapping = TextWrapping.Wrap,
            FontFamily = TerminalThemeHelper.MonospaceFont,
            FontSize = 13,
            LineHeight = 19,
            Foreground = StdOutBrush,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };

        _outputScrollViewer = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            Padding = new Thickness(12, 10, 12, 10),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            Content = _outputRichText
        };

        _consoleBorder = new Border
        {
            Margin = new Thickness(10, 8, 10, 4),
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Background = TerminalThemeHelper.ConsoleBackground(),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            Child = _outputScrollViewer
        };
        Grid.SetRow(_consoleBorder, 1);
        _rootGrid.Children.Add(_consoleBorder);

        // --- Row 2: Status & Exit Code Badge Strip ---
        var statusBarGrid = new Grid
        {
            Margin = new Thickness(12, 2, 12, 6),
            ColumnSpacing = 10
        };
        statusBarGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        statusBarGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var statusLeft = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center
        };

        _runningRing = new ProgressRing
        {
            Width = 14,
            Height = 14,
            IsActive = false,
            Visibility = Visibility.Collapsed,
            VerticalAlignment = VerticalAlignment.Center
        };
        statusLeft.Children.Add(_runningRing);

        _statusDot = new Border
        {
            Width = 8,
            Height = 8,
            CornerRadius = new CornerRadius(4),
            VerticalAlignment = VerticalAlignment.Center
        };
        statusLeft.Children.Add(_statusDot);

        _statusText = new TextBlock
        {
            Text = $"Ready · {_runner.GetShellDisplayName(_selectedShell)}",
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        statusLeft.Children.Add(_statusText);
        Grid.SetColumn(statusLeft, 0);
        statusBarGrid.Children.Add(statusLeft);

        _exitBadgeBorder = TerminalThemeHelper.MakePillBadge("Idle", this, out _exitBadgeText);
        Grid.SetColumn(_exitBadgeBorder, 1);
        statusBarGrid.Children.Add(_exitBadgeBorder);

        Grid.SetRow(statusBarGrid, 2);
        _rootGrid.Children.Add(statusBarGrid);

        // --- Row 3: Bottom Command Input Bar ---
        var inputGrid = new Grid { ColumnSpacing = 8 };
        inputGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        inputGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        inputGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _promptLabel = new TextBlock
        {
            Text = GetShortPromptPrefix(),
            FontFamily = TerminalThemeHelper.MonospaceFont,
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        };
        _promptBadge = new Border
        {
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(8, 5, 8, 5),
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            Child = _promptLabel
        };
        Grid.SetColumn(_promptBadge, 0);
        inputGrid.Children.Add(_promptBadge);

        _commandInput = new TextBox
        {
            PlaceholderText = "Type a command and press Enter (Up/Down for history, Esc to clear)...",
            FontFamily = TerminalThemeHelper.MonospaceFont,
            FontSize = 13,
            AcceptsReturn = false,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Center
        };
        _commandInput.PreviewKeyDown += OnCommandInputPreviewKeyDown;
        Grid.SetColumn(_commandInput, 1);
        inputGrid.Children.Add(_commandInput);

        _runButton = TerminalThemeHelper.MakeIconTextButton("\uE768", "Run", accent: true, tooltip: "Execute command (Enter)");
        _runButton.Click += async (_, _) => await RunCurrentInputAsync();
        Grid.SetColumn(_runButton, 2);
        inputGrid.Children.Add(_runButton);

        _inputBarBorder = new Border
        {
            Padding = new Thickness(10, 8, 10, 8),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Child = inputGrid
        };
        Grid.SetRow(_inputBarBorder, 3);
        _rootGrid.Children.Add(_inputBarBorder);

        Content = _rootGrid;

        // Track focus/activation & theme changes.
        GotFocus += (_, _) => _onActivated?.Invoke();
        PointerPressed += (_, _) => _onActivated?.Invoke();
        ActualThemeChanged += (_, _) => ApplyTheme();
        Loaded += (_, _) =>
        {
            ApplyTheme();
            _onActivated?.Invoke();
        };

        ApplyTheme();
        WriteWelcomeBanner();
    }

    public string WorkingDirectory => _workingDirectory;

    public ShellKind SelectedShell => _selectedShell;

    public bool IsRunning => _isRunning;

    /// <summary>
    /// Updates the working directory programmatically (e.g. from "Open in Terminal" context action).
    /// </summary>
    public void SetWorkingDirectory(string directory, bool announce = true)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
        {
            return;
        }

        string normalized = Path.GetFullPath(directory);
        _workingDirectory = normalized;
        _workingDirBox.Text = normalized;
        _onWorkingDirectoryChanged?.Invoke(normalized);

        if (announce)
        {
            EnqueueOutput(OutputChunkKind.Info, $"Working directory set to: {normalized}");
        }
    }

    /// <summary>
    /// Runs an externally triggered command (e.g. Sidebar Saved Task, Quick Chip, or <c>terminal.runTask</c>).
    /// </summary>
    public async Task RunExternalCommandAsync(
        string command,
        ShellKind? overrideShell = null,
        string? overrideWorkingDirectory = null)
    {
        if (_disposed || string.IsNullOrWhiteSpace(command))
        {
            return;
        }

        if (_isRunning)
        {
            _context.Workbench.ShowNotification(
                "Terminal Busy",
                "A command is already executing in this tab. Click Stop or open a new Terminal tab.",
                NotificationLevel.Warning);
            return;
        }

        if (overrideShell.HasValue && overrideShell.Value != _selectedShell)
        {
            _selectedShell = overrideShell.Value;
            _suppressShellSelectionEvent = true;
            _shellCombo.SelectedIndex = _selectedShell == ShellKind.Cmd ? 1 : 0;
            _suppressShellSelectionEvent = false;
            _promptLabel.Text = GetShortPromptPrefix();
            UpdateShellToolTip();
        }

        if (!string.IsNullOrWhiteSpace(overrideWorkingDirectory))
        {
            string expanded = Environment.ExpandEnvironmentVariables(overrideWorkingDirectory.Trim());
            if (Directory.Exists(expanded))
            {
                SetWorkingDirectory(expanded, announce: false);
            }
        }

        await ExecuteCommandInternalAsync(command);
    }

    /// <summary>
    /// Terminates any in-flight process tree and marks the view disposed (called on extension <c>Deactivate</c>).
    /// </summary>
    public void CancelAndDispose()
    {
        _disposed = true;
        CancelRunningCommand();
        try
        {
            _activeRunCts?.Dispose();
            _activeRunCts = null;
        }
        catch
        {
            // Ignore disposal races.
        }
    }

    private async Task RunCurrentInputAsync()
    {
        if (_disposed)
        {
            return;
        }

        string command = _commandInput.Text?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(command))
        {
            return;
        }

        if (_isRunning)
        {
            _context.Workbench.ShowNotification(
                "Command Running",
                "Wait for the active command to complete or click Stop first.",
                NotificationLevel.Warning);
            return;
        }

        CommitWorkingDirectoryFromInput(notifyOnInvalid: false);
        _commandInput.Text = string.Empty;
        await ExecuteCommandInternalAsync(command);
        _commandInput.Focus(FocusState.Programmatic);
    }

    private async Task ExecuteCommandInternalAsync(string command)
    {
        string trimmed = command.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return;
        }

        // Built-in convenience clear commands.
        if (trimmed.Equals("cls", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("clear", StringComparison.OrdinalIgnoreCase))
        {
            _history.Add(trimmed);
            ClearOutput();
            return;
        }

        _history.Add(trimmed);

        string promptPrefix = $"{(_selectedShell == ShellKind.PowerShell ? "PS" : "CMD")} {_workingDirectory}> ";
        EnqueueOutput(OutputChunkKind.Prompt, promptPrefix, trimmed);

        _isRunning = true;
        _activeRunCts?.Dispose();
        _activeRunCts = new CancellationTokenSource();
        CancellationToken ct = _activeRunCts.Token;

        SetRunningUiState(true, $"Running: {Truncate(trimmed, 72)}");

        CommandRunResult result;
        try
        {
            result = await _runner.RunCommandAsync(
                trimmed,
                _selectedShell,
                _workingDirectory,
                onStdOut: line => EnqueueOutput(OutputChunkKind.StdOut, line),
                onStdErr: line => EnqueueOutput(OutputChunkKind.StdErr, line),
                cancellationToken: ct);
        }
        catch (Exception ex)
        {
            EnqueueOutput(OutputChunkKind.StdErr, $"Execution error: {ex.Message}");
            result = new CommandRunResult
            {
                ExitCode = -1,
                ElapsedMs = 0,
                StdErr = ex.Message,
                WasCancelled = false,
                WorkingDirectory = _workingDirectory
            };
        }

        if (_disposed)
        {
            return;
        }

        _isRunning = false;

        // Reflect working-directory changes (e.g. from cd / Set-Location).
        if (!string.IsNullOrWhiteSpace(result.WorkingDirectory) &&
            !string.Equals(result.WorkingDirectory, _workingDirectory, StringComparison.OrdinalIgnoreCase) &&
            Directory.Exists(result.WorkingDirectory))
        {
            _workingDirectory = result.WorkingDirectory;
            _workingDirBox.Text = _workingDirectory;
            _onWorkingDirectoryChanged?.Invoke(_workingDirectory);
            EnqueueOutput(OutputChunkKind.Info, $"Directory changed -> {_workingDirectory}");
        }

        if (result.WasCancelled)
        {
            EnqueueOutput(OutputChunkKind.Warning, $"^C Command cancelled after {FormatElapsed(result.ElapsedMs)}.");
            UpdateExitBadge($"Cancelled · {FormatElapsed(result.ElapsedMs)}", ExitBadgeKind.Warning);
            SetRunningUiState(false, $"Cancelled · {_runner.GetShellDisplayName(_selectedShell)}", TerminalThemeHelper.WarningBrush(this));
        }
        else if (result.ExitCode == 0)
        {
            UpdateExitBadge($"Exit 0 · {FormatElapsed(result.ElapsedMs)}", ExitBadgeKind.Success);
            SetRunningUiState(false, $"Ready · {_runner.GetShellDisplayName(_selectedShell)}", TerminalThemeHelper.SuccessBrush(this));
        }
        else
        {
            EnqueueOutput(OutputChunkKind.StdErr, $"Process exited with code {result.ExitCode} ({FormatElapsed(result.ElapsedMs)}).");
            UpdateExitBadge($"Exit {result.ExitCode} · {FormatElapsed(result.ElapsedMs)}", ExitBadgeKind.Error);
            SetRunningUiState(false, $"Exited ({result.ExitCode}) · {_runner.GetShellDisplayName(_selectedShell)}", TerminalThemeHelper.ErrorBrush(this));
        }
    }

    private void CancelRunningCommand()
    {
        try
        {
            if (_activeRunCts is { IsCancellationRequested: false })
            {
                _activeRunCts.Cancel();
            }
        }
        catch
        {
            // Ignore cancellation races.
        }
    }

    private void OnCommandInputPreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            e.Handled = true;
            _ = RunCurrentInputAsync();
            return;
        }

        if (e.Key == VirtualKey.Up)
        {
            string? previous = _history.NavigateUp(_commandInput.Text ?? string.Empty);
            if (previous is not null)
            {
                _commandInput.Text = previous;
                _commandInput.SelectionStart = previous.Length;
                e.Handled = true;
            }

            return;
        }

        if (e.Key == VirtualKey.Down)
        {
            string? next = _history.NavigateDown();
            if (next is not null)
            {
                _commandInput.Text = next;
                _commandInput.SelectionStart = next.Length;
                e.Handled = true;
            }

            return;
        }

        if (e.Key == VirtualKey.Escape)
        {
            _commandInput.Text = string.Empty;
            _history.ResetNavigation();
            e.Handled = true;
            return;
        }

        if (e.Key == VirtualKey.C && _isRunning && string.IsNullOrEmpty(_commandInput.SelectedText))
        {
            CoreVirtualKeyStates ctrlState = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control);
            if ((ctrlState & CoreVirtualKeyStates.Down) != 0)
            {
                CancelRunningCommand();
                e.Handled = true;
            }
        }
    }

    private void OnShellComboSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressShellSelectionEvent)
        {
            return;
        }

        _selectedShell = _shellCombo.SelectedIndex == 1 ? ShellKind.Cmd : ShellKind.PowerShell;
        _promptLabel.Text = GetShortPromptPrefix();
        UpdateShellToolTip();

        if (!_isRunning)
        {
            _statusText.Text = $"Ready · {_runner.GetShellDisplayName(_selectedShell)}";
        }

        EnqueueOutput(OutputChunkKind.Info, $"Switched shell to {_runner.GetShellDisplayName(_selectedShell)}.");
    }

    private void OnWorkingDirKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            e.Handled = true;
            CommitWorkingDirectoryFromInput(notifyOnInvalid: true);
        }
    }

    private void CommitWorkingDirectoryFromInput(bool notifyOnInvalid)
    {
        string candidate = Environment.ExpandEnvironmentVariables(_workingDirBox.Text?.Trim() ?? string.Empty);
        if (string.IsNullOrWhiteSpace(candidate))
        {
            _workingDirBox.Text = _workingDirectory;
            return;
        }

        if (Directory.Exists(candidate))
        {
            string full = Path.GetFullPath(candidate);
            if (!string.Equals(full, _workingDirectory, StringComparison.OrdinalIgnoreCase))
            {
                SetWorkingDirectory(full, announce: true);
            }
            else
            {
                _workingDirBox.Text = full;
            }
        }
        else
        {
            if (notifyOnInvalid)
            {
                _context.Workbench.ShowNotification(
                    "Directory Not Found",
                    $"Folder does not exist: '{candidate}'.",
                    NotificationLevel.Warning);
            }

            _workingDirBox.Text = _workingDirectory;
        }
    }

    private async Task BrowseWorkingDirectoryAsync()
    {
        try
        {
            var picker = new FolderPicker
            {
                SuggestedStartLocation = PickerLocationId.ComputerFolder
            };
            picker.FileTypeFilter.Add("*");

            if (_context.MainWindowHandle != IntPtr.Zero)
            {
                InitializeWithWindow.Initialize(picker, _context.MainWindowHandle);
            }

            StorageFolder? folder = await picker.PickSingleFolderAsync();
            if (folder is not null && !string.IsNullOrWhiteSpace(folder.Path))
            {
                SetWorkingDirectory(folder.Path, announce: true);
            }
        }
        catch (Exception ex)
        {
            _context.Logger.Error("TerminalRunner", "Failed to browse working directory.", ex);
            _context.Workbench.ShowNotification("Folder Picker Error", ex.Message, NotificationLevel.Error);
        }
    }

    private void CopyOutputToClipboard()
    {
        string text = _plainLog.ToString();
        if (string.IsNullOrWhiteSpace(text))
        {
            _context.Workbench.ShowNotification("Nothing to Copy", "Terminal output is empty.", NotificationLevel.Info);
            return;
        }

        _context.Workbench.CopyToClipboard(text);
        _context.Workbench.ShowNotification("Copied Output", $"Copied {text.Length:N0} characters to clipboard.", NotificationLevel.Success);
    }

    private void ClearOutput()
    {
        while (_pendingOutput.TryDequeue(out _))
        {
        }

        _outputRichText.Blocks.Clear();
        _plainLog.Clear();
        UpdateExitBadge("Cleared", ExitBadgeKind.Neutral);
    }

    private void WriteWelcomeBanner()
    {
        EnqueueOutput(OutputChunkKind.Info, $"WinUI Toolbox Terminal · {_runner.GetShellDisplayName(_selectedShell)}");
        EnqueueOutput(OutputChunkKind.Info, $"Working Directory: {_workingDirectory}");
        EnqueueOutput(OutputChunkKind.Info, "Type a command below (Up/Down for history) or click any Quick Task chip.");
    }

    private void EnqueueOutput(OutputChunkKind kind, string text, string? secondaryText = null)
    {
        if (_disposed)
        {
            return;
        }

        _pendingOutput.Enqueue((kind, text, secondaryText));
        if (Interlocked.Exchange(ref _flushPending, 1) == 0)
        {
            _context.Workbench.DispatchOnUIThread(FlushPendingOutputOnUi);
        }
    }

    private void FlushPendingOutputOnUi()
    {
        Interlocked.Exchange(ref _flushPending, 0);
        if (_disposed)
        {
            return;
        }

        bool appendedAny = false;
        int processed = 0;

        while (processed < 250 && _pendingOutput.TryDequeue(out (OutputChunkKind Kind, string Text, string? SecondaryText) item))
        {
            processed++;
            appendedAny = true;

            var paragraph = new Paragraph
            {
                Margin = item.Kind == OutputChunkKind.Prompt
                    ? new Thickness(0, 6, 0, 2)
                    : new Thickness(0, 0, 0, 1)
            };

            switch (item.Kind)
            {
                case OutputChunkKind.Prompt:
                    paragraph.Inlines.Add(new Run
                    {
                        Text = item.Text,
                        Foreground = PromptBrush,
                        FontWeight = FontWeights.SemiBold
                    });
                    if (!string.IsNullOrEmpty(item.SecondaryText))
                    {
                        paragraph.Inlines.Add(new Run
                        {
                            Text = item.SecondaryText,
                            Foreground = CommandBrush,
                            FontWeight = FontWeights.SemiBold
                        });
                    }

                    AppendPlainLog(item.Text + item.SecondaryText);
                    break;

                case OutputChunkKind.StdErr:
                    paragraph.Inlines.Add(new Run
                    {
                        Text = item.Text,
                        Foreground = StdErrBrush
                    });
                    AppendPlainLog(item.Text);
                    break;

                case OutputChunkKind.Info:
                    paragraph.Inlines.Add(new Run
                    {
                        Text = item.Text,
                        Foreground = MetaBrush
                    });
                    AppendPlainLog(item.Text);
                    break;

                case OutputChunkKind.Success:
                    paragraph.Inlines.Add(new Run
                    {
                        Text = item.Text,
                        Foreground = SuccessConsoleBrush
                    });
                    AppendPlainLog(item.Text);
                    break;

                case OutputChunkKind.Warning:
                    paragraph.Inlines.Add(new Run
                    {
                        Text = item.Text,
                        Foreground = WarningConsoleBrush
                    });
                    AppendPlainLog(item.Text);
                    break;

                default:
                    paragraph.Inlines.Add(new Run
                    {
                        Text = item.Text,
                        Foreground = StdOutBrush
                    });
                    AppendPlainLog(item.Text);
                    break;
            }

            _outputRichText.Blocks.Add(paragraph);
        }

        while (_outputRichText.Blocks.Count > MaxRenderedBlocks)
        {
            _outputRichText.Blocks.RemoveAt(0);
        }

        if (appendedAny)
        {
            _outputScrollViewer.UpdateLayout();
            _outputScrollViewer.ChangeView(null, _outputScrollViewer.ScrollableHeight, null, disableAnimation: true);
        }

        // If more items arrived while flushing this batch, schedule another UI slice cleanly.
        if (!_pendingOutput.IsEmpty && Interlocked.Exchange(ref _flushPending, 1) == 0)
        {
            _context.Workbench.DispatchOnUIThread(FlushPendingOutputOnUi);
        }
    }

    private void AppendPlainLog(string line)
    {
        if (_plainLog.Length > 0)
        {
            _plainLog.AppendLine();
        }

        _plainLog.Append(line);
        if (_plainLog.Length > MaxPlainLogChars)
        {
            _plainLog.Remove(0, _plainLog.Length - (MaxPlainLogChars / 2));
        }
    }

    private void SetRunningUiState(bool running, string statusMessage, Brush? dotBrush = null)
    {
        _stopButton.IsEnabled = running;
        _runButton.IsEnabled = !running;
        _shellCombo.IsEnabled = !running;
        _runningRing.IsActive = running;
        _runningRing.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
        _statusDot.Visibility = running ? Visibility.Collapsed : Visibility.Visible;
        _statusDot.Background = dotBrush ?? TerminalThemeHelper.SuccessBrush(this);
        _statusText.Text = statusMessage;

        if (running)
        {
            UpdateExitBadge("Running...", ExitBadgeKind.Running);
            _stopButton.Foreground = TerminalThemeHelper.ErrorBrush(this);
        }
        else
        {
            _stopButton.Foreground = TerminalThemeHelper.PrimaryText(this);
        }
    }

    private void UpdateExitBadge(string text, ExitBadgeKind kind)
    {
        _exitBadgeKind = kind;
        _exitBadgeText.Text = text;
        ApplyExitBadgeForeground();
    }

    private void ApplyExitBadgeForeground()
    {
        _exitBadgeText.Foreground = _exitBadgeKind switch
        {
            ExitBadgeKind.Running => TerminalThemeHelper.AccentText(this),
            ExitBadgeKind.Success => TerminalThemeHelper.SuccessBrush(this),
            ExitBadgeKind.Warning => TerminalThemeHelper.WarningBrush(this),
            ExitBadgeKind.Error => TerminalThemeHelper.ErrorBrush(this),
            _ => TerminalThemeHelper.SecondaryText(this)
        };
    }

    private string GetShortPromptPrefix() => _selectedShell == ShellKind.PowerShell ? "PS >" : "CMD >";

    private void UpdateShellToolTip()
    {
        string exe = _runner.ResolveShellExecutable(_selectedShell);
        ToolTipService.SetToolTip(_shellCombo, $"Shell engine: {_runner.GetShellDisplayName(_selectedShell)} ({exe})");
    }

    private void ApplyTheme()
    {
        _rootGrid.Background = TerminalThemeHelper.LayerBackground(this);
        _topBarBorder.Background = TerminalThemeHelper.CardBackground(this);
        _topBarBorder.BorderBrush = TerminalThemeHelper.DividerBrush(this);
        _consoleBorder.BorderBrush = TerminalThemeHelper.ConsoleBorder(this);
        _inputBarBorder.Background = TerminalThemeHelper.CardBackground(this);
        _inputBarBorder.BorderBrush = TerminalThemeHelper.DividerBrush(this);
        _promptBadge.Background = TerminalThemeHelper.SubtleSurface(this);
        _promptBadge.BorderBrush = TerminalThemeHelper.CardBorder(this);
        _promptLabel.Foreground = TerminalThemeHelper.AccentText(this);
        _quickLabel.Foreground = TerminalThemeHelper.SecondaryText(this);
        _statusText.Foreground = TerminalThemeHelper.SecondaryText(this);
        _exitBadgeBorder.Background = TerminalThemeHelper.SubtleSurface(this);
        _exitBadgeBorder.BorderBrush = TerminalThemeHelper.CardBorder(this);
        ApplyExitBadgeForeground();
        if (!_isRunning)
        {
            _statusDot.Background = _exitBadgeKind switch
            {
                ExitBadgeKind.Warning => TerminalThemeHelper.WarningBrush(this),
                ExitBadgeKind.Error => TerminalThemeHelper.ErrorBrush(this),
                _ => TerminalThemeHelper.SuccessBrush(this)
            };
            _stopButton.Foreground = TerminalThemeHelper.PrimaryText(this);
        }
        else
        {
            _stopButton.Foreground = TerminalThemeHelper.ErrorBrush(this);
        }
    }

    private static string FormatElapsed(long elapsedMs) =>
        elapsedMs >= 1000
            ? $"{elapsedMs / 1000.0:F2} s"
            : $"{elapsedMs} ms";

    private static string Truncate(string value, int maxLength) =>
        value.Length <= maxLength ? value : value[..(maxLength - 1)] + "…";
}
