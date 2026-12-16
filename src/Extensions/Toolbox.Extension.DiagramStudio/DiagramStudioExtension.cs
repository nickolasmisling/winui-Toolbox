using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Toolbox.Contracts;
using Toolbox.Extension.DiagramStudio.Core;
using Toolbox.Extension.DiagramStudio.UI;
using Windows.Storage;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace Toolbox.Extension.DiagramStudio;

/// <summary>
/// Dynamically loaded WinUI Toolbox Extension #12: Mermaid &amp; Architecture Diagram Studio.
/// Zero-WebView2 native WinUI 3 vector diagram studio supporting Flowcharts, Sequence Diagrams,
/// and ER Diagrams with cycle-safe auto-layout, interactive Canvas, Zoom/Fit, and SVG/MMD export.
/// </summary>
public sealed class DiagramStudioExtension : IToolboxExtension
{
    public const string ExtensionId = "toolbox.diagram-studio";
    public const string ActivityId = "toolbox.diagram-studio.activity";
    public const string StatusBarItemId = "toolbox.diagram-studio.status";

    public const string CmdOpenStudio = "diagramStudio.openStudio";
    public const string CmdOpenFile = "diagramStudio.openFile";
    public const string CmdExportSvg = "diagramStudio.exportSvg";
    public const string CmdOpenTemplate = "diagramStudio.openTemplate";

    public const string FileActionOpenMermaid = "toolbox.diagram-studio.action.openMermaid";

    private IExtensionContext? _context;
    private DiagramStore? _store;
    private int _tabCounter;
    private DiagramStudioTabView? _activeTab;
    private readonly Dictionary<string, DiagramStudioTabView> _fileTabs = new(StringComparer.OrdinalIgnoreCase);

