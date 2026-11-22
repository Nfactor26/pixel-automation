#nullable enable
using System.Text.Json;
using Pixel.Automation.Core.Models;

namespace Pixel.Automation.Applications;

/// <summary>Performs revision-checked updates to saved application names and settings.</summary>
public interface IApplicationUpdateService
{
    /// <summary>Returns a detached application model and its committed revision for editing.</summary>
    Task<ApplicationUpdateDraft> GetDraftAsync(string applicationId);

    /// <summary>Returns the current committed revision for an application.</summary>
    Task<string> GetRevisionAsync(string applicationId);

    /// <summary>Validates and saves a detached property-grid draft against its captured revision.</summary>
    Task<ApplicationUpdateResult> SaveDraftAsync(string applicationId, string expectedRevision, ApplicationDescription draft);

    /// <summary>Applies and persists an optional name and settings patch if the expected revision is current.</summary>
    Task<ApplicationUpdateResult> UpdateAsync(string applicationId, string expectedRevision,
        string? applicationName = null, JsonElement? settingsPatch = null);
}
