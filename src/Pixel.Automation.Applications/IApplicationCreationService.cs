#nullable enable
using System.Text.Json;

namespace Pixel.Automation.Applications;

/// <summary>Creates and persists an application using the host's configured repository.</summary>
public interface IApplicationCreationService
{
    /// <summary>Creates an installed application and persists it with one Home screen.</summary>
    Task<ApplicationCreationResult> CreateAsync(string typeKey, string? applicationName, JsonElement? settings = null);
}
