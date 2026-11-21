using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Text.Json;
using Pixel.Automation.Core;

namespace Pixel.Automation.Authoring;

public sealed record ComponentPluginDiagnostic(string Code, string Plugin, string Path, string Message);

public sealed record ComponentPluginLoadResult(string PixelHome, IReadOnlyList<Assembly> Assemblies,
    IReadOnlyList<ComponentPluginDiagnostic> Diagnostics, AssemblyLoadContext? LoadContext);

/// <summary>Loads the small allowlisted set of Designer component plugins for authoring discovery.</summary>
public static class ComponentPluginLoader
{
    public static readonly IReadOnlyList<string> SupportedPlugins =
    [
        "Pixel.Automation.Window.Management.Components",
        "Pixel.Automation.Windows.Shell",
        "Pixel.Automation.CloudFile",
        "Pixel.Automation.Assertions.Components"
    ];

    public static ComponentPluginLoadResult Load(string pixelHome)
    {
        var home = Path.TrimEndingDirectorySeparator(Path.GetFullPath(pixelHome));
        var manifestPath = Path.Combine(home, "Plugins.json");
        var pluginsRoot = Path.Combine(home, "Plugins");
        var diagnostics = new List<ComponentPluginDiagnostic>();
        if (!File.Exists(manifestPath))
        {
            foreach (var plugin in SupportedPlugins)
                diagnostics.Add(new("AUTHORING_PLUGIN_UNAVAILABLE", plugin, Path.Combine(pluginsRoot, plugin, plugin + ".dll"),
                    $"Plugin '{plugin}' is unavailable because installation manifest '{manifestPath}' is missing."));
            return new(home, [], diagnostics, null);
        }

        JsonDocument manifest;
        try { manifest = JsonDocument.Parse(File.ReadAllText(manifestPath)); }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            foreach (var plugin in SupportedPlugins)
                diagnostics.Add(new("AUTHORING_PLUGIN_MANIFEST_INVALID", plugin, manifestPath,
                    $"Could not read the plugin manifest for '{plugin}' at '{manifestPath}': {ex.Message}"));
            return new(home, [], diagnostics, null);
        }

        var installed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var runtimePlatform = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "WINDOWS"
            : RuntimeInformation.IsOSPlatform(OSPlatform.Linux) ? "LINUX" : "MACOS";
        using (manifest)
        {
            if (manifest.RootElement.ValueKind != JsonValueKind.Array)
            {
                foreach (var plugin in SupportedPlugins)
                    diagnostics.Add(new("AUTHORING_PLUGIN_MANIFEST_INVALID", plugin, manifestPath,
                        $"Plugin manifest '{manifestPath}' must contain an array of installed plugin entries."));
                return new(home, [], diagnostics, null);
            }

            foreach (var plugin in SupportedPlugins)
            {
                var mainPath = Path.Combine(pluginsRoot, plugin, plugin + ".dll");
                var matchingEntries = manifest.RootElement.EnumerateArray().Where(item =>
                    item.ValueKind == JsonValueKind.Object && item.TryGetProperty("Name", out var name) &&
                    name.ValueKind == JsonValueKind.String && string.Equals(name.GetString(), plugin, StringComparison.OrdinalIgnoreCase)).ToArray();
                if (matchingEntries.Length == 0)
                {
                    diagnostics.Add(new("AUTHORING_PLUGIN_UNAVAILABLE", plugin, mainPath,
                        $"Plugin '{plugin}' is not listed in '{manifestPath}'; expected assembly '{mainPath}'."));
                    continue;
                }
                if (matchingEntries.Length != 1)
                {
                    diagnostics.Add(new("AUTHORING_PLUGIN_MANIFEST_INVALID", plugin, manifestPath,
                        $"Plugin '{plugin}' has {matchingEntries.Length} entries in '{manifestPath}'; expected exactly one entry and assembly '{mainPath}'."));
                    continue;
                }
                var entry = matchingEntries[0];
                if (!entry.TryGetProperty("Type", out var type) || type.ValueKind != JsonValueKind.Number || !type.TryGetInt32(out var pluginType))
                {
                    diagnostics.Add(new("AUTHORING_PLUGIN_MANIFEST_INVALID", plugin, manifestPath,
                        $"Manifest entry for plugin '{plugin}' in '{manifestPath}' has a Type value that is not an integer; expected assembly '{mainPath}'."));
                    continue;
                }
                if (pluginType != 1)
                {
                    diagnostics.Add(new("AUTHORING_PLUGIN_UNAVAILABLE", plugin, mainPath,
                        $"Manifest entry for plugin '{plugin}' in '{manifestPath}' does not mark it as an authoring component plugin; expected assembly '{mainPath}'."));
                    continue;
                }
                var platforms = entry.TryGetProperty("SupportedPlatforms", out var supported) && supported.ValueKind == JsonValueKind.Array
                    ? supported.EnumerateArray().Where(value => value.ValueKind == JsonValueKind.String).Select(value => value.GetString()!).ToArray()
                    : [];
                if (!platforms.Contains(runtimePlatform, StringComparer.OrdinalIgnoreCase))
                {
                    diagnostics.Add(new("AUTHORING_PLUGIN_PLATFORM_UNSUPPORTED", plugin, mainPath,
                        $"Plugin '{plugin}' does not support platform '{runtimePlatform}' according to '{manifestPath}' (supported: {string.Join(", ", platforms)}); expected assembly '{mainPath}'."));
                    continue;
                }
                if (!File.Exists(mainPath))
                {
                    diagnostics.Add(new("AUTHORING_PLUGIN_UNAVAILABLE", plugin, mainPath,
                        $"Plugin '{plugin}' is listed and supports '{runtimePlatform}', but its assembly is missing at '{mainPath}'."));
                    continue;
                }
                installed[plugin] = mainPath;
            }
        }

