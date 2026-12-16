using System.Reflection;
using System.Text.Json;
using System.Xml.Linq;
using Toolbox.Contracts;
using Xunit;

namespace Toolbox.Tests;

public sealed class ExtensionPackagingAndDeploymentTests
{
    private static string RepoRoot
    {
        get
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir is not null)
            {
                if (File.Exists(Path.Combine(dir.FullName, "WinUIToolbox.sln")))
                {
                    return dir.FullName;
                }
                dir = dir.Parent;
            }
            throw new DirectoryNotFoundException("Could not locate WinUIToolbox.sln from test output directory.");
        }
    }

    [Theory]
    [InlineData("file-explorer", "toolbox.file-explorer", "Toolbox.Extension.FileExplorer.dll", "Toolbox.Extension.FileExplorer.FileExplorerExtension")]
    [InlineData("json-schema-builder", "toolbox.json-schema-builder", "Toolbox.Extension.JsonSchemaBuilder.dll", "Toolbox.Extension.JsonSchemaBuilder.JsonSchemaBuilderExtension")]
    [InlineData("api-client", "toolbox.api-client", "Toolbox.Extension.ApiClient.dll", "Toolbox.Extension.ApiClient.ApiClientExtension")]
    [InlineData("dev-tools", "toolbox.dev-tools", "Toolbox.Extension.DevTools.dll", "Toolbox.Extension.DevTools.DevToolsExtension")]
    [InlineData("terminal-runner", "toolbox.terminal-runner", "Toolbox.Extension.TerminalRunner.dll", "Toolbox.Extension.TerminalRunner.TerminalRunnerExtension")]
    [InlineData("sqlite-studio", "toolbox.sqlite-studio", "Toolbox.Extension.SqliteStudio.dll", "Toolbox.Extension.SqliteStudio.SqliteStudioExtension")]
    [InlineData("git-workbench", "toolbox.git-workbench", "Toolbox.Extension.GitWorkbench.dll", "Toolbox.Extension.GitWorkbench.GitWorkbenchExtension")]
    [InlineData("markdown-studio", "toolbox.markdown-studio", "Toolbox.Extension.MarkdownStudio.dll", "Toolbox.Extension.MarkdownStudio.MarkdownStudioExtension")]
    [InlineData("data-studio", "toolbox.data-studio", "Toolbox.Extension.DataStudio.dll", "Toolbox.Extension.DataStudio.DataStudioExtension")]
    [InlineData("log-inspector", "toolbox.log-inspector", "Toolbox.Extension.LogInspector.dll", "Toolbox.Extension.LogInspector.LogInspectorExtension")]
    [InlineData("network-studio", "toolbox.network-studio", "Toolbox.Extension.NetworkStudio.dll", "Toolbox.Extension.NetworkStudio.NetworkStudioExtension")]
    [InlineData("diagram-studio", "toolbox.diagram-studio", "Toolbox.Extension.DiagramStudio.dll", "Toolbox.Extension.DiagramStudio.DiagramStudioExtension")]
    [InlineData("snippet-vault", "toolbox.snippet-vault", "Toolbox.Extension.SnippetVault.dll", "Toolbox.Extension.SnippetVault.SnippetVaultExtension")]
    [InlineData("windows-system", "toolbox.windows-system", "Toolbox.Extension.WindowsSystem.dll", "Toolbox.Extension.WindowsSystem.WindowsSystemExtension")]
    [InlineData("code-workbench", "toolbox.code-workbench", "Toolbox.Extension.CodeWorkbench.dll", "Toolbox.Extension.CodeWorkbench.CodeWorkbenchExtension")]
    [InlineData("utilities-hub", "toolbox.utilities-hub", "Toolbox.Extension.UtilitiesHub.dll", "Toolbox.Extension.UtilitiesHub.UtilitiesHubExtension")]
    [InlineData("document-studio", "toolbox.document-studio", "Toolbox.Extension.DocumentStudio.dll", "Toolbox.Extension.DocumentStudio.DocumentStudioExtension")]
    [InlineData("publishing-studio", "toolbox.publishing-studio", "Toolbox.Extension.PublishingStudio.dll", "Toolbox.Extension.PublishingStudio.PublishingStudioExtension")]
    [InlineData("ai-mcp-studio", "toolbox.ai-mcp-studio", "Toolbox.Extension.AiMcpStudio.dll", "Toolbox.Extension.AiMcpStudio.AiMcpStudioExtension")]
    [InlineData("power-rename", "toolbox.power-rename", "Toolbox.Extension.PowerRename.dll", "Toolbox.Extension.PowerRename.PowerRenameExtension")]
    [InlineData("crypto-qr-studio", "toolbox.crypto-qr-studio", "Toolbox.Extension.CryptoQrStudio.dll", "Toolbox.Extension.CryptoQrStudio.CryptoQrExtension")]
    [InlineData("hex-compression", "toolbox.hex-compression", "Toolbox.Extension.HexCompression.dll", "Toolbox.Extension.HexCompression.HexCompressionExtension")]
    [InlineData("realtime-api", "toolbox.realtime-api", "Toolbox.Extension.RealtimeApi.dll", "Toolbox.Extension.RealtimeApi.RealtimeApiExtension")]
    [InlineData("hosts-services", "toolbox.hosts-services", "Toolbox.Extension.HostsServices.dll", "Toolbox.Extension.HostsServices.HostsServicesExtension")]
    public void DeployedExtension_HasValidManifest_DllExists_NoHostContractsCopy_AndZeroXamlOrXbf(
        string folderName,
        string expectedId,
        string expectedAssembly,
        string expectedEntryType)
    {
        var deployDir = Path.Combine(RepoRoot, "artifacts", "extensions", folderName);
        Assert.True(Directory.Exists(deployDir), $"Deployed extension directory missing: {deployDir}");

        var manifestPath = Path.Combine(deployDir, "extension.json");
        Assert.True(File.Exists(manifestPath), $"Manifest missing: {manifestPath}");

        var manifest = JsonSerializer.Deserialize<ExtensionManifest>(
            File.ReadAllText(manifestPath),
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

        Assert.NotNull(manifest);
        Assert.Equal(expectedId, manifest!.Id);
        Assert.False(string.IsNullOrWhiteSpace(manifest.Name));
        Assert.Equal(expectedAssembly, manifest.EntryAssembly);
        Assert.Equal(expectedEntryType, manifest.EntryType);
        Assert.False(string.IsNullOrWhiteSpace(manifest.IconGlyph));

        var dllPath = Path.Combine(deployDir, expectedAssembly);
        Assert.True(File.Exists(dllPath), $"Deployed extension assembly missing: {dllPath}");

        // Never deploy Toolbox.Contracts.dll alongside extensions (preserves single host contract type identity)
        Assert.False(File.Exists(Path.Combine(deployDir, "Toolbox.Contracts.dll")),
            $"Extension '{folderName}' must not deploy Toolbox.Contracts.dll.");

        // Verify ZERO .xaml or .xbf files in deployed directory
        var xamlOrXbfFiles = Directory.EnumerateFiles(deployDir, "*.*", SearchOption.AllDirectories)
            .Where(f => f.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase) ||
                        f.EndsWith(".xbf", StringComparison.OrdinalIgnoreCase))
            .ToList();
        Assert.Empty(xamlOrXbfFiles);

        // Verify ZERO .xaml or .xbf embedded manifest resources inside the assembly
        var asm = Assembly.LoadFrom(dllPath);
        var xamlResources = asm.GetManifestResourceNames()
            .Where(r => r.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase) ||
                        r.EndsWith(".xbf", StringComparison.OrdinalIgnoreCase))
            .ToList();
        Assert.Empty(xamlResources);
    }

    [Fact]
    public void SqliteStudioDeployment_BundlesPrivateManagedAndNativeDependencies()
    {
        var deployDir = Path.Combine(RepoRoot, "artifacts", "extensions", "sqlite-studio");
        Assert.True(File.Exists(Path.Combine(deployDir, "Microsoft.Data.Sqlite.dll")));
        Assert.True(File.Exists(Path.Combine(deployDir, "SQLitePCLRaw.core.dll")));
        Assert.True(File.Exists(Path.Combine(deployDir, "SQLitePCLRaw.batteries_v2.dll")));
        Assert.True(File.Exists(Path.Combine(deployDir, "SQLitePCLRaw.provider.e_sqlite3.dll")));
        Assert.True(File.Exists(Path.Combine(deployDir, "Toolbox.Extension.SqliteStudio.deps.json")));
        Assert.True(File.Exists(Path.Combine(deployDir, "e_sqlite3.dll")));
        Assert.True(File.Exists(Path.Combine(deployDir, "runtimes", "win-x64", "native", "e_sqlite3.dll")));
    }

    [Fact]
    public void ExtensionSourceFolders_ContainZeroXamlFiles()
    {
        var extensionsSrc = Path.Combine(RepoRoot, "src", "Extensions");
        var xamlFiles = Directory.EnumerateFiles(extensionsSrc, "*.xaml", SearchOption.AllDirectories)
            .Where(p => !p.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") &&
                        !p.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .ToList();

        Assert.Empty(xamlFiles);
    }

    [Fact]
    public void ToolboxAppCsproj_HasZeroStaticProjectReferencesToExtensions()
    {
        var appCsproj = Path.Combine(RepoRoot, "src", "Toolbox.App", "Toolbox.App.csproj");
        Assert.True(File.Exists(appCsproj));

        var doc = XDocument.Load(appCsproj);
        var projectRefs = doc.Descendants()
            .Where(e => e.Name.LocalName == "ProjectReference")
            .Select(e => e.Attribute("Include")?.Value ?? string.Empty)
            .ToList();

        Assert.Single(projectRefs);
        Assert.Contains("Toolbox.Contracts.csproj", projectRefs[0], StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(projectRefs, r => r.Contains("Extension", StringComparison.OrdinalIgnoreCase));
    }
}
