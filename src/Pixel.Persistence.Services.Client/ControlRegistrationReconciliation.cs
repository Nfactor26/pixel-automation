#nullable enable
namespace Pixel.Persistence.Services.Client;

/// <summary>Whether a failed control registration was committed or can be proven absent.</summary>
public enum ApplicationControlRegistrationOutcome
{
    ConfirmedSaved,
    ConfirmedAbsent,
    Unknown
}

/// <summary>Control registration outcome and whether its local application copy was repaired.</summary>
public sealed record ApplicationControlRegistrationReconciliation(
    ApplicationControlRegistrationOutcome Outcome, bool LocalCopyRepaired, string? Warning = null);
