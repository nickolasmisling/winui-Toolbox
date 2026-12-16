using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Toolbox.Contracts;
using Toolbox.Extension.DevTools.UI;
using Windows.Storage;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace Toolbox.Extension.DevTools;

/// <summary>
/// Dynamically loaded WinUI Toolbox extension providing the DevTools Swiss-Army Knife:
/// Side-by-Side Text &amp; Canonical JSON Diff Viewer, ReDoS-safe Live Regex Lab,
/// JWT Inspector (with cross-extension JSON Schema Builder integration),
/// Encoders/Hashes/UUID/ULID/Timestamps, and Color WCAG 2.1 &amp; Cron Inspector Lab.
/// </summary>
public sealed class DevToolsExtension : IToolboxExtension
{
    public const string ExtensionId = "toolbox.dev-tools";
    public const string ActivityId = "toolbox.dev-tools.activity";
    public const string StatusBarItemId = "toolbox.dev-tools.status";

    public const string CmdDiff = "devTools.diff";
    public const string CmdDiffFiles = "devTools.diffFiles";
    public const string CmdRegex = "devTools.regex";
    public const string CmdJwt = "devTools.jwt";
    public const string CmdEncoders = "devTools.encoders";
    public const string CmdColorCron = "devTools.colorCron";
    public const string CmdHashFile = "devTools.hashFile";

    private const string TabIdDiff = "devTools.tab.diff";
    private const string TabIdRegex = "devTools.tab.regex";
    private const string TabIdJwt = "devTools.tab.jwt";
    private const string TabIdEncoders = "devTools.tab.encoders";
    private const string TabIdColorCron = "devTools.tab.colorCron";

    private IExtensionContext? _context;
    private int _diffSessionCounter;
    private EncodersHashesTabView? _encodersView;
    private string _activeUtilityName = "Diff Viewer";