        if (installed.Count == 0) return new(home, [], diagnostics, null);
        var loadContext = new InstallationPluginLoadContext(home);
        var loaded = new List<Assembly>();
        foreach (var (plugin, path) in installed)
        {
            try
            {
                var resolver = new AssemblyDependencyResolver(path);
                var missingDependency = FindMissingDependency(home, path, resolver);
                if (missingDependency != null)
                {
                    diagnostics.Add(new("AUTHORING_PLUGIN_LOAD_FAILED", plugin, missingDependency,
                        $"Plugin '{plugin}' at '{path}' requires dependency '{Path.GetFileName(missingDependency)}', which is missing from selected PixelHome '{home}' at '{missingDependency}'."));
                    continue;
                }
                loadContext.AddResolver(resolver);
                var assembly = loadContext.LoadFromAssemblyPath(path);
                _ = assembly.GetExportedTypes(); // Fail here, with the plugin path, instead of later during authoring.
                loaded.Add(assembly);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
            {
                var dependencyMetadataPath = Path.ChangeExtension(path, ".deps.json");
                diagnostics.Add(new("AUTHORING_PLUGIN_LOAD_FAILED", plugin, dependencyMetadataPath,
                    $"Plugin '{plugin}' at '{path}' could not be loaded using dependency metadata '{dependencyMetadataPath}': {ex.Message}"));
            }
        }
        if (loaded.Count == 0) loadContext.Unload();
        return new(home, loaded, diagnostics, loaded.Count == 0 ? null : loadContext);
    }

    private static string? FindMissingDependency(string pixelHome, string pluginPath, AssemblyDependencyResolver resolver)
    {
        var depsPath = Path.ChangeExtension(pluginPath, ".deps.json");
        if (!File.Exists(depsPath)) return null;
        using var document = JsonDocument.Parse(File.ReadAllText(depsPath));
        var root = document.RootElement;
        if (!root.TryGetProperty("runtimeTarget", out var runtimeTarget) ||
            !runtimeTarget.TryGetProperty("name", out var targetName) || targetName.ValueKind != JsonValueKind.String ||
            !root.TryGetProperty("targets", out var targets) || !targets.TryGetProperty(targetName.GetString()!, out var target))
            return null;

        var frameworkNames = InstallationPluginLoadContext.SharedFrameworkNames;
        var sharedCore = typeof(Component).Assembly.GetName().Name!;
        var candidateDirectories = Directory.GetDirectories(Path.Combine(pixelHome, "Plugins"))
            .Append(pixelHome).ToArray();
        foreach (var library in target.EnumerateObject())
        {
            if (!library.Value.TryGetProperty("runtime", out var runtime) || runtime.ValueKind != JsonValueKind.Object) continue;
            foreach (var assemblyEntry in runtime.EnumerateObject())
            {
                var fileName = Path.GetFileName(assemblyEntry.Name);
                if (!fileName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) continue;
                var simpleName = Path.GetFileNameWithoutExtension(fileName);
                if (simpleName.Equals(Path.GetFileNameWithoutExtension(pluginPath), StringComparison.OrdinalIgnoreCase) ||
                    simpleName.Equals(sharedCore, StringComparison.OrdinalIgnoreCase) || frameworkNames.Contains(simpleName)) continue;
                var resolved = resolver.ResolveAssemblyToPath(new AssemblyName(simpleName));
                if (resolved != null && File.Exists(resolved) && IsUnder(pixelHome, resolved)) continue;
                if (candidateDirectories.Any(directory => File.Exists(Path.Combine(directory, fileName)))) continue;
                return resolved ?? Path.Combine(Path.GetDirectoryName(pluginPath)!, fileName);
            }
        }
        return null;
    }

