using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace Toolbox.App.Services;

public sealed record ExtensionScaffoldRequest(
    string Name,
    string Id,
    string Author,
    string Description,
    string IconGlyph,
    string TargetParentFolder,
    string? DeployRootFolder = null);

public sealed record ExtensionScaffoldResult(
    bool Success,
    string ProjectDirectory,
    string ProjectFilePath,
    string DeployFolder,
    string? ErrorMessage = null);

public sealed record ExtensionBuildResult(
    bool Success,
    int ExitCode,
    string Output);

/// <summary>
/// Generates a complete, ready-to-compile pure-C# WinUI 3 extension project and optionally
/// compiles it via <c>dotnet build</c> so it can be hot-loaded directly into the running workbench.
/// </summary>
public sealed class ExtensionScaffoldService
{
    public static string DefaultExtensionsSourceFolder
    {
        get
        {
            var repoRoot = ExtensionManager.FindRepoRoot();
            if (!string.IsNullOrEmpty(repoRoot))
            {
                return Path.Combine(repoRoot, "src", "Extensions");
            }

            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                "WinUIToolboxExtensions");
        }
    }

    public static string ToPascalIdentifier(string raw)
    {
        var parts = Regex.Split(raw ?? string.Empty, @"[^A-Za-z0-9]+")
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(p => char.ToUpperInvariant(p[0]) + (p.Length > 1 ? p[1..] : string.Empty));

        var joined = string.Concat(parts);
        if (string.IsNullOrEmpty(joined) || char.IsDigit(joined[0]))
        {
            joined = "Custom" + joined;
        }
        return joined;
    }

    public static string ToSlug(string raw)
    {
        var slug = Regex.Replace((raw ?? string.Empty).Trim().ToLowerInvariant(), @"[^a-z0-9]+", "-").Trim('-');
        return string.IsNullOrEmpty(slug) ? "custom-extension" : slug;
    }

    public ExtensionScaffoldResult Scaffold(ExtensionScaffoldRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Name))
        {
            return new ExtensionScaffoldResult(false, string.Empty, string.Empty, string.Empty, "Extension name is required.");
        }

        if (string.IsNullOrWhiteSpace(request.Id))
        {
            return new ExtensionScaffoldResult(false, string.Empty, string.Empty, string.Empty, "Extension ID is required.");
        }

        if (string.IsNullOrWhiteSpace(request.TargetParentFolder))
        {
            return new ExtensionScaffoldResult(false, string.Empty, string.Empty, string.Empty, "Target folder is required.");
        }

        try
        {
            var safePascal = ToPascalIdentifier(request.Name);
            var slug = ToSlug(request.Id.Contains('.') ? request.Id.Split('.').Last() : request.Name);
            var projectName = $"Toolbox.Extension.{safePascal}";
            var projectDir = Path.Combine(Path.GetFullPath(request.TargetParentFolder), projectName);
            var uiDir = Path.Combine(projectDir, "UI");

            if (Directory.Exists(projectDir) && Directory.EnumerateFileSystemEntries(projectDir).Any())
            {
                return new ExtensionScaffoldResult(false, projectDir, string.Empty, string.Empty,
                    $"Folder already exists and is not empty: {projectDir}");
            }

            Directory.CreateDirectory(uiDir);

            var repoRoot = ExtensionManager.FindRepoRoot();
            var contractsPath = ResolveContractsProjectPath(projectDir, repoRoot);
            var deployRoot = !string.IsNullOrWhiteSpace(request.DeployRootFolder)
                ? Path.GetFullPath(request.DeployRootFolder)
                : (!string.IsNullOrEmpty(repoRoot)
                    ? Path.Combine(repoRoot, "artifacts", "extensions")
                    : Path.Combine(AppContext.BaseDirectory, "extensions"));

            var deployFolder = Path.Combine(deployRoot, slug);
            var glyph = NormalizeGlyph(request.IconGlyph);
            var glyphEscaped = EscapeUnicodeForJsonAndCSharp(glyph);
            var author = string.IsNullOrWhiteSpace(request.Author) ? Environment.UserName : request.Author.Trim();
            var description = string.IsNullOrWhiteSpace(request.Description)
                ? $"{request.Name.Trim()} extension for WinUI Toolbox."
                : request.Description.Trim();
            var cmdPrefix = char.ToLowerInvariant(safePascal[0]) + (safePascal.Length > 1 ? safePascal[1..] : string.Empty);

            // 1. .csproj
            var csprojPath = Path.Combine(projectDir, $"{projectName}.csproj");
            var useRepoProps = !string.IsNullOrEmpty(repoRoot) &&
                projectDir.StartsWith(repoRoot, StringComparison.OrdinalIgnoreCase);

            var tfmLine = useRepoProps ? "$(ToolboxTargetFramework)" : "net8.0-windows10.0.19041.0";
            var minVerLine = useRepoProps ? "$(ToolboxTargetPlatformMinVersion)" : "10.0.19041.0";
            var sdkVerLine = useRepoProps ? "$(ToolboxWindowsAppSdkVersion)" : "1.6.250602001";
            var buildToolsVerLine = useRepoProps ? "$(ToolboxBuildToolsVersion)" : "10.0.26100.1742";
            var deployExpr = useRepoProps
                ? $"$(ToolboxExtensionsOutputRoot)\\{slug}"
                : deployFolder;

            var csprojContent = $"""
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>{tfmLine}</TargetFramework>
                    <TargetPlatformMinVersion>{minVerLine}</TargetPlatformMinVersion>
                    <RootNamespace>{projectName}</RootNamespace>
                    <AssemblyName>{projectName}</AssemblyName>
                    <Platforms>x64</Platforms>
                    <RuntimeIdentifiers>win-x64</RuntimeIdentifiers>
                    <UseWinUI>true</UseWinUI>
                    <EnableMsixTooling>true</EnableMsixTooling>
                    <EnableDefaultPageItems>false</EnableDefaultPageItems>
                    <Nullable>enable</Nullable>
                    <ImplicitUsings>enable</ImplicitUsings>
                  </PropertyGroup>

                  <ItemGroup>
                    <PackageReference Include="Microsoft.WindowsAppSDK" Version="{sdkVerLine}" />
                    <PackageReference Include="Microsoft.Windows.SDK.BuildTools" Version="{buildToolsVerLine}" />
                    <ProjectReference Include="{contractsPath}">
                      <Private>false</Private>
                      <ExcludeAssets>runtime</ExcludeAssets>
                    </ProjectReference>
                  </ItemGroup>

                  <ItemGroup>
                    <None Include="extension.json" CopyToOutputDirectory="PreserveNewest" />
                  </ItemGroup>

                  <Target Name="DeployToolboxExtension" AfterTargets="Build">
                    <PropertyGroup>
                      <_ExtensionDeployDir>{deployExpr}</_ExtensionDeployDir>
                    </PropertyGroup>
                    <MakeDir Directories="$(_ExtensionDeployDir)" />
                    <Copy SourceFiles="$(MSBuildProjectDirectory)\extension.json" DestinationFolder="$(_ExtensionDeployDir)" SkipUnchangedFiles="true" />
                    <Copy SourceFiles="$(TargetPath)" DestinationFolder="$(_ExtensionDeployDir)" SkipUnchangedFiles="true" />
                    <Copy SourceFiles="$(TargetDir)$(TargetName).pdb" DestinationFolder="$(_ExtensionDeployDir)" SkipUnchangedFiles="true" Condition="Exists('$(TargetDir)$(TargetName).pdb')" />
                    <Message Importance="high" Text="[{safePascal}] Deployed extension to $(_ExtensionDeployDir)" />
                  </Target>
                </Project>
                """;
            File.WriteAllText(csprojPath, csprojContent, Encoding.UTF8);

            // 2. extension.json
            var manifestContent = $$"""
                {
                  "id": "{{EscapeJson(request.Id.Trim())}}",
                  "name": "{{EscapeJson(request.Name.Trim())}}",
                  "version": "1.0.0",
                  "description": "{{EscapeJson(description)}}",
                  "author": "{{EscapeJson(author)}}",
                  "entryAssembly": "{{projectName}}.dll",
                  "entryType": "{{projectName}}.{{safePascal}}Extension",
                  "iconGlyph": "{{glyphEscaped}}",
                  "categories": ["Utilities", "Custom"]
                }
                """;
            File.WriteAllText(Path.Combine(projectDir, "extension.json"), manifestContent, Encoding.UTF8);

            // 3. Entry Extension class
            var extCsContent = $$"""
                using Toolbox.Contracts;
                using {{projectName}}.UI;

                namespace {{projectName}};

                public sealed class {{safePascal}}Extension : IToolboxExtension
                {
                    public const string OpenCommandId = "{{cmdPrefix}}.open";
                    public const string ActivityId = "{{EscapeJson(request.Id.Trim())}}.activity";
                    public const string StatusId = "{{EscapeJson(request.Id.Trim())}}.status";

                    private IExtensionContext? _context;

                    public void Activate(IExtensionContext context)
                    {
                        _context = context;

                        context.Commands.RegisterCommand(new CommandContribution
                        {
                            Id = OpenCommandId,
                            Title = "Open {{EscapeJson(request.Name.Trim())}}",
                            Category = "{{EscapeJson(request.Name.Trim())}}",
                            IconGlyph = "{{glyphEscaped}}"
                        }, _ =>
                        {
                            context.Workbench.OpenTab(new TabDescriptor
                            {
                                Id = "{{cmdPrefix}}.mainTab",
                                Title = "{{EscapeJson(request.Name.Trim())}}",
                                Tooltip = "{{EscapeJson(description)}}",
                                IconGlyph = "{{glyphEscaped}}",
                                ContentFactory = () => new {{safePascal}}TabView(context),
                                CanClose = true,
                                ReuseExisting = true
                            });
                            return Task.CompletedTask;
                        });

                        context.Workbench.RegisterActivityBarItem(new ActivityBarContribution
                        {
                            Id = ActivityId,
                            Title = "{{EscapeJson(request.Name.Trim())}}",
                            IconGlyph = "{{glyphEscaped}}",
                            Order = 80,
                            DefaultCommandId = OpenCommandId,
                            CreateSidebarView = () => new {{safePascal}}SidebarView(context, OpenCommandId),
                            CreateDefaultMainView = () => new {{safePascal}}TabView(context)
                        });

                        context.Workbench.SetStatusBarItem(new StatusBarItem
                        {
                            Id = StatusId,
                            Text = "{{EscapeJson(request.Name.Trim())}}: Ready",
                            Tooltip = "Click to open {{EscapeJson(request.Name.Trim())}}",
                            Alignment = StatusBarAlignment.Right,
                            Priority = 10,
                            CommandId = OpenCommandId
                        });

                        context.Logger.Info("{{safePascal}}", "{{EscapeJson(request.Name.Trim())}} activated.");
                    }

                    public void Deactivate()
                    {
                        _context?.Workbench.RemoveStatusBarItem(StatusId);
                        _context = null;
                    }
                }
                """;
            File.WriteAllText(Path.Combine(projectDir, $"{safePascal}Extension.cs"), extCsContent, Encoding.UTF8);

            // 4. Pure C# Sidebar View
            var sidebarCsContent = $$"""
                using Microsoft.UI.Xaml;
                using Microsoft.UI.Xaml.Controls;
                using Toolbox.Contracts;

                namespace {{projectName}}.UI;

                internal sealed class {{safePascal}}SidebarView : UserControl
                {
                    public {{safePascal}}SidebarView(IExtensionContext context, string openCommandId)
                    {
                        var stack = new StackPanel
                        {
                            Spacing = 12,
                            Padding = new Thickness(12)
                        };

                        stack.Children.Add(new TextBlock
                        {
                            Text = "{{EscapeJson(description)}}",
                            TextWrapping = TextWrapping.Wrap,
                            Opacity = 0.8,
                            FontSize = 12.5
                        });

                        var openBtn = new Button
                        {
                            Content = "Open Workspace Tab",
                            HorizontalAlignment = HorizontalAlignment.Stretch
                        };
                        openBtn.Click += async (_, _) => await context.Commands.ExecuteCommandAsync(openCommandId);
                        stack.Children.Add(openBtn);

                        var splitBtn = new Button
                        {
                            Content = "Open in Split Pane",
                            HorizontalAlignment = HorizontalAlignment.Stretch
                        };
                        splitBtn.Click += (_, _) =>
                        {
                            context.Workbench.OpenTabInSplit(new TabDescriptor
                            {
                                Id = "{{cmdPrefix}}.splitTab",
                                Title = "{{EscapeJson(request.Name.Trim())}} (Split)",
                                IconGlyph = "{{glyphEscaped}}",
                                ContentFactory = () => new {{safePascal}}TabView(context)
                            });
                        };
                        stack.Children.Add(splitBtn);

                        Content = stack;
                    }
                }
                """;
            File.WriteAllText(Path.Combine(uiDir, $"{safePascal}SidebarView.cs"), sidebarCsContent, Encoding.UTF8);

            // 5. Pure C# Main Tab View
            var tabCsContent = $$"""
                using Microsoft.UI.Text;
                using Microsoft.UI.Xaml;
                using Microsoft.UI.Xaml.Controls;
                using Toolbox.Contracts;

                namespace {{projectName}}.UI;

                internal sealed class {{safePascal}}TabView : UserControl
                {
                    public {{safePascal}}TabView(IExtensionContext context)
                    {
                        var stack = new StackPanel
                        {
                            Spacing = 16,
                            Padding = new Thickness(28),
                            MaxWidth = 720,
                            HorizontalAlignment = HorizontalAlignment.Left
                        };

                        stack.Children.Add(new TextBlock
                        {
                            Text = "{{EscapeJson(request.Name.Trim())}}",
                            FontSize = 24,
                            FontWeight = FontWeights.SemiBold
                        });

                        stack.Children.Add(new TextBlock
                        {
                            Text = "{{EscapeJson(description)}}",
                            Opacity = 0.8,
                            TextWrapping = TextWrapping.Wrap
                        });

                        var inputBox = new TextBox
                        {
                            Header = "Quick Note (persisted via ISettingsStore)",
                            PlaceholderText = "Type something to save...",
                            Text = context.Settings.Get(context.ExtensionId, "sampleNote", string.Empty) ?? string.Empty
                        };
                        stack.Children.Add(inputBox);

                        var btnRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                        var saveBtn = new Button { Content = "Save & Notify" };
                        saveBtn.Click += (_, _) =>
                        {
                            context.Settings.Set(context.ExtensionId, "sampleNote", inputBox.Text);
                            context.Workbench.ShowNotification(
                                "{{EscapeJson(request.Name.Trim())}}",
                                "Saved note to WinUI Toolbox settings!",
                                NotificationLevel.Success);
                        };
                        btnRow.Children.Add(saveBtn);

                        var copyBtn = new Button { Content = "Copy Note" };
                        copyBtn.Click += (_, _) =>
                        {
                            context.Workbench.CopyToClipboard(inputBox.Text);
                            context.Workbench.ShowNotification("Copied", "Copied text to clipboard.", NotificationLevel.Info);
                        };
                        btnRow.Children.Add(copyBtn);

                        stack.Children.Add(btnRow);

                        Content = new ScrollViewer { Content = stack };
                    }
                }
                """;
            File.WriteAllText(Path.Combine(uiDir, $"{safePascal}TabView.cs"), tabCsContent, Encoding.UTF8);

            return new ExtensionScaffoldResult(true, projectDir, csprojPath, deployFolder);
        }
        catch (Exception ex)
        {
            return new ExtensionScaffoldResult(false, string.Empty, string.Empty, string.Empty, ex.Message);
        }
    }

    public async Task<ExtensionBuildResult> BuildExtensionAsync(string csprojPath, CancellationToken cancellationToken = default)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "dotnet",
            Arguments = $"build \"{csprojPath}\" -p:Platform=x64 -v:minimal",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        using var process = Process.Start(psi);
        if (process is null)
        {
            return new ExtensionBuildResult(false, -1, "Failed to start dotnet build.");
        }

        var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);

        await process.WaitForExitAsync(cancellationToken);
        var stdout = await stdoutTask;
        var stderr = await stderrTask;
        var combined = string.IsNullOrWhiteSpace(stderr)
            ? stdout
            : $"{stdout}{Environment.NewLine}{stderr}";

        return new ExtensionBuildResult(process.ExitCode == 0, process.ExitCode, combined.Trim());
    }

    private static string ResolveContractsProjectPath(string projectDir, string? repoRoot)
    {
        if (!string.IsNullOrEmpty(repoRoot))
        {
            var contractsFull = Path.Combine(repoRoot, "src", "Toolbox.Contracts", "Toolbox.Contracts.csproj");
            if (File.Exists(contractsFull))
            {
                return Path.GetRelativePath(projectDir, contractsFull);
            }
        }

        return @"..\..\Toolbox.Contracts\Toolbox.Contracts.csproj";
    }

    private static string NormalizeGlyph(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return "\uE74C";
        }

        var trimmed = raw.Trim();
        if (trimmed.StartsWith(@"\u", StringComparison.OrdinalIgnoreCase) && trimmed.Length == 6 &&
            ushort.TryParse(trimmed[2..], System.Globalization.NumberStyles.HexNumber, null, out var code))
        {
            return ((char)code).ToString();
        }

        return trimmed[..1];
    }

    private static string EscapeUnicodeForJsonAndCSharp(string glyph)
    {
        var c = string.IsNullOrEmpty(glyph) ? '\uE74C' : glyph[0];
        return $"\\u{(int)c:X4}";
    }

    private static string EscapeJson(string input) =>
        input.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "").Replace("\n", " ");
}
