using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Toolbox.Contracts;
using Toolbox.Extension.JsonSchemaBuilder.Core;
using Toolbox.Extension.JsonSchemaBuilder.UI;
using Windows.Storage;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace Toolbox.Extension.JsonSchemaBuilder;

/// <summary>
/// Dynamically loaded WinUI Toolbox extension providing a full-featured JSON Schema Studio:
/// Sample JSON Inference, Visual Builder with $defs/$ref, Validator, Multi-Language Codegen
/// (C#/TypeScript/Zod/Pydantic), Mock Data Generator, and Breaking-Change Schema Diff.
/// </summary>
public sealed class JsonSchemaBuilderExtension : IToolboxExtension
{
    public const string ExtensionId = "toolbox.json-schema-builder";
    public const string ActivityId = "toolbox.json-schema-builder.activity";
    public const string StatusBarItemId = "toolbox.json-schema-builder.status";

    public const string CmdNewBuilder = "jsonSchema.newBuilder";
    public const string CmdGenerateFromFile = "jsonSchema.generateFromFile";
    public const string CmdGenerateFromJsonText = "jsonSchema.generateFromJsonText";
    public const string CmdValidateSample = "jsonSchema.validateSample";
    public const string CmdImportSchema = "jsonSchema.importSchema";
    public const string CmdGenerateCode = "jsonSchema.generateCode";
    public const string CmdGenerateMockData = "jsonSchema.generateMockData";
    public const string CmdDiffSchemas = "jsonSchema.diffSchemas";

    public const string FileActionGenerate = "toolbox.json-schema-builder.action.generate";
    public const string FileActionImport = "toolbox.json-schema-builder.action.import";

    private const string SettingDefaultDraft = "defaultDraft";

    private IExtensionContext? _context;
    private SchemaDraft _defaultDraft = SchemaDraft.Draft202012;
    private int _workspaceCounter;
    private SchemaSidebarView? _sidebarView;
    private SchemaWorkspaceView? _activeWorkspace;
    private string? _activeTabId;
    private readonly Dictionary<string, SchemaWorkspaceView> _fileWorkspaces = new(StringComparer.OrdinalIgnoreCase);

