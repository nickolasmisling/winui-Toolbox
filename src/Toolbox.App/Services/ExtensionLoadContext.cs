using System.Reflection;
using System.Runtime.Loader;

namespace Toolbox.App.Services;

/// <summary>
/// Collectible <see cref="AssemblyLoadContext"/> for dynamically loaded WinUI 3 extensions.
/// Delegates host contracts and Windows App SDK / WinUI / WinRT assemblies to
/// <see cref="AssemblyLoadContext.Default"/> so interface and UIElement type identity
/// is preserved across the host-extension boundary, while isolating extension-private
/// managed NuGet dependencies (via unlocked stream loading) and native DLLs
/// (e.g. <c>e_sqlite3.dll</c> in <c>runtimes\win-x64\native\</c>).
/// </summary>
public sealed class ExtensionLoadContext : AssemblyLoadContext
{
    private static readonly string[] SharedAssemblyPrefixes =
    [
        "Toolbox.Contracts",
        "Microsoft.WindowsAppSDK",
        "Microsoft.WinUI",
        "Microsoft.Windows.",
        "Microsoft.InteractiveExperiences.",
        "Microsoft.Graphics.",
        "Microsoft.UI.",
        "WinRT.Runtime",
        "System.",
        "Microsoft.CSharp",
        "Microsoft.VisualBasic",
        "mscorlib",
        "netstandard"
    ];

    private readonly AssemblyDependencyResolver _resolver;
    private readonly string _extensionDirectory;

    public ExtensionLoadContext(string extensionName, string entryAssemblyPath)
        : base(name: $"Extension:{extensionName}", isCollectible: true)
    {
        _resolver = new AssemblyDependencyResolver(entryAssemblyPath);
        _extensionDirectory = Path.GetDirectoryName(entryAssemblyPath) ?? AppContext.BaseDirectory;
    }

    public string ExtensionDirectory => _extensionDirectory;

    /// <summary>
    /// Loads a managed assembly (and optional matching PDB) from in-memory byte streams so
    /// the extension and its private NuGet DLLs are never file-locked on Windows, enabling
    /// live rebuild + hot-reload.
    /// </summary>
    public Assembly LoadAssemblyUnlocked(string assemblyPath)
    {
        var dllBytes = File.ReadAllBytes(assemblyPath);
        using var dllStream = new MemoryStream(dllBytes);

        var pdbPath = Path.ChangeExtension(assemblyPath, ".pdb");
        if (File.Exists(pdbPath))
        {
            try
            {
                var pdbBytes = File.ReadAllBytes(pdbPath);
                using var pdbStream = new MemoryStream(pdbBytes);
                return LoadFromStream(dllStream, pdbStream);
            }
            catch
            {
                dllStream.Position = 0;
            }
        }

        return LoadFromStream(dllStream);
    }

    /// <summary>
    /// Resolves an extension-private managed assembly path via <see cref="AssemblyDependencyResolver"/>
    /// and directory fallbacks inside the extension folder.
    /// </summary>
    public string? ResolveManagedAssemblyPath(AssemblyName assemblyName)
    {
        var name = assemblyName.Name;
        if (string.IsNullOrEmpty(name))
        {
            return null;
        }

        var resolvedPath = _resolver.ResolveAssemblyToPath(assemblyName);
        if (!string.IsNullOrEmpty(resolvedPath) && File.Exists(resolvedPath))
        {
            return resolvedPath;
        }

        string[] candidates =
        [
            Path.Combine(_extensionDirectory, name + ".dll"),
            Path.Combine(_extensionDirectory, "runtimes", "win-x64", "lib", "net8.0", name + ".dll"),
            Path.Combine(_extensionDirectory, "runtimes", "win", "lib", "net8.0", name + ".dll")
        ];

        foreach (var candidate in candidates)
        {
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    /// <summary>
    /// Resolves an extension-private native/unmanaged DLL path (such as <c>e_sqlite3</c> -> <c>e_sqlite3.dll</c>)
    /// via <see cref="AssemblyDependencyResolver"/> and standard extension native subfolders.
    /// </summary>
    public string? ResolveUnmanagedDllPath(string unmanagedDllName)
    {
        if (string.IsNullOrWhiteSpace(unmanagedDllName))
        {
            return null;
        }

        var resolverPath = _resolver.ResolveUnmanagedDllToPath(unmanagedDllName);
        if (!string.IsNullOrEmpty(resolverPath) && File.Exists(resolverPath))
        {
            return resolverPath;
        }

        var hasDllSuffix = unmanagedDllName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase);
        var fileNames = hasDllSuffix
            ? new[] { unmanagedDllName }
            : new[] { unmanagedDllName + ".dll", unmanagedDllName };

        string[] probeDirs =
        [
            _extensionDirectory,
            Path.Combine(_extensionDirectory, "runtimes", "win-x64", "native"),
            Path.Combine(_extensionDirectory, "runtimes", "win", "native"),
            Path.Combine(_extensionDirectory, "x64")
        ];

        foreach (var dir in probeDirs)
        {
            foreach (var fileName in fileNames)
            {
                var candidate = Path.Combine(dir, fileName);
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
        }

        return null;
    }

    protected override Assembly? Load(AssemblyName assemblyName)
    {
        var name = assemblyName.Name;
        if (string.IsNullOrEmpty(name))
        {
            return null;
        }

        // Delegate shared contracts, WinUI 3 / WindowsAppSDK, WinRT, and framework assemblies to Default ALC.
        if (IsSharedHostAssembly(name))
        {
            return null;
        }

        // Delegate any assembly already loaded in the Default context by exact name.
        foreach (var defaultAsm in Default.Assemblies)
        {
            if (string.Equals(defaultAsm.GetName().Name, name, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
        }

        var managedPath = ResolveManagedAssemblyPath(assemblyName);
        if (!string.IsNullOrEmpty(managedPath))
        {
            return LoadAssemblyUnlocked(managedPath);
        }

        return null;
    }

    protected override IntPtr LoadUnmanagedDll(string unmanagedDllName)
    {
        var libraryPath = ResolveUnmanagedDllPath(unmanagedDllName);
        if (!string.IsNullOrEmpty(libraryPath))
        {
            return LoadUnmanagedDllFromPath(libraryPath);
        }

        return IntPtr.Zero;
    }

    public static bool IsSharedHostAssembly(string assemblyName)
    {
        foreach (var prefix in SharedAssemblyPrefixes)
        {
            if (assemblyName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