    public void Activate(IExtensionContext context)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));

        // 1. Register Activity Bar item (Order 40, Wrench/Repair glyph \uE90F)
        context.Workbench.RegisterActivityBarItem(new ActivityBarContribution
        {
            Id = ActivityId,
            Title = "DevTools Suite",
            IconGlyph = "\uE90F",
            Order = 40,
            CreateSidebarView = CreateSidebarView,
            CreateDefaultMainView = CreateDefaultMainView,
            DefaultCommandId = CmdDiff
        });

        // 2. Register Commands
        context.Commands.RegisterCommand(
            new CommandContribution
            {
                Id = CmdDiff,
                Title = "Text & JSON Diff Viewer",
                Category = "DevTools",
                IconGlyph = "\uE8AB"
            },
            _ => RunOnUiThreadAsync(() =>
            {
                OpenDiffTab(inSplit: false);
                return Task.CompletedTask;
            }));

        context.Commands.RegisterCommand(
            new CommandContribution
            {
                Id = CmdDiffFiles,
                Title = "Compare Files in Diff Viewer",
                Category = "DevTools",
                IconGlyph = "\uE8AB"
            },
            HandleDiffFilesCommandAsync);

        context.Commands.RegisterCommand(
            new CommandContribution
            {
                Id = CmdRegex,
                Title = "Live Regex Lab",
                Category = "DevTools",
                IconGlyph = "\uE721"
            },
            _ => RunOnUiThreadAsync(() =>
            {
                OpenRegexTab(inSplit: false);
                return Task.CompletedTask;
            }));

        context.Commands.RegisterCommand(
            new CommandContribution
            {
                Id = CmdJwt,
                Title = "JWT Inspector",
                Category = "DevTools",
                IconGlyph = "\uE8D7"
            },
            _ => RunOnUiThreadAsync(() =>
            {
                OpenJwtTab(inSplit: false);
                return Task.CompletedTask;
            }));

        context.Commands.RegisterCommand(
            new CommandContribution
            {
                Id = CmdEncoders,
                Title = "Encoders, Hashes, IDs & Timestamps",
                Category = "DevTools",
                IconGlyph = "\uE72E"
            },
            _ => RunOnUiThreadAsync(() =>
            {
                OpenEncodersTab(inSplit: false);
                return Task.CompletedTask;
            }));

        context.Commands.RegisterCommand(
            new CommandContribution
            {
                Id = CmdColorCron,
                Title = "Color WCAG & Cron Lab",
                Category = "DevTools",
                IconGlyph = "\uE790"
            },
            _ => RunOnUiThreadAsync(() =>
            {
                OpenColorCronTab(inSplit: false);
                return Task.CompletedTask;
            }));

        context.Commands.RegisterCommand(
            new CommandContribution
            {
                Id = CmdHashFile,
                Title = "Compute File Hashes (SHA-256 / MD5)",
                Category = "DevTools",
                IconGlyph = "\uE72E"
            },
            HandleHashFileCommandAsync);

        // 3. Register Dynamic File Context Actions (VS Code contributes.menus style)
        context.FileActions.RegisterFileAction(new FileActionContribution
        {
            Id = "toolbox.dev-tools.action.diffFiles",
            Title = "Compare in Diff Viewer",
            IconGlyph = "\uE8AB",
            Extensions = ["*"],
            CommandId = CmdDiffFiles,
            Priority = 85,
            Category = "DevTools",
            SupportsMultiSelect = true
        });

        context.FileActions.RegisterFileAction(new FileActionContribution
        {
            Id = "toolbox.dev-tools.action.hashFile",
            Title = "Compute File Hashes (SHA-256 / MD5)",
            IconGlyph = "\uE72E",
            Extensions = ["*"],
            CommandId = CmdHashFile,
            Priority = 60,
            Category = "DevTools",
            SupportsMultiSelect = false
        });

        // 4. Status Bar indicator
        UpdateStatusBar(_activeUtilityName);

        context.Logger.Info("DevTools", "Activated DevTools Suite extension (5 utility workspaces + 2 file context actions).");
    }

    public void Deactivate()
    {
        if (_context is not null)
        {
            _context.Workbench.RemoveStatusBarItem(StatusBarItemId);
            _context.FileActions.UnregisterByExtension(ExtensionId);
            _context.Logger.Info("DevTools", "Deactivated DevTools Suite extension.");
        }

        _encodersView = null;
        _context = null;
    }

    private UIElement CreateSidebarView()
    {
        IReadOnlyList<DevToolLauncherItem> tools =
        [
            new DevToolLauncherItem(
                Id: "diff",
                Title: "Text & JSON Diff Viewer",
                Category: "Compare",
                IconGlyph: "\uE8AB",
                Description: "Side-by-side Myers diff with Ignore Whitespace, Ignore Case, and Canonical JSON key-sorting.",
                Keywords: "diff compare json text patch merge canonical",
                OpenMain: () => OpenDiffTab(inSplit: false),
                OpenSplit: () => OpenDiffTab(inSplit: true)),

            new DevToolLauncherItem(
                Id: "regex",
                Title: "Live Regex Lab",
                Category: "Pattern",
                IconGlyph: "\uE721",
                Description: "ReDoS-safe .NET regex tester with recipe chips, match spans, capture groups & replace preview.",
                Keywords: "regex regexp pattern match replace group email url uuid semver ipv4",
                OpenMain: () => OpenRegexTab(inSplit: false),
                OpenSplit: () => OpenRegexTab(inSplit: true)),

            new DevToolLauncherItem(
                Id: "jwt",
                Title: "JWT Inspector",
                Category: "Security",
                IconGlyph: "\uE8D7",
                Description: "Decode Base64Url JWT header, payload, expiry status & send payload straight to JSON Schema Builder.",
                Keywords: "jwt token bearer oauth oidc claims header payload exp base64url",
                OpenMain: () => OpenJwtTab(inSplit: false),
                OpenSplit: () => OpenJwtTab(inSplit: true)),

            new DevToolLauncherItem(
                Id: "encoders",
                Title: "Encoders, Hashes & IDs",
                Category: "Crypto & IDs",
                IconGlyph: "\uE72E",
                Description: "Base64/URL/HTML/Hex two-way codec, MD5/SHA-1/256/512 text & file hashes, UUID/ULID & timestamps.",
                Keywords: "base64 base64url url html hex md5 sha1 sha256 sha512 hash checksum uuid guid ulid epoch unix timestamp iso8601",
                OpenMain: () => OpenEncodersTab(inSplit: false),
                OpenSplit: () => OpenEncodersTab(inSplit: true)),

            new DevToolLauncherItem(
                Id: "color-cron",
                Title: "Color WCAG & Cron Lab",
                Category: "Design & Time",
                IconGlyph: "\uE790",
                Description: "Interactive HEX/RGB/HSL WCAG 2.1 AA/AAA contrast checker + 5-field Cron humanizer & next 5 runs.",
                Keywords: "color hex rgb hsl wcag contrast accessibility cron schedule timer next runs",
                OpenMain: () => OpenColorCronTab(inSplit: false),
                OpenSplit: () => OpenColorCronTab(inSplit: true))
        ];

        return new DevToolsSidebarView(
            tools: tools,
            onCompareFiles: () => _ = _context?.Commands.ExecuteCommandAsync(CmdDiffFiles),
            onHashFile: () => _ = _context?.Commands.ExecuteCommandAsync(CmdHashFile),
            onCopyWithNotification: (title, value) =>
            {
                _context?.Workbench.CopyToClipboard(value);
                _context?.Workbench.ShowNotification(title, value, NotificationLevel.Success);
            });
    }

    private UIElement CreateDefaultMainView()
    {
        if (_context is null)
        {
            throw new InvalidOperationException("Extension has not been activated.");
        }

        UpdateStatusBar("Diff Viewer");
        return new DiffViewerTabView(_context, UpdateStatusBar);
    }

    private void OpenDiffTab(bool inSplit)
    {
        if (_context is null)
        {
            return;
        }

        var descriptor = new TabDescriptor
        {
            Id = TabIdDiff,
            Title = "Diff Viewer",
            Tooltip = "Side-by-Side Text & Canonical JSON Diff Viewer",
            IconGlyph = "\uE8AB",
            ContentFactory = () => new DiffViewerTabView(_context, UpdateStatusBar),
            CanClose = true,
            ReuseExisting = true
        };

        OpenDescriptor(descriptor, inSplit);
        UpdateStatusBar("Diff Viewer");
    }

    private void OpenRegexTab(bool inSplit)
    {
        if (_context is null)
        {
            return;
        }

        var descriptor = new TabDescriptor
        {
            Id = TabIdRegex,
            Title = "Regex Lab",
            Tooltip = "Live ReDoS-safe .NET Regex Lab",
            IconGlyph = "\uE721",
            ContentFactory = () => new RegexLabTabView(_context, UpdateStatusBar),
            CanClose = true,
            ReuseExisting = true
        };

        OpenDescriptor(descriptor, inSplit);
        UpdateStatusBar("Regex Lab");
    }

    private void OpenJwtTab(bool inSplit)
    {
        if (_context is null)
        {
            return;
        }

        var descriptor = new TabDescriptor
        {
            Id = TabIdJwt,
            Title = "JWT Inspector",
            Tooltip = "JSON Web Token Decoder & Claim Analyzer",
            IconGlyph = "\uE8D7",
            ContentFactory = () => new JwtInspectorTabView(_context, UpdateStatusBar),
            CanClose = true,
            ReuseExisting = true
        };

        OpenDescriptor(descriptor, inSplit);
        UpdateStatusBar("JWT Inspector");
    }

    private EncodersHashesTabView OpenEncodersTab(bool inSplit, EncodersTabSection? targetSection = null)
    {
        if (_context is null)
        {
            throw new InvalidOperationException("Extension has not been activated.");
        }

        EncodersHashesTabView? created = null;
        var descriptor = new TabDescriptor
        {
            Id = TabIdEncoders,
            Title = "Encoders & Hashes",
            Tooltip = "Encoders, Cryptographic Hashes, UUID/ULID & Timestamps",
            IconGlyph = "\uE72E",
            ContentFactory = () =>
            {
                created = new EncodersHashesTabView(_context, UpdateStatusBar);
                _encodersView = created;
                return created;
            },
            CanClose = true,
            ReuseExisting = true
        };

        OpenDescriptor(descriptor, inSplit);
        EncodersHashesTabView active = created ?? _encodersView ?? new EncodersHashesTabView(_context, UpdateStatusBar);
        _encodersView = active;

        if (targetSection.HasValue)
        {
            active.SelectSection(targetSection.Value);
        }

        UpdateStatusBar(targetSection == EncodersTabSection.Hashes ? "File Hashes" : "Encoders & Hashes");
        return active;
    }

    private void OpenColorCronTab(bool inSplit)
    {
        if (_context is null)
        {
            return;
        }

        var descriptor = new TabDescriptor
        {
            Id = TabIdColorCron,
            Title = "Color & Cron Lab",
            Tooltip = "WCAG 2.1 Contrast Checker & Cron Schedule Inspector",
            IconGlyph = "\uE790",
            ContentFactory = () => new ColorCronLabTabView(_context, UpdateStatusBar),
            CanClose = true,
            ReuseExisting = true
        };

        OpenDescriptor(descriptor, inSplit);
        UpdateStatusBar("Color & Cron Lab");
    }

    private void OpenDescriptor(TabDescriptor descriptor, bool inSplit)
    {
        if (_context is null)
        {
            return;
        }

        if (inSplit)
        {
            _context.Workbench.OpenTabInSplit(descriptor);
        }
        else
        {
            _context.Workbench.OpenTab(descriptor);
        }
    }

    private async Task HandleDiffFilesCommandAsync(object? argument)
    {
        if (_context is null)
        {
            return;
        }

        List<string> paths = ExtractFilePaths(argument);

        if (paths.Count < 2)
        {
            // Prompt user via multi-file picker on UI thread.
            IReadOnlyList<string> picked = await RunOnUiThreadAsync(async () =>
            {
                var picker = new FileOpenPicker
                {
                    SuggestedStartLocation = PickerLocationId.DocumentsLibrary
                };
                picker.FileTypeFilter.Add("*");
                if (_context.MainWindowHandle != IntPtr.Zero)
                {
                    InitializeWithWindow.Initialize(picker, _context.MainWindowHandle);
                }

                IReadOnlyList<StorageFile> files = await picker.PickMultipleFilesAsync();
                return (IReadOnlyList<string>)files.Select(f => f.Path).ToArray();
            });

            foreach (string p in picked)
            {
                if (!paths.Contains(p, StringComparer.OrdinalIgnoreCase))
                {
                    paths.Add(p);
                }
            }
        }

        if (paths.Count == 0)
        {
            return;
        }

        if (paths.Count == 1)
        {
            // Load single file on Left side and let user load/paste Right side.
            string singlePath = paths[0];
            if (!File.Exists(singlePath))
            {
                _context.Workbench.ShowNotification("File Not Found", singlePath, NotificationLevel.Error);
                return;
            }

            string text = await File.ReadAllTextAsync(singlePath);
            await RunOnUiThreadAsync(() =>
            {
                _diffSessionCounter++;
                string tabId = $"devTools.diff.file.{_diffSessionCounter}";
                var view = new DiffViewerTabView(_context, UpdateStatusBar);
                view.LoadTexts(text, string.Empty, $"Left: {Path.GetFileName(singlePath)}", "Modified (Right)");
                _context.Workbench.OpenTab(new TabDescriptor
                {
                    Id = tabId,
                    Title = $"Diff: {Path.GetFileName(singlePath)}",
                    Tooltip = singlePath,
                    IconGlyph = "\uE8AB",
                    ContentFactory = () => view,
                    CanClose = true,
                    ReuseExisting = false
                });
                UpdateStatusBar("Diff Viewer");
                return Task.CompletedTask;
            });
            return;
        }

        string leftPath = paths[0];
        string rightPath = paths[1];
        if (!File.Exists(leftPath) || !File.Exists(rightPath))
        {
            _context.Workbench.ShowNotification(
                "Compare Failed",
                "Both selected items must be existing files.",
                NotificationLevel.Warning);
            return;
        }

        string leftName = Path.GetFileName(leftPath);
        string rightName = Path.GetFileName(rightPath);

        DiffViewerTabView? diffView = null;
        await RunOnUiThreadAsync(() =>
        {
            _diffSessionCounter++;
            string tabId = $"devTools.diff.pair.{_diffSessionCounter}";
            diffView = new DiffViewerTabView(_context, UpdateStatusBar);

            _context.Workbench.OpenTab(new TabDescriptor
            {
                Id = tabId,
                Title = $"Diff: {leftName} ↔ {rightName}",
                Tooltip = $"{leftPath}\nvs\n{rightPath}",
                IconGlyph = "\uE8AB",
                ContentFactory = () => diffView,
                CanClose = true,
                ReuseExisting = false
            });

            UpdateStatusBar($"Diff: {leftName} ↔ {rightName}");
            return Task.CompletedTask;
        });

        if (diffView is not null)
        {
            await diffView.LoadFilesAsync(leftPath, rightPath);
        }
    }

    private async Task HandleHashFileCommandAsync(object? argument)
    {
        if (_context is null)
        {
            return;
        }

        string? filePath = argument as string;
        if (string.IsNullOrWhiteSpace(filePath))
        {
            List<string> extracted = ExtractFilePaths(argument);
            filePath = extracted.FirstOrDefault();
        }

        if (string.IsNullOrWhiteSpace(filePath))
        {
            filePath = await RunOnUiThreadAsync(async () =>
            {
                var picker = new FileOpenPicker
                {
                    SuggestedStartLocation = PickerLocationId.DocumentsLibrary
                };
                picker.FileTypeFilter.Add("*");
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

        EncodersHashesTabView? view = await RunOnUiThreadAsync(() =>
        {
            EncodersHashesTabView opened = OpenEncodersTab(inSplit: false, EncodersTabSection.Hashes);
            return Task.FromResult<EncodersHashesTabView?>(opened);
        });

        if (view is not null)
        {
            await view.HashFileAsync(filePath);
        }
    }

    private static List<string> ExtractFilePaths(object? argument)
    {
        var result = new List<string>();
        switch (argument)
        {
            case string single when !string.IsNullOrWhiteSpace(single):
                result.Add(single);
                break;
            case IEnumerable<string> many:
                foreach (string s in many)
                {
                    if (!string.IsNullOrWhiteSpace(s))
                    {
                        result.Add(s);
                    }
                }
                break;
        }
        return result;
    }

    private void UpdateStatusBar(string activeUtility)
    {
        _activeUtilityName = activeUtility;
        if (_context is null)
        {
            return;
        }

        _context.Workbench.SetStatusBarItem(new StatusBarItem
        {
            Id = StatusBarItemId,
            Text = $"DevTools: {activeUtility}",
            Tooltip = $"Active DevTools Suite utility ({activeUtility}). Click to open Diff Viewer.",
            Alignment = StatusBarAlignment.Right,
            Priority = 40,
            CommandId = CmdDiff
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
