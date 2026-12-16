using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Toolbox.Contracts;
using Toolbox.Extension.MarkdownStudio.Core;
using Toolbox.Extension.MarkdownStudio.UI;
using Windows.Storage;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace Toolbox.Extension.MarkdownStudio;

/// <summary>
/// Dynamically loaded WinUI Toolbox extension delivering Markdown &amp; Scratchpad Studio:
/// a zero-WebView2 native WinUI 3 Markdown editor, live rich previewer with interactive task checkboxes,
/// persistent developer scratchpad &amp; daily notes library, live Document Outline (TOC), standalone
/// adaptive HTML5 exporter, File Explorer <c>.md</c>/<c>.markdown</c> integration, and direct
/// JSON-block-to-Schema Builder handoff.
/// </summary>
public sealed class MarkdownStudioExtension : IToolboxExtension
{
    public const string ExtensionId = "toolbox.markdown-studio";
    public const string ActivityId = "toolbox.markdown-studio.activity";
    public const string StatusBarItemId = "toolbox.markdown-studio.status";

    public const string CmdOpenStudio = "markdownStudio.openStudio";
    public const string CmdNewNote = "markdownStudio.newNote";
    public const string CmdTodayScratchpad = "markdownStudio.todayScratchpad";
    public const string CmdOpenFile = "markdownStudio.openFile";
    public const string CmdExportHtml = "markdownStudio.exportHtml";

    private IExtensionContext? _context;
    private ScratchpadStore? _store;
    private MarkdownSidebarView? _sidebarView;
    private MarkdownStudioTabView? _activeTab;
    private readonly Dictionary<string, MarkdownStudioTabView> _tabsById = new(StringComparer.OrdinalIgnoreCase);

    public void Activate(IExtensionContext context)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _store = new ScratchpadStore();

        // 1. Register Activity Bar item (Order 80, Edit icon \uE70F)
        context.Workbench.RegisterActivityBarItem(new ActivityBarContribution
        {
            Id = ActivityId,
            Title = "Markdown & Notes",
            IconGlyph = "\uE70F",
            Order = 80,
            CreateSidebarView = CreateSidebarView,
            CreateDefaultMainView = CreateDefaultMainView,
            DefaultCommandId = CmdOpenStudio,
            ExtensionId = ExtensionId
        });

        // 2. Register Commands
        context.Commands.RegisterCommand(
            new CommandContribution
            {
                Id = CmdOpenStudio,
                Title = "Open Markdown Studio",
                Category = "Markdown Studio",
                IconGlyph = "\uE70F",
                ExtensionId = ExtensionId
            },
            _ => RunOnUiThreadAsync(() =>
            {
                OpenMostRecentOrWelcomeNote();
                return Task.CompletedTask;
            }));

        context.Commands.RegisterCommand(
            new CommandContribution
            {
                Id = CmdNewNote,
                Title = "New Markdown Note",
                Category = "Markdown Studio",
                IconGlyph = "\uE710",
                ExtensionId = ExtensionId
            },
            _ => RunOnUiThreadAsync(() =>
            {
                CreateAndOpenNewNote();
                return Task.CompletedTask;
            }));

        context.Commands.RegisterCommand(
            new CommandContribution
            {
                Id = CmdTodayScratchpad,
                Title = "Open Today's Scratchpad",
                Category = "Markdown Studio",
                IconGlyph = "\uE787",
                ExtensionId = ExtensionId
            },
            _ => RunOnUiThreadAsync(() =>
            {
                OpenTodayScratchpad();
                return Task.CompletedTask;
            }));

        context.Commands.RegisterCommand(
            new CommandContribution
            {
                Id = CmdOpenFile,
                Title = "Open Markdown File...",
                Category = "Markdown Studio",
                IconGlyph = "\uE8E5",
                ExtensionId = ExtensionId
            },
            HandleOpenFileCommandAsync);

        context.Commands.RegisterCommand(
            new CommandContribution
            {
                Id = CmdExportHtml,
                Title = "Export Active Markdown to HTML",
                Category = "Markdown Studio",
                IconGlyph = "\uEDE1",
                ExtensionId = ExtensionId
            },
            HandleExportHtmlCommandAsync);

        // 3. Register Dynamic File Context Action (.md / .markdown -> Open in Markdown Studio, priority 95)
        context.FileActions.RegisterFileAction(new FileActionContribution
        {
            Id = "toolbox.markdown-studio.action.openFile",
            Title = "Open in Markdown Studio",
            IconGlyph = "\uE70F",
            Extensions = [".md", ".markdown"],
            CommandId = CmdOpenFile,
            Priority = 95,
            Category = "Markdown Studio",
            SupportsMultiSelect = false,
            ExtensionId = ExtensionId
        });

