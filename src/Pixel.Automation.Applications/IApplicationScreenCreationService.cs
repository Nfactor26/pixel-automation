#nullable enable
namespace Pixel.Automation.Applications;

/// <summary>Creates and persists a screen on an installed application.</summary>
public interface IApplicationScreenCreationService
{
    /// <summary>Validates the screen name against the current saved application and creates the screen.</summary>
    Task<ApplicationScreenCreationResult> CreateAsync(string applicationId, string screenName);

    /// <summary>Renames a saved screen after checking the current application for duplicate names.</summary>
    Task<ApplicationScreenRenameResult> RenameAsync(string applicationId, string screenId, string screenName);
}

/// <summary>The persisted identity and name of a newly created application screen.</summary>
public sealed record ApplicationScreenCreationResult(string ApplicationId, string ScreenId, string ScreenName,
    string PersistenceOutcome = "ConfirmedSaved", string? Warning = null);

/// <summary>The persisted identity and new name of a renamed application screen.</summary>
public sealed record ApplicationScreenRenameResult(string ApplicationId, string ScreenId, string ScreenName);

/// <summary>A stable, client-readable failure from an application screen operation.</summary>
public class ApplicationScreenOperationException : Exception
{
    public string Code { get; }
    public string TargetId { get; }
    public string? ScreenId { get; }
    public string? PersistenceOutcome { get; }

    public ApplicationScreenOperationException(string code, string targetId, string message,
        Exception? innerException = null, string? screenId = null, string? persistenceOutcome = null)
        : base(message, innerException)
    {
        Code = code;
        TargetId = targetId;
        ScreenId = screenId;
        PersistenceOutcome = persistenceOutcome;
    }
}

/// <summary>A client-readable failure while creating an application screen.</summary>
public sealed class ApplicationScreenCreationException : ApplicationScreenOperationException
{
    public ApplicationScreenCreationException(string code, string targetId, string message,
        Exception? innerException = null, string? screenId = null, string? persistenceOutcome = null)
        : base(code, targetId, message, innerException, screenId, persistenceOutcome) { }
}
