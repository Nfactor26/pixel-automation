
namespace Pixel.Automation.Applications;

/// <summary>Exposes the installed application types available to a host.</summary>
public interface IApplicationTypeRegistry
{
    /// <summary>Application types discovered from the host's installed plugin set.</summary>
    IReadOnlyCollection<ApplicationTypeInfo> Applications { get; }

    /// <summary>Resolves a stable type key or throws when it is not installed.</summary>
    ApplicationTypeInfo Resolve(string typeKey);

    /// <summary>Attempts to resolve a stable type key.</summary>
    bool TryResolve(string typeKey, out ApplicationTypeInfo application);
}
