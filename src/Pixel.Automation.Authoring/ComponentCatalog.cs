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
    public static readonly Assembly[] Assemblies =
    [
        typeof(Component).Assembly, typeof(IfEntity).Assembly, typeof(ClickActorComponent).Assembly,
        typeof(FindControlActorComponent).Assembly,
        typeof(DeleteActorComponent).Assembly, typeof(ExecuteInlineScriptActorComponent).Assembly,
        typeof(Pixel.Automation.UIA.Components.WinApplicationEntity).Assembly,
        typeof(Microsoft.Playwright.ILocator).Assembly
    ];
    private readonly Dictionary<string, Type> components = Assemblies.SelectMany(a => a.GetExportedTypes())
        .Where(t => typeof(Component).IsAssignableFrom(t) && !t.IsAbstract &&
            t.GetConstructor(Type.EmptyTypes) != null && t.GetCustomAttribute<ToolBoxItemAttribute>() != null)
        .Append(typeof(Pixel.Automation.Core.Components.Sequences.SequenceEntity)).Distinct().ToDictionary(t => t.FullName!, StringComparer.Ordinal);

    public Type Resolve(string key) => components.TryGetValue(key, out var type) ? type
        : throw new AuthoringException("UNKNOWN_COMPONENT", $"Component is not in the enabled catalogue: {key}");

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
            properties = depth < 2 && valueType.Namespace == "Microsoft.Playwright" && !valueType.IsEnum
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




