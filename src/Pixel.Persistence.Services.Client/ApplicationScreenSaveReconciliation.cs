#nullable enable
namespace Pixel.Persistence.Services.Client;

/// <summary>Result of checking whether an attempted screen add was committed.</summary>
public enum ApplicationScreenSaveOutcome
{
    ConfirmedSaved,
    ConfirmedAbsent,
    Unknown
}

/// <summary>Screen add status plus whether the local application copy was repaired from the authority.</summary>
public sealed record ApplicationScreenSaveReconciliation(
    ApplicationScreenSaveOutcome Outcome, bool LocalCopyRepaired, string? Warning = null);