        // 4. Hydrate Status Bar immediately from the primary/starter note
        HydrateInitialStatusBar();

        context.Logger.Info(
            "MarkdownStudio",
            $"Activated Markdown & Scratchpad Studio ({_store.GetAllNotes().Count} persisted notes in '{_store.NotesDirectory}').");
    }

    public void Deactivate()
    {
        if (_context is not null)
        {
            _context.Workbench.RemoveStatusBarItem(StatusBarItemId);
            _context.FileActions.UnregisterByExtension(ExtensionId);
            _context.Logger.Info("MarkdownStudio", "Deactivated Markdown & Scratchpad Studio extension.");
        }

        _tabsById.Clear();
        _activeTab = null;
        _sidebarView = null;
        _store = null;
        _context = null;
    }

    private UIElement CreateSidebarView()
    {
        if (_store is null)
        {
            throw new InvalidOperationException("MarkdownStudio extension has not been activated.");
        }

        _sidebarView = new MarkdownSidebarView(
            store: _store,
            onNewNote: CreateAndOpenNewNote,
            onTodayScratchpad: OpenTodayScratchpad,
            onOpenFile: () => _ = _context?.Commands.ExecuteCommandAsync(CmdOpenFile),
            onSelectNote: OpenNoteById,
            onDeleteNote: DeleteNoteById,
            onSelectHeading: ScrollActiveTabToHeading);

        if (_activeTab is not null)
        {
            _sidebarView.SetActiveNote(_activeTab.NoteId);
            _sidebarView.UpdateOutline(_activeTab.CurrentDocument.Headings);
        }
        else
        {
            // Pre-populate outline from the primary/welcome note so sidebar TOC is useful immediately.
            ScratchpadNoteMetadata? primary = _store.GetAllNotes().FirstOrDefault();
            if (primary is not null)
            {
                MarkdownDocument doc = MarkdownParser.Parse(_store.LoadContent(primary.Id));
                _sidebarView.UpdateOutline(doc.Headings);
            }
        }

        return _sidebarView;
    }

    private UIElement CreateDefaultMainView()
    {
        if (_context is null || _store is null)
        {
            throw new InvalidOperationException("MarkdownStudio extension has not been activated.");
        }

        ScratchpadNoteMetadata note = GetPrimaryOrWelcomeNote();
        string tabId = MakeNoteTabId(note.Id);
        string content = _store.LoadContent(note.Id);

        MarkdownStudioTabView view = CreateTabView(
            tabId: tabId,
            note: note,
            diskFilePath: null,
            title: note.Title,
            content: content);

        _tabsById[tabId] = view;
        _activeTab = view;
        SyncSidebarAndStatus(view, view.CurrentDocument, view.CurrentStats);
        return view;
    }

    private void OpenMostRecentOrWelcomeNote()
    {
        if (_store is null)
        {
            return;
        }

        ScratchpadNoteMetadata note = GetPrimaryOrWelcomeNote();
        OpenNoteById(note.Id);
    }

    private ScratchpadNoteMetadata GetPrimaryOrWelcomeNote()
    {
        if (_store is null)
        {
            throw new InvalidOperationException("Store is not initialized.");
        }

        ScratchpadNoteMetadata? existing = _store.GetAllNotes().FirstOrDefault();
        return existing ?? _store.GetOrCreateTodayScratchpad();
    }

    private void CreateAndOpenNewNote()
    {
        if (_context is null || _store is null)
        {
            return;
        }

        int count = _store.GetAllNotes().Count + 1;
        string title = $"Note {count}";
        string template = $"# {title}\n\n- [ ] Outline key points\n- [ ] Add code or JSON snippets\n\n> Created {DateTime.Now:yyyy-MM-dd HH:mm}\n";
        ScratchpadNoteMetadata created = _store.CreateNote(title, template, tags: ["note"]);

        _sidebarView?.RefreshNotesList();
        OpenNoteById(created.Id);
    }

    private void OpenTodayScratchpad()
    {
        if (_context is null || _store is null)
        {
            return;
        }

        ScratchpadNoteMetadata today = _store.GetOrCreateTodayScratchpad();
        _sidebarView?.RefreshNotesList();
        OpenNoteById(today.Id);
    }

    private void OpenNoteById(string noteId)
    {
        if (_context is null || _store is null)
        {
            return;
        }

        ScratchpadNoteMetadata? note = _store.GetNote(noteId);
        if (note is null)
        {
            _context.Workbench.ShowNotification("Note Not Found", "The selected note no longer exists.", NotificationLevel.Warning);
            _sidebarView?.RefreshNotesList();
            return;
        }

        string tabId = MakeNoteTabId(note.Id);
        MarkdownStudioTabView? created = null;

        _context.Workbench.OpenTab(new TabDescriptor
        {
            Id = tabId,
            Title = note.Title,
            Tooltip = _store.GetNoteFilePath(note),
            IconGlyph = note.IsDailyScratchpad ? "\uE787" : "\uE70F",
            ContentFactory = () =>
            {
                string content = _store.LoadContent(note.Id);
                created = CreateTabView(tabId, note, diskFilePath: null, note.Title, content);
                _tabsById[tabId] = created;
                return created;
            },
            CanClose = true,
            ReuseExisting = true,
            ExtensionId = ExtensionId
        });

        if (created is not null)
        {
            _activeTab = created;
            SyncSidebarAndStatus(created, created.CurrentDocument, created.CurrentStats);
        }
        else if (_tabsById.TryGetValue(tabId, out MarkdownStudioTabView? existing))
        {
            _activeTab = existing;
            SyncSidebarAndStatus(existing, existing.CurrentDocument, existing.CurrentStats);
        }
    }

    private void DeleteNoteById(string noteId)
    {
        if (_context is null || _store is null)
        {
            return;
        }

        ScratchpadNoteMetadata? note = _store.GetNote(noteId);
        if (note is null)
        {
            return;
        }

        string tabId = MakeNoteTabId(note.Id);
        if (_store.DeleteNote(noteId))
        {
            _tabsById.Remove(tabId);
            _context.Workbench.CloseTab(tabId);

            if (_activeTab is not null && string.Equals(_activeTab.NoteId, noteId, StringComparison.OrdinalIgnoreCase))
            {
                _activeTab = null;
                _sidebarView?.SetActiveNote(null);
                _sidebarView?.UpdateOutline(Array.Empty<MarkdownHeading>());
            }

            _sidebarView?.RefreshNotesList();
            _context.Workbench.ShowNotification("Note Deleted", $"Deleted '{note.Title}'.", NotificationLevel.Info);
        }
    }

    private async Task HandleOpenFileCommandAsync(object? argument)
    {
        if (_context is null || _store is null)
        {
            return;
        }

        string? filePath = ExtractSingleFilePath(argument);

        if (string.IsNullOrWhiteSpace(filePath))
        {
            filePath = await RunOnUiThreadAsync(async () =>
            {
                var picker = new FileOpenPicker
                {
                    SuggestedStartLocation = PickerLocationId.DocumentsLibrary
                };
                picker.FileTypeFilter.Add(".md");
                picker.FileTypeFilter.Add(".markdown");
                picker.FileTypeFilter.Add(".txt");

                if (_context.MainWindowHandle != IntPtr.Zero)
                {
                    InitializeWithWindow.Initialize(picker, _context.MainWindowHandle);
                }

                StorageFile? file = await picker.PickSingleFileAsync();
                return file?.Path;
            });
        }

        if (string.IsNullOrWhiteSpace(filePath))
        {
            return;
        }

        if (!File.Exists(filePath))
        {
            _context.Workbench.ShowNotification("File Not Found", filePath, NotificationLevel.Error);
            return;
        }

        string content;
        try
        {
            content = await File.ReadAllTextAsync(filePath, Encoding.UTF8);
        }
        catch (Exception ex)
        {
            _context.Logger.Error("MarkdownStudio", $"Failed to read Markdown file '{filePath}'.", ex);
            _context.Workbench.ShowNotification("Open Failed", ex.Message, NotificationLevel.Error);
            return;
        }

        string normalizedPath = Path.GetFullPath(filePath);
        string fileName = Path.GetFileName(normalizedPath);
        string tabId = MakeFileTabId(normalizedPath);

        await RunOnUiThreadAsync(() =>
        {
            MarkdownStudioTabView? created = null;
            _context.Workbench.OpenTab(new TabDescriptor
            {
                Id = tabId,
                Title = fileName,
                Tooltip = normalizedPath,
                IconGlyph = "\uE8A5",
                ContentFactory = () =>
                {
                    created = CreateTabView(tabId, note: null, diskFilePath: normalizedPath, fileName, content);
                    _tabsById[tabId] = created;
                    return created;
                },
                CanClose = true,
                ReuseExisting = true,
                ExtensionId = ExtensionId
            });

            MarkdownStudioTabView? target = created ?? (_tabsById.TryGetValue(tabId, out MarkdownStudioTabView? existing) ? existing : null);
            if (target is not null)
            {
                _activeTab = target;
                SyncSidebarAndStatus(target, target.CurrentDocument, target.CurrentStats);
            }

            return Task.CompletedTask;
        });
    }

    private async Task HandleExportHtmlCommandAsync(object? argument)
    {
        if (_context is null || _store is null)
        {
            return;
        }

        await RunOnUiThreadAsync(async () =>
        {
            if (_activeTab is null)
            {
                OpenMostRecentOrWelcomeNote();
            }

            if (_activeTab is not null)
            {
                await _activeTab.ExportHtmlAsync();
            }
            else
            {
                _context.Workbench.ShowNotification(
                    "No Active Markdown Document",
                    "Open a note or Markdown file before exporting to HTML.",
                    NotificationLevel.Warning);
            }
        });
    }

    private MarkdownStudioTabView CreateTabView(
        string tabId,
        ScratchpadNoteMetadata? note,
        string? diskFilePath,
        string title,
        string content)
    {
        if (_context is null || _store is null)
        {
            throw new InvalidOperationException("MarkdownStudio extension is not active.");
        }

        return new MarkdownStudioTabView(
            context: _context,
            store: _store,
            tabId: tabId,
            note: note,
            diskFilePath: diskFilePath,
            initialTitle: title,
            initialContent: content,
            onDocumentUpdated: SyncSidebarAndStatus,
            onTitleChanged: (id, updatedTitle) => _context?.Workbench.UpdateTabTitle(id, updatedTitle),
            onNotesStoreChanged: () => _sidebarView?.RefreshNotesList());
    }

    private void SyncSidebarAndStatus(MarkdownStudioTabView source, MarkdownDocument document, MarkdownStats stats)
    {
        _activeTab = source;
        _sidebarView?.SetActiveNote(source.NoteId);
        _sidebarView?.UpdateOutline(document.Headings);
        UpdateStatusBar(source.DocumentTitle, stats);
    }

    private void ScrollActiveTabToHeading(MarkdownHeading heading)
    {
        if (_activeTab is null)
        {
            OpenMostRecentOrWelcomeNote();
        }

        _activeTab?.ScrollToHeading(heading);
    }

    private void HydrateInitialStatusBar()
    {
        if (_store is null)
        {
            return;
        }

        ScratchpadNoteMetadata? first = _store.GetAllNotes().FirstOrDefault();
        if (first is not null)
        {
            string content = _store.LoadContent(first.Id);
            MarkdownStats stats = MarkdownStatsCalculator.Calculate(content);
            UpdateStatusBar(first.Title, stats);
        }
        else
        {
            UpdateStatusBar("Scratchpad", MarkdownStatsCalculator.Calculate(string.Empty));
        }
    }

    private void UpdateStatusBar(string docTitle, MarkdownStats stats)
    {
        if (_context is null)
        {
            return;
        }

        _context.Workbench.SetStatusBarItem(new StatusBarItem
        {
            Id = StatusBarItemId,
            Text = stats.StatusBarSummary,
            Tooltip = $"{docTitle} — {stats.WordCount:N0} words, {stats.LineCount:N0} lines, {stats.ReadingTimeDisplay}, {stats.TaskProgressDisplay}. Click to open Markdown Studio.",
            Alignment = StatusBarAlignment.Right,
            Priority = 80,
            CommandId = CmdOpenStudio,
            ExtensionId = ExtensionId
        });
    }

    private static string MakeNoteTabId(string noteId) => $"markdownStudio.note.{noteId}";

    private static string MakeFileTabId(string fullPath) =>
        $"markdownStudio.file.{fullPath.ToLowerInvariant().GetHashCode(StringComparison.Ordinal):X8}";

    private static string? ExtractSingleFilePath(object? argument)
    {
        return argument switch
        {
            string s when !string.IsNullOrWhiteSpace(s) => s,
            IEnumerable<string> seq => seq.FirstOrDefault(p => !string.IsNullOrWhiteSpace(p)),
            _ => null
        };
    }

    private Task RunOnUiThreadAsync(Func<Task> action)
    {
        if (_context is null)
        {
            return Task.CompletedTask;
        }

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
        if (_context is null)
        {
            return Task.FromResult(default(T)!);
        }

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
