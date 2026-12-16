using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Toolbox.Contracts;
using Toolbox.Extension.PublishingStudio.Core;
using Toolbox.Extension.PublishingStudio.UI;
using Windows.Storage;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace Toolbox.Extension.PublishingStudio;

/// <summary>
/// Dynamically loaded WinUI Toolbox Extension #18: Publishing Studio.
/// Combines Report Composer (with Design Doc / ADR / Postmortem templates, TOC, footnotes, safe MD/HTML export),
/// Transcript Workspace (SRT/VTT/plain parser, analytics, ReDoS-safe search), and Design References Library.
/// </summary>
public sealed class PublishingStudioExtension : IToolboxExtension
{
    public const string ExtensionId = "toolbox.publishing-studio";
    public const string ActivityId = "toolbox.publishing-studio.activity";
    public const string StatusBarItemId = "toolbox.publishing-studio.status";

    public const string CmdOpenComposer = "publishingStudio.openComposer";
    public const string CmdNewDesignDoc = "publishingStudio.newDesignDoc";
    public const string CmdOpenTranscript = "publishingStudio.openTranscript";
    public const string CmdOpenReferences = "publishingStudio.openReferences";

    public const string FileActionOpenTranscript = "toolbox.publishing-studio.action.openTranscript";

    private IExtensionContext? _context;
    private ReportStore _reportStore = new();
    private DesignReferenceStore _refStore = new(seedDefaults: true);
    private readonly List<string> _recentTranscripts = new();

    private PublishingStudioTabView? _activeTab;
    private PublishingSidebarView? _sidebarView;
    private string? _activeTabId;
    private int _tabCounter;

    public void Activate(IExtensionContext context)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _reportStore = new ReportStore();
        _refStore = new DesignReferenceStore(seedDefaults: true);

        string defaultLib = DesignReferenceStore.GetDefaultLibraryPath();
        if (File.Exists(defaultLib))
        {
            try
            {
                _refStore.LoadFromFile(defaultLib);
            }
            catch (Exception ex)
            {
                context.Logger.Warning("PublishingStudio", $"Could not load saved references library: {ex.Message}");
            }
        }

        context.Workbench.RegisterActivityBarItem(new ActivityBarContribution
        {
            Id = ActivityId,
            Title = "Publishing Studio",
            IconGlyph = "\uE82D",
            Order = 180,
            ExtensionId = ExtensionId,
            CreateSidebarView = CreateSidebarView,
            CreateDefaultMainView = CreateDefaultMainView,
            DefaultCommandId = CmdOpenComposer
        });

        context.Commands.RegisterCommand(
            new CommandContribution
            {
                Id = CmdOpenComposer,
                Title = "Open Report Composer",
                Category = "Publishing Studio",
                IconGlyph = "\uE8A5",
                ExtensionId = ExtensionId
            },
            _ => RunOnUiThreadAsync(() =>
            {
                OpenOrSwitchTab(PublishingMode.ReportComposer);
                return Task.CompletedTask;
            }));

        context.Commands.RegisterCommand(
            new CommandContribution
            {
                Id = CmdNewDesignDoc,
                Title = "New Design Doc",
                Category = "Publishing Studio",
                IconGlyph = "\uE8A5",
                ExtensionId = ExtensionId
            },
            _ => RunOnUiThreadAsync(() =>
            {
                PublishingStudioTabView tab = OpenOrSwitchTab(PublishingMode.ReportComposer);
                tab.NewTemplate(ReportTemplateKind.DesignDoc);
                return Task.CompletedTask;
            }));

        context.Commands.RegisterCommand(
            new CommandContribution
            {
                Id = CmdOpenTranscript,
                Title = "Open in Transcript Workspace",
                Category = "Publishing Studio",
                IconGlyph = "\uE8BD",
                ExtensionId = ExtensionId
            },
            HandleOpenTranscriptCommandAsync);

        context.Commands.RegisterCommand(
            new CommandContribution
            {
                Id = CmdOpenReferences,
                Title = "Open Design References",
                Category = "Publishing Studio",
                IconGlyph = "\uE82D",
                ExtensionId = ExtensionId
            },
            _ => RunOnUiThreadAsync(() =>
            {
                OpenOrSwitchTab(PublishingMode.DesignReferences);
                return Task.CompletedTask;
            }));

        context.FileActions.RegisterFileAction(new FileActionContribution
        {
            Id = FileActionOpenTranscript,
            Title = "Open in Transcript Workspace",
            IconGlyph = "\uE8BD",
            Extensions = [".srt", ".vtt"],
            CommandId = CmdOpenTranscript,
            Priority = 100,
            Category = "Publishing Studio",
            SupportsMultiSelect = false,
            ExtensionId = ExtensionId
        });

