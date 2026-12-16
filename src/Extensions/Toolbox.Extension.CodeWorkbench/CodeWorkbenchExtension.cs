using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Toolbox.Contracts;
using Toolbox.Extension.CodeWorkbench.Core;
using Toolbox.Extension.CodeWorkbench.UI;
using Windows.Storage;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace Toolbox.Extension.CodeWorkbench;

/// <summary>
/// Dynamically loaded WinUI Toolbox Extension #15: Code Workbench.
/// Integrates Multi-Tab Code Editor &amp; Runner (with Autocomplete &amp; Draft Recovery),
/// Static Diagnostics, Guarded Patch Review &amp; Undo, Test Explorer (.NET xUnit &amp; Python unittest),
/// and Multi-Runtime Library Explorer (.NET / Python / Node.js).
/// </summary>
public sealed class CodeWorkbenchExtension : IToolboxExtension
{
    public const string ExtensionId = "toolbox.code-workbench";
    public const string ActivityId = "toolbox.code-workbench.activity";
    public const string StatusBarItemId = "toolbox.code-workbench.status";

    public const string CmdOpenEditor = "codeWorkbench.openEditor";
    public const string CmdOpenFile = "codeWorkbench.openFile";
    public const string CmdOpenPatchReview = "codeWorkbench.openPatchReview";
    public const string CmdOpenTests = "codeWorkbench.openTests";
    public const string CmdOpenLibraries = "codeWorkbench.openLibraries";

    public const string FileActionOpenCode = "toolbox.code-workbench.action.openFile";
    public const string FileActionReviewPatch = "toolbox.code-workbench.action.reviewPatch";

    private readonly CodeDraftStore _draftStore = new();
    private readonly List<CodeWorkbenchTabView> _allViews = new();
    private readonly Dictionary<string, CodeWorkbenchTabView> _fileTabs = new(StringComparer.OrdinalIgnoreCase);

    private IExtensionContext? _context;
    private CodeWorkbenchSidebarView? _sidebarView;
    private CodeWorkbenchTabView? _activeTab;
    private string? _activeTabId;
    private int _tabCounter;

