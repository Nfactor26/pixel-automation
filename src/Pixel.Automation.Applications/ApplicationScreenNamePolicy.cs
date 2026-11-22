#nullable enable
using System.Text.RegularExpressions;

namespace Pixel.Automation.Applications;

/// <summary>Shared naming rules for screen creation in Designer and repository operations.</summary>
public static class ApplicationScreenNamePolicy
{
    private static readonly Regex ValidNamePattern = new("\\A[A-Za-z]{3,}\\z", RegexOptions.CultureInvariant);

    /// <summary>Returns the validation error for a name, or null when it is valid and available.</summary>
    public static ScreenNameValidationError? Validate(string? screenName, IEnumerable<string> existingNames)
    {
        ArgumentNullException.ThrowIfNull(existingNames);

        if (string.IsNullOrWhiteSpace(screenName))
            return new ScreenNameValidationError("InvalidScreenName", "Screen name is required.");
        if (!ValidNamePattern.IsMatch(screenName))
            return new ScreenNameValidationError("InvalidScreenName", "Name must contain only alphabets and be at least 3 characters long.");
        if (existingNames.Any(existingName => string.Equals(existingName, screenName, StringComparison.OrdinalIgnoreCase)))
            return new ScreenNameValidationError("DuplicateScreenName", $"Screen already exists with name '{screenName}'.");

        return null;
    }
}

/// <summary>A screen name validation failure shared by UI and repository operations.</summary>
public sealed record ScreenNameValidationError(string Code, string Message);
