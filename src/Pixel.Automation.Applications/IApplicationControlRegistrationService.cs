#nullable enable
using Pixel.Automation.Core.Controls;
using System;
using System.IO;
using System.Threading.Tasks;

namespace Pixel.Automation.Applications;

/// <summary>Registers a native control identity on one of an application's saved screens.</summary>
public interface IApplicationControlRegistrationService
{
    /// <summary>Persists a control and optional prepared image after validating the saved screen membership.</summary>
    Task<ApplicationControlRegistrationResult> RegisterAsync(string applicationId, string screenId,
        ControlDescription control, Stream? preparedImage = null);
}

/// <summary>IDs and revision returned after registering a control.</summary>
public sealed record ApplicationControlRegistrationResult(string ApplicationId, string ControlId,
    string ScreenId, Version Version, string PersistenceOutcome = "ConfirmedSaved", string? Warning = null,
    ControlDescription? SavedControl = null);

/// <summary>A client-readable failure during registration or recovery of a control.</summary>
public sealed class ApplicationControlRegistrationException : Exception
{
    public string Code { get; }
    public string ApplicationId { get; }
    public string ControlId { get; }
    public string ScreenId { get; }
    public string Version { get; }
    public string PersistenceOutcome { get; }

    public ApplicationControlRegistrationException(string code, string applicationId, string controlId,
        string screenId, string version, string persistenceOutcome, string message, Exception? innerException = null)
        : base(message, innerException)
    {
        Code = code;
        ApplicationId = applicationId;
        ControlId = controlId;
        ScreenId = screenId;
        Version = version;
        PersistenceOutcome = persistenceOutcome;
    }
}
