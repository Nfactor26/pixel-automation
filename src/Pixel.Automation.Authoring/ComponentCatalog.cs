using System.Reflection;
using DescriptionAttribute = System.ComponentModel.DescriptionAttribute;
using System.Runtime.Serialization;
using Pixel.Automation.Core;
using Pixel.Automation.Core.Arguments;
using Pixel.Automation.Core.Attributes;
using Pixel.Automation.Core.Enums;
using Pixel.Automation.Core.Components.Decisions;
using Pixel.Automation.Core.Components.Controls;
using Pixel.Automation.Web.Playwright.Components;
using Pixel.Automation.IO.Components;
using Pixel.Automation.Scripting.Components;

namespace Pixel.Automation.Authoring;

public sealed class ComponentCatalog
{
    private static readonly Assembly[] BuiltInAssemblies =
    [
        typeof(Component).Assembly, typeof(IfEntity).Assembly, typeof(ClickActorComponent).Assembly,
        typeof(FindControlActorComponent).Assembly,
        typeof(DeleteActorComponent).Assembly, typeof(ExecuteInlineScriptActorComponent).Assembly,
        typeof(Pixel.Automation.UIA.Components.WinApplicationEntity).Assembly,
        typeof(Microsoft.Playwright.ILocator).Assembly
    ];
    private static readonly object PluginLoadGate = new();
    private static ComponentPluginLoadResult? installationPlugins;
    private static readonly HashSet<string> DynamicPluginNames = ComponentPluginLoader.SupportedPlugins.ToHashSet(StringComparer.OrdinalIgnoreCase);
    private static readonly Assembly[] CoreAssemblies = BuiltInAssemblies
        .Where(assembly => !DynamicPluginNames.Contains(assembly.GetName().Name ?? "")).ToArray();

    /// <summary>Assembly set shared by component discovery and workflow/script compilation.</summary>
    public static Assembly[] Assemblies = CoreAssemblies;

    /// <summary>Use plugins from the selected Designer installation for this process.</summary>
    public static ComponentPluginLoadResult LoadInstallationPlugins(string pixelHome)
    {
        var fullHome = Path.TrimEndingDirectorySeparator(Path.GetFullPath(pixelHome));
        lock (PluginLoadGate)
        {
            if (installationPlugins != null && string.Equals(installationPlugins.PixelHome, fullHome, StringComparison.OrdinalIgnoreCase))
                return installationPlugins;
            installationPlugins = ComponentPluginLoader.Load(fullHome);
            Assemblies = CoreAssemblies.Concat(installationPlugins.Assemblies).Distinct().ToArray();
            return installationPlugins;
        }
    }

    internal static Assembly ResolveNativeAssembly(AssemblyName requested)
    {
        var name = requested.Name ?? "";
        lock (PluginLoadGate)
        {
            if (!DynamicPluginNames.Contains(name)) return Assembly.Load(requested);
            var installed = installationPlugins?.Assemblies.FirstOrDefault(assembly =>
                string.Equals(assembly.GetName().Name, name, StringComparison.OrdinalIgnoreCase));
            if (installed != null) return installed;
            var failure = installationPlugins?.Diagnostics.FirstOrDefault(item =>
                string.Equals(item.Plugin, name, StringComparison.OrdinalIgnoreCase));
            throw new FileNotFoundException(failure?.Message ??
                $"Plugin assembly '{name}' is unavailable. Select a PixelHome with a compatible installation of this optional plugin.", failure?.Path);
        }
    }

    internal static Assembly InstallationPluginAssembly(string pluginName)
    {
        lock (PluginLoadGate)
        {
            var assembly = installationPlugins?.Assemblies.FirstOrDefault(item =>
                string.Equals(item.GetName().Name, pluginName, StringComparison.OrdinalIgnoreCase));
            if (assembly != null) return assembly;
            var diagnostic = installationPlugins?.Diagnostics.FirstOrDefault(item =>
                string.Equals(item.Plugin, pluginName, StringComparison.OrdinalIgnoreCase));
            if (diagnostic != null)
                throw new AuthoringException("COMPONENT_PLUGIN_UNAVAILABLE",
                    $"Workflow requires plugin '{pluginName}'. {diagnostic.Message} Select an installation that provides this plugin before authoring.");
            throw new AuthoringException("COMPONENT_PLUGIN_INSTALLATION_REQUIRED",
                $"Plugin '{pluginName}' is not loaded from the selected PixelHome. Select a compatible installation before authoring.");
        }
    }

    private readonly Dictionary<string, Type> components;

    public ComponentCatalog() : this(Assemblies) { }

    internal ComponentCatalog(IEnumerable<Assembly> assemblies)
    {
        components = assemblies.SelectMany(assembly => assembly.GetExportedTypes())
            .Where(type => typeof(Component).IsAssignableFrom(type) && !type.IsAbstract &&
                type.GetConstructor(Type.EmptyTypes) != null && type.GetCustomAttribute<ToolBoxItemAttribute>() != null)
            .Append(typeof(Pixel.Automation.Core.Components.Sequences.SequenceEntity)).Distinct()
            .ToDictionary(type => type.FullName!, StringComparer.Ordinal);
    }

