using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Toolbox.Contracts;
using Toolbox.Extension.DocumentStudio.Core;
using Toolbox.Extension.DocumentStudio.UI;
using Windows.Storage;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace Toolbox.Extension.DocumentStudio;

/// <summary>
/// Dynamically loaded WinUI Toolbox Extension #17: Document Studio.
/// Generates PDF / DOCX / XLSX documents and extracts text/data from PDF, DOCX, XLSX, and images (Windows OCR).
/// </summary>
public sealed class DocumentStudioExtension : IToolboxExtension
{
    public const string ExtensionId = "toolbox.document-studio";
    public const string ActivityId = "toolbox.document-studio.activity";
    public const string StatusBarItemId = "toolbox.document-studio.status";

    public const string CmdOpen = "documentStudio.open";
    public const string CmdGenerate = "documentStudio.generate";
    public const string CmdExtractFile = "documentStudio.extractFile";
    public const string CmdOpenJobs = "documentStudio.openJobs";

    public const string FileActionExtractDoc = "toolbox.document-studio.action.extractDoc";
    public const string FileActionOcrImage = "toolbox.document-studio.action.ocrImage";

    private const string SettingsRecentOutputsKey = "recentOutputs";
    private const string SettingsJobHistoryKey = "jobHistory";

    private IExtensionContext? _context;
    private DocumentJobQueue? _jobQueue;
    private DocumentStudioTabView? _activeTab;
    private string? _activeTabId;
    private DocumentSidebarView? _sidebarView;
    private int _tabCounter;

