using Pixel.Automation.Core.Attributes;
using Pixel.Automation.Core.Interfaces;
using System.ComponentModel;
using System.Runtime.InteropServices;

namespace Pixel.Automation.Applications;

/// <summary>Metadata for an installed application type that can be created by the Designer.</summary>
public sealed record ApplicationTypeInfo(string TypeKey, Type ApplicationType, string DisplayName,
    string Description, IReadOnlyList<string> SupportedPlatforms);

/// <summary>Discovers creatable installed application types for the Designer.</summary>
public sealed class ApplicationTypeRegistry : IApplicationTypeRegistry
{
    private readonly IReadOnlyDictionary<string, ApplicationTypeInfo> byKey;

    public ApplicationTypeRegistry(ITypeProvider typeProvider)
    {
        ArgumentNullException.ThrowIfNull(typeProvider);
        byKey = typeProvider.GetKnownTypes()
            .Where(IsCreatableApplication)
            .Select(CreateTypeInfo)
            .GroupBy(application => application.TypeKey, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
    }

    public IReadOnlyCollection<ApplicationTypeInfo> Applications => byKey.Values.ToArray();

    public bool TryResolve(string typeKey, out ApplicationTypeInfo application) => byKey.TryGetValue(typeKey, out application!);

    public ApplicationTypeInfo Resolve(string typeKey) => TryResolve(typeKey, out var application)
        ? application
        : throw new KeyNotFoundException($"Unknown application type key '{typeKey}'.");

    public static string GetTypeKey(Type type) => $"{type.Assembly.GetName().Name}:{type.FullName}";

    // Match AddApplication, which creates application types through Activator.CreateInstance(Type).
    private static bool IsCreatableApplication(Type type) =>
        !type.IsAbstract && !type.IsInterface && typeof(IApplication).IsAssignableFrom(type)
        && type.GetConstructor(Type.EmptyTypes) != null;

    private static ApplicationTypeInfo CreateTypeInfo(Type type)
    {
        var displayName = TypeDescriptor.GetAttributes(type).OfType<DisplayNameAttribute>().FirstOrDefault()?.DisplayName ?? type.Name;
        var description = TypeDescriptor.GetAttributes(type).OfType<DescriptionAttribute>().FirstOrDefault()?.Description ?? type.Name;
        var platforms = TypeDescriptor.GetAttributes(type).OfType<SupportedPlatformsAttribute>().FirstOrDefault()?.Platforms
            ?? new List<string> { OSPlatform.Windows.ToString(), OSPlatform.Linux.ToString(), OSPlatform.OSX.ToString() };

        return new ApplicationTypeInfo(GetTypeKey(type), type, displayName, description, platforms.ToArray());
    }
}