    private static bool IsUnder(string root, string path)
    {
        var relative = Path.GetRelativePath(Path.GetFullPath(root), Path.GetFullPath(path));
        return !Path.IsPathRooted(relative) && relative != ".." &&
            !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    private sealed class InstallationPluginLoadContext : AssemblyLoadContext
    {
        private readonly Assembly coreAssembly = typeof(Component).Assembly;
        private readonly string pixelHome;
        private readonly string[] pluginDirectories;
        private readonly List<AssemblyDependencyResolver> resolvers = [];
        private readonly Dictionary<string, Assembly> explicitlySharedPixelAssemblies;
        private readonly HashSet<string> sharedFrameworkAssemblies = SharedFrameworkNames;
        public static HashSet<string> SharedFrameworkNames { get; } = GetSharedFrameworkAssemblyPaths()
            .Select(path => Path.GetFileNameWithoutExtension(path)).ToHashSet(StringComparer.OrdinalIgnoreCase);

        public InstallationPluginLoadContext(string pixelHome)
            : base("PixelAuthoringPlugins-" + Guid.NewGuid().ToString("N"), isCollectible: true)
        {
            this.pixelHome = pixelHome;
            explicitlySharedPixelAssemblies = new(StringComparer.OrdinalIgnoreCase)
            {
                [coreAssembly.GetName().Name!] = coreAssembly
            };
            pluginDirectories = Directory.GetDirectories(Path.Combine(pixelHome, "Plugins"))
                .Append(pixelHome).ToArray();
        }

        public void AddResolver(AssemblyDependencyResolver resolver) => resolvers.Add(resolver);

        protected override Assembly? Load(AssemblyName assemblyName)
        {
            if (assemblyName.Name != null && explicitlySharedPixelAssemblies.TryGetValue(assemblyName.Name, out var shared))
                return shared; // Plugin actors and the CLI must share Pixel.Core's Component identity.
            foreach (var resolver in resolvers)
            {
                var resolved = resolver.ResolveAssemblyToPath(assemblyName);
                if (resolved != null && IsInsidePixelHome(resolved)) return LoadFromAssemblyPath(resolved);
            }
            foreach (var directory in pluginDirectories)
            {
                var candidate = Path.Combine(directory, assemblyName.Name + ".dll");
                if (File.Exists(candidate) && IsInsidePixelHome(candidate)) return LoadFromAssemblyPath(candidate);
            }
            if (sharedFrameworkAssemblies.Contains(assemblyName.Name ?? "")) return null;
            throw new FileNotFoundException($"Dependency '{assemblyName.Name}' was not found in selected PixelHome '{pixelHome}'.");
        }

        protected override IntPtr LoadUnmanagedDll(string unmanagedDllName)
        {
            foreach (var resolver in resolvers)
            {
                var resolved = resolver.ResolveUnmanagedDllToPath(unmanagedDllName);
                if (resolved != null && IsInsidePixelHome(resolved)) return LoadUnmanagedDllFromPath(resolved);
            }
            return IntPtr.Zero;
        }

        private bool IsInsidePixelHome(string path)
        {
            var relative = Path.GetRelativePath(pixelHome, Path.GetFullPath(path));
            return !Path.IsPathRooted(relative) && relative != ".." &&
                !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
        }

        private static IEnumerable<string> GetSharedFrameworkAssemblyPaths()
        {
            var runtimeDirectory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(RuntimeEnvironment.GetRuntimeDirectory()));
            var sharedDirectory = Directory.GetParent(Directory.GetParent(runtimeDirectory)?.FullName ?? runtimeDirectory)?.FullName;
            if (sharedDirectory == null) return [];
            return ((string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") ?? "")
                .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
                .Where(path =>
                {
                    var fullPath = Path.GetFullPath(path);
                    var relative = Path.GetRelativePath(sharedDirectory, fullPath);
                    return !Path.IsPathRooted(relative) && relative != ".." &&
                        !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
                }).ToArray();
        }
    }
}