        UpdateStatusBar();
        context.Logger.Info("PublishingStudio", "Activated Publishing Studio extension (Report Composer, Transcript Workspace, Design References).");
    }

    public void Deactivate()
    {
        if (_context is not null)
        {
            _context.Workbench.RemoveStatusBarItem(StatusBarItemId);
            _context.FileActions.UnregisterByExtension(ExtensionId);
            _context.Logger.Info("PublishingStudio", "Deactivated Publishing Studio extension.");
        }

        _activeTab = null;
        _sidebarView = null;
        _activeTabId = null;
        _context = null;
    }

    private UIElement CreateSidebarView()
    {
        _sidebarView = new PublishingSidebarView(
            _reportStore,
            getRecentTranscripts: () => _recentTranscripts.ToList(),
            onOpenMode: mode => OpenOrSwitchTab(mode),
            onNewTemplate: kind =>
            {
                PublishingStudioTabView tab = OpenOrSwitchTab(PublishingMode.ReportComposer);
                tab.NewTemplate(kind);
            },
            onOpenSavedReport: path =>
            {
                PublishingStudioTabView tab = OpenOrSwitchTab(PublishingMode.ReportComposer);
                tab.OpenSavedReport(path);
            },
            onOpenTranscriptPath: path =>
            {
                PublishingStudioTabView tab = OpenOrSwitchTab(PublishingMode.TranscriptWorkspace);
                tab.OpenTranscriptFile(path);
            });
        return _sidebarView;
    }

    private UIElement CreateDefaultMainView()
    {
        if (_context is null)
        {
            throw new InvalidOperationException("Extension has not been activated.");
        }

        _activeTab = CreateTabView();
        return _activeTab;
    }

    private PublishingStudioTabView CreateTabView()
    {
        return new PublishingStudioTabView(
            _context!,
            _reportStore,
            _refStore,
            onCountsChanged: () =>
            {
                UpdateStatusBar();
                _sidebarView?.RefreshLists();
            },
            recordRecentTranscript: path =>
            {
                _recentTranscripts.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
                _recentTranscripts.Insert(0, path);
                if (_recentTranscripts.Count > 10) _recentTranscripts.RemoveAt(10);
                _sidebarView?.RefreshLists();
            });
    }

    private PublishingStudioTabView OpenOrSwitchTab(PublishingMode mode)
    {
        if (_context is null)
        {
            throw new InvalidOperationException("Extension has not been activated.");
        }

        if (_activeTab is not null && !string.IsNullOrEmpty(_activeTabId))
        {
            IReadOnlyList<string> openIds = _context.Workbench.GetOpenTabIds();
            if (openIds.Contains(_activeTabId, StringComparer.Ordinal))
            {
                _context.Workbench.FocusTab(_activeTabId);
                _activeTab.SwitchMode(mode);
                return _activeTab;
            }
        }

        _tabCounter++;
        string tabId = $"publishingStudio.tab.{_tabCounter}";
        PublishingStudioTabView view = CreateTabView();
        view.SwitchMode(mode);
        _activeTab = view;
        _activeTabId = tabId;

        _context.Workbench.OpenTab(new TabDescriptor
        {
            Id = tabId,
            Title = _tabCounter == 1 ? "Publishing Studio" : $"Publishing Studio {_tabCounter}",
            Tooltip = "Report Composer, Transcript Workspace & Design References",
            IconGlyph = "\uE82D",
            ExtensionId = ExtensionId,
            ContentFactory = () => view,
            CanClose = true,
            ReuseExisting = false
        });

        return view;
    }

    private Task HandleOpenTranscriptCommandAsync(object? arg)
    {
        return RunOnUiThreadAsync(async () =>
        {
            if (_context is null) return;

            string? filePath = arg as string;
            if (string.IsNullOrWhiteSpace(filePath))
            {
                var picker = new FileOpenPicker
                {
                    SuggestedStartLocation = PickerLocationId.DocumentsLibrary
                };
                picker.FileTypeFilter.Add(".srt");
                picker.FileTypeFilter.Add(".vtt");
                picker.FileTypeFilter.Add(".txt");
                InitializeWithWindow.Initialize(picker, _context.MainWindowHandle);
                StorageFile? picked = await picker.PickSingleFileAsync();
                filePath = picked?.Path;
            }

            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            {
                OpenOrSwitchTab(PublishingMode.TranscriptWorkspace);
                return;
            }

            PublishingStudioTabView tab = OpenOrSwitchTab(PublishingMode.TranscriptWorkspace);
            tab.OpenTranscriptFile(filePath);
        });
    }

    private void UpdateStatusBar()
    {
        if (_context is null) return;
        int reportCount = _reportStore.ListReports().Count;
        int refCount = _refStore.Items.Count;

        _context.Workbench.SetStatusBarItem(new StatusBarItem
        {
            Id = StatusBarItemId,
            Text = $"Publish: {reportCount} reports · {refCount} refs",
            Tooltip = "Publishing Studio — click to open Report Composer",
            Alignment = StatusBarAlignment.Right,
            Priority = 180,
            CommandId = CmdOpenComposer,
            ExtensionId = ExtensionId
        });
    }

    private Task RunOnUiThreadAsync(Func<Task> action)
    {
        if (_context is null) return Task.CompletedTask;

        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _context.Workbench.DispatchOnUIThread(async () =>
        {
            try
            {
                await action();
                tcs.TrySetResult();
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        });
        return tcs.Task;
    }
}