    public void Activate(IExtensionContext context)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));

        // 1. Activity Bar registration (Order 150, Code Workbench icon \uE945)
        context.Workbench.RegisterActivityBarItem(new ActivityBarContribution
        {
            Id = ActivityId,
            Title = "Code Workbench",
            IconGlyph = "\uE945",
            Order = 150,
            ExtensionId = ExtensionId,
            CreateSidebarView = CreateSidebarView,
            CreateDefaultMainView = CreateDefaultMainView,
            DefaultCommandId = CmdOpenEditor
        });

        // 2. Commands
        context.Commands.RegisterCommand(
            new CommandContribution
            {
                Id = CmdOpenEditor,
                Title = "New Code Editor Tab",
                Category = "Code Workbench",
                IconGlyph = "\uE945",
                ExtensionId = ExtensionId
            },
            _ => RunOnUiThreadAsync(() =>
            {
                OpenModeTab(CodeWorkbenchMode.Editor);
                return Task.CompletedTask;
            }));

        context.Commands.RegisterCommand(
            new CommandContribution
            {
                Id = CmdOpenFile,
                Title = "Open File in Code Workbench",
                Category = "Code Workbench",
                IconGlyph = "\uE8E5",
                ExtensionId = ExtensionId
            },
            HandleOpenFileCommandAsync);

        context.Commands.RegisterCommand(
            new CommandContribution
            {
                Id = CmdOpenPatchReview,
                Title = "Open Guarded Patch Review",
                Category = "Code Workbench",
                IconGlyph = "\uE8B8",
                ExtensionId = ExtensionId
            },
            HandleOpenPatchReviewCommandAsync);

        context.Commands.RegisterCommand(
            new CommandContribution
            {
                Id = CmdOpenTests,
                Title = "Open Test Explorer",
                Category = "Code Workbench",
                IconGlyph = "\uE9D5",
                ExtensionId = ExtensionId
            },
            _ => RunOnUiThreadAsync(() =>
            {
                OpenOrSwitchActiveTab(CodeWorkbenchMode.TestExplorer);
                return Task.CompletedTask;
            }));

        context.Commands.RegisterCommand(
            new CommandContribution
            {
                Id = CmdOpenLibraries,
                Title = "Open Library Explorer",
                Category = "Code Workbench",
                IconGlyph = "\uE8F1",
                ExtensionId = ExtensionId
            },
            _ => RunOnUiThreadAsync(() =>
            {
                OpenOrSwitchActiveTab(CodeWorkbenchMode.LibraryExplorer);
                return Task.CompletedTask;
            }));

        // 3. Dynamic File Context Actions
        context.FileActions.RegisterFileAction(new FileActionContribution
        {
            Id = FileActionOpenCode,
            Title = "Open in Code Workbench",
            IconGlyph = "\uE945",
            Extensions = [".cs", ".py", ".js", ".ts", ".ps1"],
            CommandId = CmdOpenFile,
            Priority = 85,
            Category = "Code Workbench",
            SupportsMultiSelect = false,
            ExtensionId = ExtensionId
        });

        context.FileActions.RegisterFileAction(new FileActionContribution
        {
            Id = FileActionReviewPatch,
            Title = "Review in Patch Review",
            IconGlyph = "\uE8B8",
            Extensions = [".patch", ".diff"],
            CommandId = CmdOpenPatchReview,
            Priority = 95,
            Category = "Code Workbench",
            SupportsMultiSelect = false,
            ExtensionId = ExtensionId
        });

        // 4. Initial Status Bar
        UpdateStatusBar("Code: C# · 0 issues");
        context.Logger.Info("CodeWorkbench", "Activated Code Workbench extension (Editor & Runner, Diagnostics, Patch Review, Test Explorer, Library Explorer).");
    }

    public void Deactivate()
    {
        foreach (CodeWorkbenchTabView view in _allViews)
        {
            try
            {
                view.Dispose();
            }
            catch
            {
                // Best-effort cleanup of running child processes.
            }
        }
        _allViews.Clear();
        _fileTabs.Clear();

        if (_context is not null)
        {
            _context.Workbench.RemoveStatusBarItem(StatusBarItemId);
            _context.FileActions.UnregisterByExtension(ExtensionId);
            _context.Logger.Info("CodeWorkbench", "Deactivated Code Workbench extension.");
        }

        _sidebarView = null;
        _activeTab = null;
        _activeTabId = null;
        _context = null;
    }

    private UIElement CreateSidebarView()
    {
        _sidebarView = new CodeWorkbenchSidebarView(
            onSwitchMode: OpenOrSwitchActiveTab,
            onNewDraft: OpenNewBlankDraft,
            onOpenFile: () => _ = _context?.Commands.ExecuteCommandAsync(CmdOpenFile),
            onSelectDraft: OpenDraftInTab,
            onDeleteDraft: DeleteDraft,
            onOpenStarter: OpenStarterInTab,
            getDrafts: () => _draftStore.LoadAll(),
            getActiveDraftId: () => _activeTab?.ActiveDraftId);
        return _sidebarView;
    }

    private UIElement CreateDefaultMainView()
    {
        if (_context is null)
        {
            throw new InvalidOperationException("Extension has not been activated.");
        }

        CodeDraft initial = GetOrCreateInitialDraft();
        var view = CreateTabView(initial);
        _activeTab = view;
        return view;
    }

    private CodeWorkbenchTabView CreateTabView(CodeDraft draft)
    {
        if (_context is null)
        {
            throw new InvalidOperationException("Extension has not been activated.");
        }

        var view = new CodeWorkbenchTabView(
            _context,
            _draftStore,
            draft,
            onStatusChanged: UpdateStatusBar,
            onDraftsChanged: () => _sidebarView?.RefreshDrafts());
        _allViews.Add(view);
        return view;
    }

    private CodeDraft GetOrCreateInitialDraft()
    {
        IReadOnlyList<CodeDraft> existing = _draftStore.LoadAll();
        if (existing.Count > 0)
        {
            return existing[0];
        }

        CodeStarterTemplate starter = CodeStarterTemplates.FindById("starter-csharp");
        return _draftStore.CreateNew(starter.Title, starter.Language, starter.Content);
    }

    private void OpenNewBlankDraft()
    {
        CodeDraft draft = _draftStore.CreateNew("Scratch.ps1", CodeLanguage.PowerShell, "# New PowerShell scratch script\n");
        OpenDraftInTab(draft);
    }

    private void OpenStarterInTab(CodeStarterTemplate starter)
    {
        CodeDraft draft = _draftStore.CreateNew(starter.Title, starter.Language, starter.Content);
        OpenDraftInTab(draft);
    }

    private void OpenDraftInTab(CodeDraft draft)
    {
        if (_context is null) return;

        string tabId = $"codeWorkbench.draft.{draft.Id}";
        bool createdNew = false;

        CodeWorkbenchTabView Factory()
        {
            createdNew = true;
            var view = CreateTabView(draft);
            _activeTab = view;
            _activeTabId = tabId;
            return view;
        }

        _context.Workbench.OpenTab(new TabDescriptor
        {
            Id = tabId,
            Title = draft.Title,
            Tooltip = draft.FilePath ?? $"Draft ({draft.Language.GetDisplayName()})",
            IconGlyph = "\uE945",
            ExtensionId = ExtensionId,
            ContentFactory = Factory,
            CanClose = true,
            ReuseExisting = true
        });

        if (!createdNew && _activeTab is not null)
        {
            _activeTab.LoadDraft(draft);
            _activeTab.SwitchMode(CodeWorkbenchMode.Editor);
            _activeTabId = tabId;
        }

        _sidebarView?.RefreshDrafts();
    }

    private void DeleteDraft(string draftId)
    {
        _draftStore.Delete(draftId);
        _sidebarView?.RefreshDrafts();
    }

    private void OpenModeTab(CodeWorkbenchMode mode)
    {
        if (_context is null) return;

        _tabCounter++;
        string tabId = $"codeWorkbench.tab.{_tabCounter}";
        CodeDraft draft = GetOrCreateInitialDraft();
        CodeWorkbenchTabView view = CreateTabView(draft);
        view.SwitchMode(mode);
        _activeTab = view;
        _activeTabId = tabId;

        _context.Workbench.OpenTab(new TabDescriptor
        {
            Id = tabId,
            Title = _tabCounter == 1 ? "Code Workbench" : $"Code Workbench {_tabCounter}",
            Tooltip = "Code Workbench",
            IconGlyph = "\uE945",
            ExtensionId = ExtensionId,
            ContentFactory = () => view,
            CanClose = true,
            ReuseExisting = false
        });
    }

    private void OpenOrSwitchActiveTab(CodeWorkbenchMode mode)
    {
        if (_context is null) return;

        if (_activeTab is not null && !string.IsNullOrEmpty(_activeTabId))
        {
            IReadOnlyList<string> openTabs = _context.Workbench.GetOpenTabIds();
            if (openTabs.Contains(_activeTabId, StringComparer.Ordinal))
            {
                _context.Workbench.FocusTab(_activeTabId);
                _activeTab.SwitchMode(mode);
                return;
            }
        }

        OpenModeTab(mode);
    }

    private async Task HandleOpenFileCommandAsync(object? argument)
    {
        if (_context is null) return;

        string? filePath = ExtractFilePath(argument);
        if (string.IsNullOrWhiteSpace(filePath))
        {
            filePath = await RunOnUiThreadAsync(async () =>
            {
                var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
                picker.FileTypeFilter.Add(".cs");
                picker.FileTypeFilter.Add(".py");
                picker.FileTypeFilter.Add(".js");
                picker.FileTypeFilter.Add(".ts");
                picker.FileTypeFilter.Add(".ps1");
                picker.FileTypeFilter.Add(".json");
                picker.FileTypeFilter.Add(".xml");
                picker.FileTypeFilter.Add("*");

                if (_context.MainWindowHandle != IntPtr.Zero)
                {
                    InitializeWithWindow.Initialize(picker, _context.MainWindowHandle);
                }

                StorageFile? file = await picker.PickSingleFileAsync();
                return file?.Path;
            });
        }

        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return;
        }

        string content = await File.ReadAllTextAsync(filePath);
        CodeLanguage lang = CodeLanguageExtensions.FromFilePath(filePath);
        string fileName = Path.GetFileName(filePath);
        string tabId = $"codeWorkbench.file.{filePath.ToLowerInvariant()}";

        CodeDraft draft = _draftStore.CreateNew(fileName, lang, content, filePath, content);

        await RunOnUiThreadAsync(() =>
        {
            bool createdNew = false;

            CodeWorkbenchTabView Factory()
            {
                createdNew = true;
                var view = CreateTabView(draft);
                _fileTabs[filePath] = view;
                _activeTab = view;
                _activeTabId = tabId;
                return view;
            }

            _context.Workbench.OpenTab(new TabDescriptor
            {
                Id = tabId,
                Title = fileName,
                Tooltip = filePath,
                IconGlyph = "\uE945",
                ExtensionId = ExtensionId,
                ContentFactory = Factory,
                CanClose = true,
                ReuseExisting = true
            });

            if (!createdNew && _fileTabs.TryGetValue(filePath, out CodeWorkbenchTabView? existing))
            {
                existing.LoadDraft(draft);
                existing.SwitchMode(CodeWorkbenchMode.Editor);
                _activeTab = existing;
                _activeTabId = tabId;
            }

            _sidebarView?.RefreshDrafts();
            return Task.CompletedTask;
        });
    }

    private async Task HandleOpenPatchReviewCommandAsync(object? argument)
    {
        if (_context is null) return;

        string? filePath = ExtractFilePath(argument);
        string? patchText = null;
        string? rootDir = null;

        if (!string.IsNullOrWhiteSpace(filePath) && File.Exists(filePath))
        {
            patchText = await File.ReadAllTextAsync(filePath);
            rootDir = Path.GetDirectoryName(filePath);
        }

        await RunOnUiThreadAsync(() =>
        {
            OpenOrSwitchActiveTab(CodeWorkbenchMode.PatchReview);
            if (patchText is not null && _activeTab is not null)
            {
                _activeTab.LoadPatchText(patchText, rootDir);
            }
            return Task.CompletedTask;
        });
    }

    private static string? ExtractFilePath(object? argument)
    {
        if (argument is string s && !string.IsNullOrWhiteSpace(s)) return s;
        if (argument is IEnumerable<string> many) return many.FirstOrDefault(x => !string.IsNullOrWhiteSpace(x));
        return null;
    }

    private void UpdateStatusBar(string text)
    {
        if (_context is null) return;

        _context.Workbench.SetStatusBarItem(new StatusBarItem
        {
            Id = StatusBarItemId,
            Text = text,
            Tooltip = "Code Workbench — click to open Editor",
            Alignment = StatusBarAlignment.Right,
            Priority = 150,
            CommandId = CmdOpenEditor,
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