    public void Activate(IExtensionContext context)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));

        _store = new DiagramStore(
            loadSetting: key => _context.Settings.Get<string>(ExtensionId, key),
            saveSetting: (key, value) => _context.Settings.Set(ExtensionId, key, value));

        // 1. Register Activity Bar item (Order 120, Relationship/Diagram glyph \uF0B9)
        context.Workbench.RegisterActivityBarItem(new ActivityBarContribution
        {
            Id = ActivityId,
            Title = "Diagram Studio",
            IconGlyph = "\uF0B9",
            Order = 120,
            ExtensionId = ExtensionId,
            CreateSidebarView = CreateSidebarView,
            CreateDefaultMainView = CreateDefaultMainView,
            DefaultCommandId = CmdOpenStudio
        });

        // 2. Register Commands
        context.Commands.RegisterCommand(
            new CommandContribution
            {
                Id = CmdOpenStudio,
                Title = "New Diagram Studio Tab",
                Category = "Diagram Studio",
                IconGlyph = "\uF0B9",
                ExtensionId = ExtensionId
            },
            _ => RunOnUiThreadAsync(() =>
            {
                OpenNewBlankDiagramTab();
                return Task.CompletedTask;
            }));

        context.Commands.RegisterCommand(
            new CommandContribution
            {
                Id = CmdOpenFile,
                Title = "Open Mermaid File (.mmd / .mermaid)",
                Category = "Diagram Studio",
                IconGlyph = "\uE8E5",
                ExtensionId = ExtensionId
            },
            HandleOpenFileCommandAsync);

        context.Commands.RegisterCommand(
            new CommandContribution
            {
                Id = CmdExportSvg,
                Title = "Export Active Diagram as SVG (.svg)",
                Category = "Diagram Studio",
                IconGlyph = "\uEDE1",
                ExtensionId = ExtensionId
            },
            _ => RunOnUiThreadAsync(async () =>
            {
                if (_activeTab is null)
                {
                    OpenTemplateTab(DiagramTemplates.Default, inSplit: false);
                }
                if (_activeTab is not null)
                {
                    await _activeTab.ExportSvgAsync();
                }
            }));

        context.Commands.RegisterCommand(
            new CommandContribution
            {
                Id = CmdOpenTemplate,
                Title = "Open Architecture Diagram Template",
                Category = "Diagram Studio",
                IconGlyph = "\uE8FD",
                ExtensionId = ExtensionId
            },
            arg => RunOnUiThreadAsync(() =>
            {
                DiagramTemplate template = DiagramTemplates.FindById(arg as string);
                OpenTemplateTab(template, inSplit: false);
                return Task.CompletedTask;
            }));

        // 3. Register Dynamic File Context Action for .mmd / .mermaid
        context.FileActions.RegisterFileAction(new FileActionContribution
        {
            Id = FileActionOpenMermaid,
            Title = "Open in Diagram Studio",
            IconGlyph = "\uF0B9",
            Extensions = [".mmd", ".mermaid"],
            CommandId = CmdOpenFile,
            Priority = 100,
            Category = "Diagram Studio",
            SupportsMultiSelect = false,
            ExtensionId = ExtensionId
        });

        // 4. Initial Status Bar indicator
        DiagramDocument defaultDoc = MermaidParser.Parse(DiagramTemplates.Default.Code);
        UpdateStatusBar(defaultDoc.StatusBarSummary);

        context.Logger.Info("DiagramStudio", "Activated Mermaid & Architecture Diagram Studio extension (Flowchart, Sequence, ER, SVG export).");
    }

    public void Deactivate()
    {
        if (_context is not null)
        {
            _context.Workbench.RemoveStatusBarItem(StatusBarItemId);
            _context.FileActions.UnregisterByExtension(ExtensionId);
            _context.Logger.Info("DiagramStudio", "Deactivated Mermaid & Architecture Diagram Studio extension.");
        }

        _fileTabs.Clear();
        _activeTab = null;
        _store = null;
        _context = null;
    }

    private UIElement CreateSidebarView()
    {
        EnsureActivated();
        return new DiagramSidebarView(
            store: _store!,
            onNewDiagram: OpenNewBlankDiagramTab,
            onOpenFile: () => _ = _context!.Commands.ExecuteCommandAsync(CmdOpenFile),
            onTemplateSelected: OpenTemplateTab,
            onSnippetInsert: InsertSnippetIntoActiveTab,
            onSavedDiagramSelected: OpenSavedDiagramTab,
            onSavedDiagramDelete: DeleteSavedDiagram);
    }

    private UIElement CreateDefaultMainView()
    {
        EnsureActivated();
        DiagramTemplate starter = DiagramTemplates.Default;
        _tabCounter++;
        string tabId = $"diagramStudio.default.{_tabCounter}";
        var view = new DiagramStudioTabView(
            _context!,
            _store!,
            tabId,
            starter.Name,
            starter.Code,
            savedDiagramId: null,
            diskFilePath: null,
            onActiveDocumentChanged: OnActiveDocumentUpdated,
            onTabTitleChanged: OnTabTitleChanged);
        _activeTab = view;
        return view;
    }

    private void OpenNewBlankDiagramTab()
    {
        if (_context is null || _store is null) return;

        _tabCounter++;
        string tabId = $"diagramStudio.new.{_tabCounter}";
        string name = _tabCounter == 1 ? "New Diagram" : $"Diagram {_tabCounter}";
        string starterCode = _tabCounter == 1
            ? DiagramTemplates.Default.Code
            : DiagramTemplates.CreateBlankDiagram(DiagramKind.Flowchart);

        var view = new DiagramStudioTabView(
            _context,
            _store,
            tabId,
            name,
            starterCode,
            savedDiagramId: null,
            diskFilePath: null,
            onActiveDocumentChanged: OnActiveDocumentUpdated,
            onTabTitleChanged: OnTabTitleChanged);
        _activeTab = view;

        _context.Workbench.OpenTab(new TabDescriptor
        {
            Id = tabId,
            Title = name,
            Tooltip = "Mermaid & Architecture Diagram Studio",
            IconGlyph = "\uF0B9",
            ExtensionId = ExtensionId,
            ContentFactory = () => view,
            CanClose = true,
            ReuseExisting = false
        });
    }

    private void OpenTemplateTab(DiagramTemplate template, bool inSplit)
    {
        if (_context is null || _store is null) return;

        _tabCounter++;
        string tabId = $"diagramStudio.template.{template.Id}.{_tabCounter}";
        var view = new DiagramStudioTabView(
            _context,
            _store,
            tabId,
            template.Name,
            template.Code,
            savedDiagramId: null,
            diskFilePath: null,
            onActiveDocumentChanged: OnActiveDocumentUpdated,
            onTabTitleChanged: OnTabTitleChanged);
        _activeTab = view;

        var descriptor = new TabDescriptor
        {
            Id = tabId,
            Title = template.Name,
            Tooltip = template.Description,
            IconGlyph = "\uF0B9",
            ExtensionId = ExtensionId,
            ContentFactory = () => view,
            CanClose = true,
            ReuseExisting = false
        };

        if (inSplit) _context.Workbench.OpenTabInSplit(descriptor);
        else _context.Workbench.OpenTab(descriptor);
    }

    private void OpenSavedDiagramTab(SavedDiagramItem item)
    {
        if (_context is null || _store is null) return;

        string tabId = $"diagramStudio.saved.{item.Id}";
        bool createdNew = false;

        DiagramStudioTabView CreateView()
        {
            createdNew = true;
            var view = new DiagramStudioTabView(
                _context,
                _store,
                tabId,
                item.Name,
                item.Code,
                savedDiagramId: item.Id,
                diskFilePath: null,
                onActiveDocumentChanged: OnActiveDocumentUpdated,
                onTabTitleChanged: OnTabTitleChanged);
            _activeTab = view;
            return view;
        }

        _context.Workbench.OpenTab(new TabDescriptor
        {
            Id = tabId,
            Title = item.Name,
            Tooltip = $"Saved diagram ({item.Kind})",
            IconGlyph = "\uF0B9",
            ExtensionId = ExtensionId,
            ContentFactory = CreateView,
            CanClose = true,
            ReuseExisting = true
        });

        if (!createdNew)
        {
            _context.Workbench.FocusTab(tabId);
        }
    }

    private void DeleteSavedDiagram(string id)
    {
        if (_store is null || _context is null) return;
        if (_store.DeleteDiagram(id))
        {
            _context.Workbench.ShowNotification("Diagram Deleted", "Removed diagram from library.", NotificationLevel.Info);
        }
    }

    private void InsertSnippetIntoActiveTab(DiagramSnippet snippet)
    {
        if (_context is null) return;

        if (_activeTab is null || !_context.Workbench.GetOpenTabIds().Contains(_activeTab.TabId, StringComparer.Ordinal))
        {
            OpenNewBlankDiagramTab();
        }

        if (_activeTab is not null)
        {
            _context.Workbench.FocusTab(_activeTab.TabId);
            _activeTab.InsertSnippet(snippet);
        }
    }

    private async Task HandleOpenFileCommandAsync(object? argument)
    {
        if (_context is null || _store is null) return;

        string? filePath = argument as string;
        if (string.IsNullOrWhiteSpace(filePath) && argument is IEnumerable<string> many)
        {
            filePath = many.FirstOrDefault(s => !string.IsNullOrWhiteSpace(s));
        }

        if (string.IsNullOrWhiteSpace(filePath))
        {
            filePath = await RunOnUiThreadAsync(async () =>
            {
                var picker = new FileOpenPicker
                {
                    SuggestedStartLocation = PickerLocationId.DocumentsLibrary
                };
                picker.FileTypeFilter.Add(".mmd");
                picker.FileTypeFilter.Add(".mermaid");
                picker.FileTypeFilter.Add(".md");
                picker.FileTypeFilter.Add("*");

                if (_context.MainWindowHandle != IntPtr.Zero)
                {
                    InitializeWithWindow.Initialize(picker, _context.MainWindowHandle);
                }

                StorageFile? picked = await picker.PickSingleFileAsync();
                return picked?.Path;
            });
        }

        if (string.IsNullOrWhiteSpace(filePath)) return;

        if (!File.Exists(filePath))
        {
            _context.Workbench.ShowNotification("File Not Found", $"Could not locate '{filePath}'.", NotificationLevel.Error);
            return;
        }

        string rawContent;
        try
        {
            rawContent = await File.ReadAllTextAsync(filePath);
        }
        catch (Exception ex)
        {
            _context.Logger.Error("DiagramStudio", $"Failed to read diagram file '{filePath}'.", ex);
            _context.Workbench.ShowNotification("Read Failed", ex.Message, NotificationLevel.Error);
            return;
        }

        string mermaidSource = filePath.EndsWith(".md", StringComparison.OrdinalIgnoreCase)
            ? MermaidParser.ExtractMermaidSource(rawContent)
            : rawContent;

        string fileName = Path.GetFileName(filePath);
        string title = Path.GetFileNameWithoutExtension(filePath);
        string tabId = $"diagramStudio.file.{filePath.ToLowerInvariant()}";

        await RunOnUiThreadAsync(() =>
        {
            bool createdNew = false;

            DiagramStudioTabView CreateFileView()
            {
                createdNew = true;
                var view = new DiagramStudioTabView(
                    _context,
                    _store,
                    tabId,
                    title,
                    mermaidSource,
                    savedDiagramId: null,
                    diskFilePath: filePath,
                    onActiveDocumentChanged: OnActiveDocumentUpdated,
                    onTabTitleChanged: OnTabTitleChanged);
                _fileTabs[filePath] = view;
                _activeTab = view;
                return view;
            }

            _context.Workbench.OpenTab(new TabDescriptor
            {
                Id = tabId,
                Title = fileName,
                Tooltip = filePath,
                IconGlyph = "\uF0B9",
                ExtensionId = ExtensionId,
                ContentFactory = CreateFileView,
                CanClose = true,
                ReuseExisting = true
            });

            if (!createdNew && _fileTabs.TryGetValue(filePath, out DiagramStudioTabView? existing))
            {
                existing.LoadSource(title, mermaidSource, savedDiagramId: null, diskFilePath: filePath);
                _activeTab = existing;
            }

            _context.Workbench.ShowNotification(
                "Diagram Loaded",
                $"Opened '{fileName}' in Diagram Studio.",
                NotificationLevel.Success);

            return Task.CompletedTask;
        });
    }

    private void OnActiveDocumentUpdated(DiagramStudioTabView tab, DiagramDocument doc)
    {
        _activeTab = tab;
        UpdateStatusBar(doc.StatusBarSummary);
    }

    private void OnTabTitleChanged(string tabId, string newTitle)
    {
        _context?.Workbench.UpdateTabTitle(tabId, newTitle);
    }

    private void UpdateStatusBar(string text)
    {
        if (_context is null) return;

        _context.Workbench.SetStatusBarItem(new StatusBarItem
        {
            Id = StatusBarItemId,
            Text = text,
            Tooltip = "Mermaid & Architecture Diagram Studio — click to open a new diagram",
            Alignment = StatusBarAlignment.Right,
            Priority = 120,
            CommandId = CmdOpenStudio,
            ExtensionId = ExtensionId
        });
    }

    private void EnsureActivated()
    {
        if (_context is null || _store is null)
        {
            throw new InvalidOperationException("DiagramStudioExtension has not been activated.");
        }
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