    public void Activate(IExtensionContext context)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));

        // Restore persisted default draft preference.
        string? savedDraft = context.Settings.Get<string>(ExtensionId, SettingDefaultDraft, SchemaDraft.Draft202012.ToString());
        if (Enum.TryParse(savedDraft, ignoreCase: true, out SchemaDraft parsedDraft))
        {
            _defaultDraft = parsedDraft;
        }

        // Register Activity Bar contribution (Order 20, Code/Schema glyph \uE943).
        context.Workbench.RegisterActivityBarItem(new ActivityBarContribution
        {
            Id = ActivityId,
            Title = "JSON Schema Builder",
            IconGlyph = "\uE943",
            Order = 20,
            ExtensionId = ExtensionId,
            CreateSidebarView = CreateSidebarView,
            CreateDefaultMainView = CreateDefaultMainView,
            DefaultCommandId = CmdNewBuilder
        });

        // Register Commands (including cross-extension integration with File Explorer, API Studio, and DevTools).
        context.Commands.RegisterCommand(
            new CommandContribution
            {
                Id = CmdNewBuilder,
                Title = "New Schema Workspace",
                Category = "JSON Schema",
                IconGlyph = "\uE943",
                ExtensionId = ExtensionId
            },
            _ => RunOnUiThreadAsync(() =>
            {
                OpenNewWorkspaceTab();
                return Task.CompletedTask;
            }));

        context.Commands.RegisterCommand(
            new CommandContribution
            {
                Id = CmdGenerateFromFile,
                Title = "Generate Schema from JSON File",
                Category = "JSON Schema",
                IconGlyph = "\uE8E5",
                ExtensionId = ExtensionId
            },
            HandleGenerateFromFileAsync);

        context.Commands.RegisterCommand(
            new CommandContribution
            {
                Id = CmdGenerateFromJsonText,
                Title = "Generate Schema from JSON Text",
                Category = "JSON Schema",
                IconGlyph = "\uE945",
                ExtensionId = ExtensionId
            },
            HandleGenerateFromJsonTextAsync);

        context.Commands.RegisterCommand(
            new CommandContribution
            {
                Id = CmdValidateSample,
                Title = "Validate JSON Against Schema",
                Category = "JSON Schema",
                IconGlyph = "\uE73E",
                ExtensionId = ExtensionId
            },
            _ => RunOnUiThreadAsync(() =>
            {
                HandleValidateSampleOnUi();
                return Task.CompletedTask;
            }));

        context.Commands.RegisterCommand(
            new CommandContribution
            {
                Id = CmdImportSchema,
                Title = "Import JSON Schema File",
                Category = "JSON Schema",
                IconGlyph = "\uE8B5",
                ExtensionId = ExtensionId
            },
            HandleImportSchemaAsync);

        context.Commands.RegisterCommand(
            new CommandContribution
            {
                Id = CmdGenerateCode,
                Title = "Generate Typed Code (C# / TS / Zod / Python)",
                Category = "JSON Schema",
                IconGlyph = "\uE943",
                ExtensionId = ExtensionId
            },
            _ => RunOnUiThreadAsync(() =>
            {
                OpenOrFocusActiveWorkspaceInMode(WorkspaceMode.Codegen);
                return Task.CompletedTask;
            }));

        context.Commands.RegisterCommand(
            new CommandContribution
            {
                Id = CmdGenerateMockData,
                Title = "Generate Mock JSON Data from Schema",
                Category = "JSON Schema",
                IconGlyph = "\uE8B1",
                ExtensionId = ExtensionId
            },
            _ => RunOnUiThreadAsync(() =>
            {
                SchemaWorkspaceView? view = OpenOrFocusActiveWorkspaceInMode(WorkspaceMode.MockData);
                view?.RunMockDataGeneration();
                return Task.CompletedTask;
            }));

        context.Commands.RegisterCommand(
            new CommandContribution
            {
                Id = CmdDiffSchemas,
                Title = "Compare Schemas (Breaking-Change Analyzer)",
                Category = "JSON Schema",
                IconGlyph = "\uE8AB",
                ExtensionId = ExtensionId
            },
            _ => RunOnUiThreadAsync(() =>
            {
                OpenOrFocusActiveWorkspaceInMode(WorkspaceMode.SchemaDiff);
                return Task.CompletedTask;
            }));

        // Register dynamic File Context Actions for VS Code-like File Explorer integration.
        context.FileActions.RegisterFileAction(new FileActionContribution
        {
            Id = FileActionGenerate,
            Title = "Generate JSON Schema",
            IconGlyph = "\uE943",
            Extensions = new[] { ".json" },
            CommandId = CmdGenerateFromFile,
            Priority = 100,
            Category = "JSON Schema",
            SupportsMultiSelect = false,
            ExtensionId = ExtensionId
        });

        context.FileActions.RegisterFileAction(new FileActionContribution
        {
            Id = FileActionImport,
            Title = "Open as JSON Schema",
            IconGlyph = "\uE8B5",
            Extensions = new[] { ".schema.json", ".json" },
            CommandId = CmdImportSchema,
            Priority = 90,
            Category = "JSON Schema",
            SupportsMultiSelect = false,
            ExtensionId = ExtensionId
        });

        // Register initial status bar indicator.
        UpdateStatusBar(_defaultDraft, rootPropertyCount: 0);

        context.Logger.Info("JsonSchemaBuilder", $"Activated JSON Schema Builder extension (default draft: {_defaultDraft.GetDisplayName()}).");
    }

    public void Deactivate()
    {
        if (_context is not null)
        {
            _context.FileActions.UnregisterByExtension(ExtensionId);
            _context.Workbench.RemoveStatusBarItem(StatusBarItemId);
            _context.Logger.Info("JsonSchemaBuilder", "Deactivated JSON Schema Builder extension.");
        }

        _fileWorkspaces.Clear();
        _activeWorkspace = null;
        _activeTabId = null;
        _sidebarView = null;
        _context = null;
    }

    private UIElement CreateSidebarView()
    {
        _sidebarView = new SchemaSidebarView(
            initialDraft: _defaultDraft,
            onDraftChanged: HandleDefaultDraftChanged,
            onNewWorkspace: () => OpenNewWorkspaceTab(),
            onInferFromFile: () => _ = _context?.Commands.ExecuteCommandAsync(CmdGenerateFromFile),
            onImportSchemaFile: () => _ = _context?.Commands.ExecuteCommandAsync(CmdImportSchema),
            onOpenToolMode: mode => OpenOrFocusActiveWorkspaceInMode(mode),
            onTemplateSelected: OpenTemplateWorkspaceTab);

        return _sidebarView;
    }

    private UIElement CreateDefaultMainView()
    {
        SchemaWorkspaceView view = CreateWorkspaceView();
        SchemaTemplate starter = SchemaTemplates.All[0]; // User Profile
        view.LoadFromTemplate(starter);
        _activeWorkspace = view;
        UpdateStatusBar(view.CurrentDraft, view.RootPropertyCount);
        return view;
    }

    private SchemaWorkspaceView CreateWorkspaceView(string? tabId = null)
    {
        if (_context is null)
        {
            throw new InvalidOperationException("Extension has not been activated.");
        }

        SchemaWorkspaceView? created = null;
        created = new SchemaWorkspaceView(
            _context,
            _defaultDraft,
            (draft, rootProps) =>
            {
                _activeWorkspace = created;
                _activeTabId = tabId;
                UpdateStatusBar(draft, rootProps);
            },
            tabId);

        return created;
    }

    private SchemaWorkspaceView OpenNewWorkspaceTab(WorkspaceMode? initialMode = null)
    {
        if (_context is null)
        {
            throw new InvalidOperationException("Extension has not been activated.");
        }

        _workspaceCounter++;
        string tabId = $"jsonSchema.workspace.{_workspaceCounter}";
        string tabTitle = _workspaceCounter == 1 ? "Schema Builder" : $"Schema Builder {_workspaceCounter}";

        SchemaWorkspaceView view = CreateWorkspaceView(tabId);
        SchemaTemplate defaultTemplate = SchemaTemplates.All[0];
        view.LoadFromTemplate(defaultTemplate);
        if (initialMode.HasValue)
        {
            view.SwitchMode(initialMode.Value);
        }

        _activeWorkspace = view;
        _activeTabId = tabId;

        _context.Workbench.OpenTab(new TabDescriptor
        {
            Id = tabId,
            Title = tabTitle,
            Tooltip = "JSON Schema Generator & Visual Builder Workspace",
            IconGlyph = "\uE943",
            ExtensionId = ExtensionId,
            ContentFactory = () => view,
            CanClose = true,
            ReuseExisting = false
        });

        UpdateStatusBar(view.CurrentDraft, view.RootPropertyCount);
        return view;
    }

    private void OpenTemplateWorkspaceTab(SchemaTemplate template)
    {
        if (_context is null)
        {
            return;
        }

        _workspaceCounter++;
        string tabId = $"jsonSchema.template.{template.Id}.{_workspaceCounter}";
        SchemaWorkspaceView view = CreateWorkspaceView(tabId);
        view.LoadFromTemplate(template);
        _activeWorkspace = view;
        _activeTabId = tabId;

        _context.Workbench.OpenTab(new TabDescriptor
        {
            Id = tabId,
            Title = $"Schema: {template.Name}",
            Tooltip = template.Description,
            IconGlyph = "\uE943",
            ExtensionId = ExtensionId,
            ContentFactory = () => view,
            CanClose = true,
            ReuseExisting = false
        });

        UpdateStatusBar(view.CurrentDraft, view.RootPropertyCount);
    }

    private async Task HandleGenerateFromFileAsync(object? argument)
    {
        if (_context is null)
        {
            return;
        }

        if (argument is string filePath && !string.IsNullOrWhiteSpace(filePath))
        {
            if (!File.Exists(filePath))
            {
                _context.Workbench.ShowNotification(
                    "JSON File Not Found",
                    $"Could not locate '{filePath}'.",
                    NotificationLevel.Error);
                return;
            }

            await LoadJsonFileAndOpenTabAsync(filePath);
            return;
        }

        // No path supplied -> prompt the user via WinUI FileOpenPicker on UI thread.
        string? pickedPath = await RunOnUiThreadAsync(async () =>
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
            return file?.Path;
        });

        if (!string.IsNullOrWhiteSpace(pickedPath))
        {
            await LoadJsonFileAndOpenTabAsync(pickedPath);
        }
    }

    private async Task HandleGenerateFromJsonTextAsync(object? argument)
    {
        if (_context is null)
        {
            return;
        }

        (string? jsonText, string? title, bool openInSplit) = ExtractJsonTextPayload(argument);

        if (string.IsNullOrWhiteSpace(jsonText))
        {
            _context.Workbench.ShowNotification(
                "No JSON Payload Provided",
                "Pass a JSON string or { Title, Json } payload to jsonSchema.generateFromJsonText.",
                NotificationLevel.Warning);
            return;
        }

        string resolvedTitle = string.IsNullOrWhiteSpace(title) ? "API Payload" : title.Trim();

        await RunOnUiThreadAsync(() =>
        {
            _workspaceCounter++;
            string tabId = $"jsonSchema.payload.{_workspaceCounter}";
            SchemaWorkspaceView view = CreateWorkspaceView(tabId);
            view.LoadFromSampleJson(jsonText, title: resolvedTitle, runInference: true);
            _activeWorkspace = view;
            _activeTabId = tabId;

            var descriptor = new TabDescriptor
            {
                Id = tabId,
                Title = $"Schema: {resolvedTitle}",
                Tooltip = $"Inferred JSON Schema for {resolvedTitle}",
                IconGlyph = "\uE943",
                ExtensionId = ExtensionId,
                ContentFactory = () => view,
                CanClose = true,
                ReuseExisting = false
            };

            if (openInSplit)
            {
                _context.Workbench.OpenTabInSplit(descriptor);
            }
            else
            {
                _context.Workbench.OpenTab(descriptor);
            }

            UpdateStatusBar(view.CurrentDraft, view.RootPropertyCount);
            _context.Workbench.ShowNotification(
                "Schema Generated",
                $"Inferred {_defaultDraft.GetDisplayName()} schema for '{resolvedTitle}'.",
                NotificationLevel.Success);

            return Task.CompletedTask;
        });
    }

    private static (string? Json, string? Title, bool OpenInSplit) ExtractJsonTextPayload(object? argument)
    {
        if (argument is null)
        {
            return (null, null, false);
        }

        if (argument is string raw)
        {
            return (raw, null, false);
        }

        if (argument is ValueTuple<string, string> tuple)
        {
            return (tuple.Item2, tuple.Item1, false);
        }

        if (argument is IDictionary dict)
        {
            string? json = null;
            string? title = null;
            bool split = false;
            foreach (DictionaryEntry entry in dict)
            {
                string key = entry.Key?.ToString() ?? string.Empty;
                if (string.Equals(key, "json", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(key, "jsonText", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(key, "content", StringComparison.OrdinalIgnoreCase))
                {
                    json = entry.Value?.ToString();
                }
                else if (string.Equals(key, "title", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(key, "name", StringComparison.OrdinalIgnoreCase))
                {
                    title = entry.Value?.ToString();
                }
                else if (string.Equals(key, "openInSplit", StringComparison.OrdinalIgnoreCase) && entry.Value is bool b)
                {
                    split = b;
                }
            }
            return (json, title, split);
        }

        // Cross-AssemblyLoadContext friendly reflection for anonymous objects like new { Title = "...", Json = "..." }
        Type type = argument.GetType();
        PropertyInfo? jsonProp =
            type.GetProperty("Json", BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase) ??
            type.GetProperty("JsonText", BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase) ??
            type.GetProperty("Content", BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);
        PropertyInfo? titleProp =
            type.GetProperty("Title", BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase) ??
            type.GetProperty("Name", BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);
        PropertyInfo? splitProp =
            type.GetProperty("OpenInSplit", BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);

        string? reflectedJson = jsonProp?.GetValue(argument)?.ToString();
        string? reflectedTitle = titleProp?.GetValue(argument)?.ToString();
        bool reflectedSplit = splitProp?.GetValue(argument) is bool sb && sb;

        return (reflectedJson, reflectedTitle, reflectedSplit);
    }

    private async Task LoadJsonFileAndOpenTabAsync(string filePath)
    {
        if (_context is null)
        {
            return;
        }

        string content;
        try
        {
            content = await File.ReadAllTextAsync(filePath);
        }
        catch (Exception ex)
        {
            _context.Logger.Error("JsonSchemaBuilder", $"Failed to read JSON file '{filePath}'.", ex);
            _context.Workbench.ShowNotification("Read Failed", ex.Message, NotificationLevel.Error);
            return;
        }

        string fileName = Path.GetFileName(filePath);
        string schemaTitle = Path.GetFileNameWithoutExtension(filePath);
        string tabId = $"jsonSchema.file.{filePath.ToLowerInvariant()}";

        await RunOnUiThreadAsync(() =>
        {
            bool createdNew = false;

            SchemaWorkspaceView CreateFreshFileView()
            {
                createdNew = true;
                SchemaWorkspaceView fresh = CreateWorkspaceView(tabId);
                fresh.LoadFromSampleJson(content, title: schemaTitle, runInference: true);
                _fileWorkspaces[filePath] = fresh;
                _activeWorkspace = fresh;
                _activeTabId = tabId;
                UpdateStatusBar(fresh.CurrentDraft, fresh.RootPropertyCount);
                return fresh;
            }

            _context.Workbench.OpenTab(new TabDescriptor
            {
                Id = tabId,
                Title = $"Schema: {fileName}",
                Tooltip = filePath,
                IconGlyph = "\uE943",
                ExtensionId = ExtensionId,
                ContentFactory = CreateFreshFileView,
                CanClose = true,
                ReuseExisting = true
            });

            if (!createdNew && _fileWorkspaces.TryGetValue(filePath, out SchemaWorkspaceView? existing))
            {
                existing.LoadFromSampleJson(content, title: schemaTitle, runInference: true);
                _activeWorkspace = existing;
                _activeTabId = tabId;
                UpdateStatusBar(existing.CurrentDraft, existing.RootPropertyCount);
            }

            _context.Workbench.ShowNotification(
                "Schema Inferred",
                $"Generated {_defaultDraft.GetDisplayName()} schema from '{fileName}'.",
                NotificationLevel.Success);

            return Task.CompletedTask;
        });
    }

    private async Task HandleImportSchemaAsync(object? argument)
    {
        if (_context is null)
        {
            return;
        }

        if (argument is string filePath && !string.IsNullOrWhiteSpace(filePath))
        {
            if (!File.Exists(filePath))
            {
                _context.Workbench.ShowNotification("Schema File Not Found", $"Could not locate '{filePath}'.", NotificationLevel.Error);
                return;
            }

            await ImportSchemaFromPathAsync(filePath);
            return;
        }

        string? pickedPath = await RunOnUiThreadAsync(async () =>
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
            return file?.Path;
        });

        if (!string.IsNullOrWhiteSpace(pickedPath))
        {
            await ImportSchemaFromPathAsync(pickedPath);
        }
    }

    private async Task ImportSchemaFromPathAsync(string filePath)
    {
        if (_context is null)
        {
            return;
        }

        string content;
        try
        {
            content = await File.ReadAllTextAsync(filePath);
        }
        catch (Exception ex)
        {
            _context.Logger.Error("JsonSchemaBuilder", $"Failed to read schema file '{filePath}'.", ex);
            _context.Workbench.ShowNotification("Import Failed", ex.Message, NotificationLevel.Error);
            return;
        }

        string fileName = Path.GetFileName(filePath);
        string baseName = Path.GetFileNameWithoutExtension(fileName);
        if (baseName.EndsWith(".schema", StringComparison.OrdinalIgnoreCase))
        {
            baseName = baseName[..^".schema".Length];
        }

        await RunOnUiThreadAsync(() =>
        {
            _workspaceCounter++;
            string importTabId = $"jsonSchema.import.{_workspaceCounter}";
            SchemaWorkspaceView view = CreateWorkspaceView(importTabId);
            view.LoadFromSchemaJson(content, fallbackTitle: baseName);
            _activeWorkspace = view;
            _activeTabId = importTabId;

            _context.Workbench.OpenTab(new TabDescriptor
            {
                Id = importTabId,
                Title = $"Edit: {fileName}",
                Tooltip = filePath,
                IconGlyph = "\uE943",
                ExtensionId = ExtensionId,
                ContentFactory = () => view,
                CanClose = true,
                ReuseExisting = false
            });

            UpdateStatusBar(view.CurrentDraft, view.RootPropertyCount);
            return Task.CompletedTask;
        });
    }

    private SchemaWorkspaceView? OpenOrFocusActiveWorkspaceInMode(WorkspaceMode mode)
    {
        if (_context is null)
        {
            return null;
        }

        if (_activeWorkspace is null)
        {
            return OpenNewWorkspaceTab(mode);
        }

        if (!string.IsNullOrEmpty(_activeTabId))
        {
            string targetTabId = _activeTabId;
            _context.Workbench.OpenTab(new TabDescriptor
            {
                Id = targetTabId,
                Title = "Schema Builder",
                IconGlyph = "\uE943",
                ExtensionId = ExtensionId,
                ContentFactory = () =>
                {
                    SchemaWorkspaceView fresh = CreateWorkspaceView(targetTabId);
                    fresh.LoadFromTemplate(SchemaTemplates.All[0]);
                    _activeWorkspace = fresh;
                    _activeTabId = targetTabId;
                    return fresh;
                },
                CanClose = true,
                ReuseExisting = true
            });
        }

        _activeWorkspace.SwitchMode(mode);
        return _activeWorkspace;
    }

    private void HandleValidateSampleOnUi()
    {
        SchemaWorkspaceView? view = OpenOrFocusActiveWorkspaceInMode(WorkspaceMode.ValidateJson);
        view?.RunValidation(useSampleIfEmpty: true);
    }

    private void HandleDefaultDraftChanged(SchemaDraft draft)
    {
        _defaultDraft = draft;
        _context?.Settings.Set(ExtensionId, SettingDefaultDraft, draft.ToString());
        _activeWorkspace?.SetDraft(draft);
        UpdateStatusBar(draft, _activeWorkspace?.RootPropertyCount ?? 0);
    }

    private void UpdateStatusBar(SchemaDraft draft, int rootPropertyCount)
    {
        if (_context is null)
        {
            return;
        }

        _context.Workbench.SetStatusBarItem(new StatusBarItem
        {
            Id = StatusBarItemId,
            Text = $"JSON Schema: {draft.GetDisplayName()} • {rootPropertyCount} root props",
            Tooltip = $"Active JSON Schema Draft: {draft.GetSchemaUri()} ({rootPropertyCount} root properties). Click to open a new Schema Builder workspace.",
            Alignment = StatusBarAlignment.Right,
            Priority = 20,
            CommandId = CmdNewBuilder,
            ExtensionId = ExtensionId
        });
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