    public Type Resolve(string key)
    {
        if (components.TryGetValue(key, out var type)) return type;
        var plugin = ComponentPluginLoader.SupportedPlugins.FirstOrDefault(name =>
            key.StartsWith(name + ".", StringComparison.OrdinalIgnoreCase));
        if (plugin != null)
        {
            var diagnostic = installationPlugins?.Diagnostics.FirstOrDefault(item =>
                string.Equals(item.Plugin, plugin, StringComparison.OrdinalIgnoreCase));
            if (diagnostic != null)
                throw new AuthoringException("COMPONENT_PLUGIN_UNAVAILABLE",
                    $"Workflow component '{key}' requires plugin '{plugin}'. {diagnostic.Message} Select an installation that provides this plugin before authoring.");
            if (installationPlugins == null)
                throw new AuthoringException("COMPONENT_PLUGIN_INSTALLATION_REQUIRED",
                    $"Workflow component '{key}' requires optional plugin '{plugin}'. Run catalog for the selected Designer installation and pass its context (or provide --pixel-home to compile-plan).");
        }
        throw new AuthoringException("UNKNOWN_COMPONENT", $"Component is not in the enabled catalogue: {key}");
    }

    public static IEnumerable<PropertyInfo> Properties(Type type) => type.GetProperties()
        .Where(p => p.CanWrite && p.GetCustomAttribute<DataMemberAttribute>() != null);

    public object Describe() => new
    {
        schemaVersion = 1,
        playwrightVersion = typeof(Microsoft.Playwright.ILocator).Assembly.GetName().Version?.ToString(),
        controlEntity = DescribeControlEntity(),
        components = components.Values.OrderBy(t => t.FullName).Select(t =>
        {
            var instance = (Component)Activator.CreateInstance(t)!;
            var toolbox = t.GetCustomAttribute<ToolBoxItemAttribute>()!;
            return new
            {
                key = t.FullName, name = toolbox?.Name ?? "Application sequence", description = toolbox?.Description ?? "Named application scope containing multiple steps; split by application or readable workflow section.",
                category = toolbox?.Category ?? "Sequences", tags = toolbox?.Tags,
                authoringSupport = t.GetCustomAttribute<BuilderAttribute>() != null ? "group-builder"
                    : t.Name == "ForLoopEntity" ? "unsupported-for-loop" : "candidate-requires-validation",
                hasBuilder = t.GetCustomAttribute<BuilderAttribute>() != null,
                properties = Properties(t).Where(p => p.Name is not ("Id" or "Tag" or "ProcessOrder"))
                    .Select(p =>
                    {
                        var argument = p.GetValue(instance) as Argument;
                        return new
                        {
                            name = p.Name, type = p.PropertyType.FullName,
                            isRequired = p.GetCustomAttribute<DataMemberAttribute>()?.IsRequired == true,
                            argumentType = argument?.GetArgumentType().ToString(),
                            canChangeType = argument?.CanChangeType,
                            allowedModes = argument?.AllowedModes.ToString(),
                            allowedTypes = p.GetCustomAttribute<AllowedTypesAttribute>()?.Types.Select(x => x.ToString()),
                            description = p.GetCustomAttribute<DescriptionAttribute>()?.Description,
                            valueSchema = DescribeValue(argument?.GetArgumentType() ?? p.PropertyType),
                            template = argument == null ? null : Template(argument)
                        };
                    }).ToArray()
            };
        }).ToArray()
    };

    private static object DescribeControlEntity()
    {
        var type = typeof(WebControlEntity);
        var instance = new WebControlEntity();
        instance.LookupMode = LookupMode.FindAll;
        instance.FilterMode = FilterMode.Custom;
        _ = instance.FilterMode; // Materialize the lazy Filter argument so its type and script template reach the model.
        return new
        {
            key = type.FullName,
            description = "Captured control resource with lookup configuration. Nested controls resolve relative to their parent control.",
            properties = Properties(type).Where(p => p.Name is not ("Id" or "Tag" or "ProcessOrder" or "ApplicationId" or "ControlId"))
                .Select(p =>
                {
                    var argument = p.GetValue(instance) as Argument;
                    return new
                    {
                        name = p.Name,
                        type = p.PropertyType.FullName,
                        isRequired = p.GetCustomAttribute<DataMemberAttribute>()?.IsRequired == true,
                        argumentType = argument?.GetArgumentType().ToString(),
                        canChangeType = argument?.CanChangeType,
                        allowedModes = argument?.AllowedModes.ToString(),
                        allowedTypes = p.GetCustomAttribute<AllowedTypesAttribute>()?.Types.Select(x => x.ToString()),
                        description = p.GetCustomAttribute<DescriptionAttribute>()?.Description,
                        valueSchema = DescribeValue(argument?.GetArgumentType() ?? p.PropertyType),
                        template = argument == null ? null : Template(argument)
                    };
                }).ToArray()
        };
    }

    private static object DescribeValue(Type type, int depth = 0)
    {
        var underlying = Nullable.GetUnderlyingType(type);
        var valueType = underlying ?? type;
        return new
        {
            type = valueType.FullName ?? valueType.ToString(),
            nullable = underlying != null || !type.IsValueType,
            enumValues = valueType.IsEnum ? Enum.GetNames(valueType) : null,
            properties = depth < 2 && !valueType.IsEnum && (valueType.Namespace == "Microsoft.Playwright" ||
                valueType == typeof(Pixel.Automation.Core.Devices.Dimension) ||
                valueType == typeof(Pixel.Automation.Core.Devices.ScreenCoordinate))
                ? valueType.GetProperties().Where(p => p.CanWrite && p.GetIndexParameters().Length == 0)
                    .ToDictionary(p => p.Name, p => DescribeValue(p.PropertyType, depth + 1)) : null
        };
    }

    private static string? Template(Argument argument)
    {
        try { return argument.GenerateInitialScript(); }
        catch (Exception) { return null; } // Discovery is not a promise of supported template construction.
    }
}