    public void Activate(IExtensionContext context)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));

        _jobQueue = new DocumentJobQueue(
            maxConcurrency: 2,
            persistSummaries: summaries => _context?.Settings.Set(ExtensionId, SettingsJobHistoryKey, summaries.ToList()));

        try
        {
            List<DocumentJobSummary>? savedHistory = _context.Settings.Get<List<DocumentJobSummary>>(ExtensionId, SettingsJobHistoryKey);
            _jobQueue.LoadHistory(savedHistory);
        }
        catch
        {
            // Ignore malformed persisted history.
        }

        // 1. Register Activity Bar item (Order 170, Document glyph \uE8A5)
        context.Workbench.RegisterActivityBarItem(new ActivityBarContribution
        {
            Id = ActivityId,
            Title = "Document Studio",
            IconGlyph = "\uE8A5",
            Order = 170,
            ExtensionId = ExtensionId,
            CreateSidebarView = CreateSidebarView,
            CreateDefaultMainView = CreateDefaultMainView,
            DefaultCommandId = CmdOpen
        });

        // 2. Register Commands
        context.Commands.RegisterCommand(
            new CommandContribution
            {
                Id = CmdOpen,
                Title = "Open Document Studio",
                Category = "Document Studio",
                IconGlyph = "\uE8A5",
                ExtensionId = ExtensionId
            },
            _ => RunOnUiThreadAsync(() =>
            {
                OpenOrSwitchTab(DocumentStudioMode.Generate);
                return Task.CompletedTask;
            }));

        context.Commands.RegisterCommand(
            new CommandContribution
            {
                Id = CmdGenerate,
                Title = "Generate Document (PDF / DOCX / XLSX)",
                Category = "Document Studio",
                IconGlyph = "\uE70F",
                ExtensionId = ExtensionId
            },
            _ => RunOnUiThreadAsync(() =>
            {
                OpenOrSwitchTab(DocumentStudioMode.Generate);
                return Task.CompletedTask;
            }));

        context.Commands.RegisterCommand(
            new CommandContribution
            {
                Id = CmdExtractFile,
                Title = "Extract / OCR File in Document Studio",
                Category = "Document Studio",
                IconGlyph = "\uE8E5",
                ExtensionId = ExtensionId
            },
            HandleExtractFileCommandAsync);

        context.Commands.RegisterCommand(
            new CommandContribution
            {
                Id = CmdOpenJobs,
                Title = "Open Document Jobs & History",
                Category = "Document Studio",
                IconGlyph = "\uE81C",
                ExtensionId = ExtensionId
            },
            _ => RunOnUiThreadAsync(() =>
            {
                OpenOrSwitchTab(DocumentStudioMode.Jobs);
                return Task.CompletedTask;
            }));

        // 3. Register File Context Actions
        context.FileActions.RegisterFileAction(new FileActionContribution
        {
            Id = FileActionExtractDoc,
            Title = "Extract with Document Studio",
            IconGlyph = "\uE8A5",
            Extensions = [".pdf", ".docx", ".xlsx"],
            CommandId = CmdExtractFile,
            Priority = 95,
            Category = "Document Studio",
            SupportsMultiSelect = false,
            ExtensionId = ExtensionId
        });

        context.FileActions.RegisterFileAction(new FileActionContribution
        {
            Id = FileActionOcrImage,
            Title = "OCR with Document Studio",
            IconGlyph = "\uE8A5",
            Extensions = [".png", ".jpg", ".jpeg", ".bmp", ".tif", ".tiff"],
            CommandId = CmdExtractFile,
            Priority = 80,
            Category = "Document Studio",
            SupportsMultiSelect = false,
            ExtensionId = ExtensionId
        });

        // 4. Initial Status Bar item
        try
        {
            UpdateStatusBar();
        }
        catch
        {
            // Safe for headless activation tests.
        }

        context.Logger.Info("DocumentStudio", "Activated Document Studio (PDF/DOCX/XLSX generation, extraction, Windows OCR, async job queue).");
    }

    public void Deactivate()
    {
        try
        {
            _jobQueue?.CancelAll();
            _jobQueue?.Dispose();
        }
        catch
        {
            // Ignore shutdown errors.
        }

        if (_context is not null)
        {
            _context.Workbench.RemoveStatusBarItem(StatusBarItemId);
            _context.FileActions.UnregisterByExtension(ExtensionId);
            _context.Logger.Info("DocumentStudio", "Deactivated Document Studio extension.");
        }

        _jobQueue = null;
        _activeTab = null;
        _activeTabId = null;
        _sidebarView = null;
        _context = null;
    }

    private UIElement CreateSidebarView()
    {
        _sidebarView = new DocumentSidebarView(
            onOpenMode: mode => OpenOrSwitchTab(mode),
            onSelectTemplate: template =>
            {
                DocumentStudioTabView tab = OpenOrSwitchTab(DocumentStudioMode.Generate);
                tab.LoadTemplate(template);
            },
            getRecentOutputs: GetRecentOutputs,
            onOpenRecentOutput: path =>
            {
                if (File.Exists(path))
                {
                    DocumentStudioTabView tab = OpenOrSwitchTab(DocumentStudioMode.Extract);
                    tab.StartExtractForFile(path);
                }
                else
                {
                    _context?.Workbench.ShowNotification("File Missing", $"Could not find '{path}'.", NotificationLevel.Warning);
                }
            });
        return _sidebarView;
    }

    private UIElement CreateDefaultMainView()
    {
        if (_context is null || _jobQueue is null)
        {
            throw new InvalidOperationException("Extension has not been activated.");
        }

        var view = new DocumentStudioTabView(_context, _jobQueue, RecordRecentOutput, UpdateStatusBar);
        _activeTab = view;
        return view;
    }

    private DocumentStudioTabView OpenOrSwitchTab(DocumentStudioMode mode)
    {
        if (_context is null || _jobQueue is null)
        {
            throw new InvalidOperationException("Extension has not been activated.");
        }

        if (_activeTab is not null && !string.IsNullOrEmpty(_activeTabId))
        {
            IReadOnlyList<string> openTabs = _context.Workbench.GetOpenTabIds();
            if (openTabs.Contains(_activeTabId, StringComparer.Ordinal))
            {
                _context.Workbench.FocusTab(_activeTabId);
                _activeTab.SwitchMode(mode);
                return _activeTab;
            }
        }

        _tabCounter++;
        string tabId = $"documentStudio.tab.{_tabCounter}";
        string title = _tabCounter == 1 ? "Document Studio" : $"Document Studio {_tabCounter}";
        var view = new DocumentStudioTabView(_context, _jobQueue, RecordRecentOutput, UpdateStatusBar);
        view.SwitchMode(mode);
        _activeTab = view;
        _activeTabId = tabId;

        _context.Workbench.OpenTab(new TabDescriptor
        {
            Id = tabId,
            Title = title,
            Tooltip = "Document Studio — Generate & Extract PDF, DOCX, XLSX, OCR",
            IconGlyph = "\uE8A5",
            ExtensionId = ExtensionId,
            ContentFactory = () => view,
            CanClose = true,
            ReuseExisting = false
        });

        return view;
    }

    private async Task HandleExtractFileCommandAsync(object? argument)
    {
        if (_context is null) return;

        string? filePath = argument as string;
        if (string.IsNullOrWhiteSpace(filePath) && argument is IEnumerable<string> many)
        {
            filePath = many.FirstOrDefault(s => !string.IsNullOrWhiteSpace(s));
        }

        if (string.IsNullOrWhiteSpace(filePath))
        {
            filePath = await RunOnUiThreadAsync(async () =>
            {
                var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
                foreach (string ext in new[] { ".pdf", ".docx", ".xlsx", ".png", ".jpg", ".jpeg", ".bmp", ".tif", ".tiff", "*" })
                {
                    picker.FileTypeFilter.Add(ext);
                }

                if (_context.MainWindowHandle != IntPtr.Zero)
                {
                    InitializeWithWindow.Initialize(picker, _context.MainWindowHandle);
                }

                StorageFile? file = await picker.PickSingleFileAsync();
                return file?.Path;
            });
        }

        if (string.IsNullOrWhiteSpace(filePath)) return;

        if (!File.Exists(filePath))
        {
            _context.Workbench.ShowNotification("File Not Found", $"Could not locate '{filePath}'.", NotificationLevel.Error);
            return;
        }

        await RunOnUiThreadAsync(() =>
        {
            DocumentStudioTabView tab = OpenOrSwitchTab(DocumentStudioMode.Extract);
            tab.StartExtractForFile(filePath);
            return Task.CompletedTask;
        });
    }

    private IReadOnlyList<string> GetRecentOutputs()
    {
        if (_context is null) return Array.Empty<string>();
        try
        {
            return _context.Settings.Get<List<string>>(ExtensionId, SettingsRecentOutputsKey) ?? new List<string>();
        }
        catch
        {
            return Array.Empty<string>();
        }
    }

    private void RecordRecentOutput(string path)
    {
        if (_context is null || string.IsNullOrWhiteSpace(path)) return;
        try
        {
            List<string> recents = _context.Settings.Get<List<string>>(ExtensionId, SettingsRecentOutputsKey) ?? new List<string>();
            recents.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
            recents.Insert(0, path);
            if (recents.Count > 12)
            {
                recents.RemoveRange(12, recents.Count - 12);
            }
            _context.Settings.Set(ExtensionId, SettingsRecentOutputsKey, recents);
            _sidebarView?.RefreshRecentOutputs();
        }
        catch
        {
            // Ignore settings write failure.
        }
    }

    private void UpdateStatusBar()
    {
        if (_context is null || _jobQueue is null) return;

        IReadOnlyList<DocumentJob> jobs = _jobQueue.GetJobsSnapshot();
        string text;
        if (jobs.Count == 0)
        {
            text = "Docs: 0 jobs · Ready";
        }
        else
        {
            DocumentJob latest = jobs[0];
            string state = latest.Status switch
            {
                DocumentJobStatus.Succeeded => "last OK",
                DocumentJobStatus.Failed => "last ERR",
                DocumentJobStatus.Cancelled => "last CANCEL",
                DocumentJobStatus.Running => "running",
                _ => "queued"
            };
            text = $"Docs: {jobs.Count} job{(jobs.Count == 1 ? "" : "s")} · {state}";
        }

        _context.Workbench.SetStatusBarItem(new StatusBarItem
        {
            Id = StatusBarItemId,
            Text = text,
            Tooltip = "Document Studio — click to open Jobs & History",
            Alignment = StatusBarAlignment.Right,
            Priority = 170,
            CommandId = CmdOpenJobs,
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

    private Task<T> RunOnUiThreadAsync<T>(Func<Task<T>> action)
    {
        if (_context is null) return Task.FromResult(default(T)!);

        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        _context.Workbench.DispatchOnUIThread(async () =>
        {
            try
            {
                T result = await action();
                tcs.TrySetResult(result);
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        });
        return tcs.Task;
    }
}
