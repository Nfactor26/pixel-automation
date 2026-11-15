using System.Text.Json;
using System.Text.Json.Serialization;

namespace Pixel.Automation.Authoring;

public sealed class QaScenario
{
    public int SchemaVersion { get; set; } = 1;
    public string Key { get; set; } = "";
    public string Title { get; set; } = "";
    public List<string> Applications { get; set; } = [];
    public ScenarioData Data { get; set; } = new();
    public List<string> Preconditions { get; set; } = [];
    public List<ScenarioStep> Steps { get; set; } = [];
    public List<string> Cleanup { get; set; } = [];
}

public sealed class ScenarioData
{
    public string Source { get; set; } = "";
    public List<string> Inputs { get; set; } = [];
}

public sealed class ScenarioStep
{
    public string Key { get; set; } = "";
    public string Instruction { get; set; } = "";
    public string? Application { get; set; }
    public List<ScenarioCheck> Checks { get; set; } = [];
}

public sealed class ScenarioCheck
{
    public string Key { get; set; } = "";
    public string Observable { get; set; } = "";
    public string Comparison { get; set; } = "";
    public JsonElement Expected { get; set; }
    public string? Application { get; set; }
}

public sealed class TargetProfile
{
    public int SchemaVersion { get; set; } = 1;
    public string Key { get; set; } = "";
    public string ScenarioKey { get; set; } = "";
    public string Environment { get; set; } = "";
    public List<ProfileApplication> Applications { get; set; } = [];
    public string SetupScope { get; set; } = "perDataRow";
    public string TeardownScope { get; set; } = "perDataRow";
}

public sealed class ProfileApplication
{
    public string Alias { get; set; } = "";
    public string? WorkspaceAlias { get; set; }
    public string? NativeApplicationId { get; set; }
    public string Plugin { get; set; } = "";
    public JsonElement Launch { get; set; }
    public List<ProfileScreen> Screens { get; set; } = [];
}

public sealed class ProfileScreen
{
    public string Name { get; set; } = "";
    public string? NativeId { get; set; }
}

public sealed record ContractDiagnostic(string Code, string Path, string Message);

public static class ScenarioContracts
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = false,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    public static QaScenario ParseScenario(string json)
    {
        try
        {
            ValidateJsonDocument(json, "SCENARIO_JSON");
            var scenario = JsonSerializer.Deserialize<QaScenario>(json, JsonOptions)
                ?? throw new JsonException("Scenario document is null.");
            var errors = Validate(scenario);
            if (errors.Count > 0) throw new ScenarioContractException(errors);
            return scenario;
        }
        catch (JsonException ex)
        {
            throw new ScenarioContractException([new("SCENARIO_JSON", ex.Path ?? "$", ex.Message)]);
        }
    }

    public static TargetProfile ParseProfile(string json)
    {
        try
        {
            ValidateJsonDocument(json, "PROFILE_JSON");
            var profile = JsonSerializer.Deserialize<TargetProfile>(json, JsonOptions)
                ?? throw new JsonException("Profile document is null.");
            var errors = Validate(profile);
            if (errors.Count > 0) throw new ScenarioContractException(errors);
            return profile;
        }
        catch (JsonException ex)
        {
            throw new ScenarioContractException([new("PROFILE_JSON", ex.Path ?? "$", ex.Message)]);
        }
    }

    public static List<ContractDiagnostic> Validate(QaScenario scenario)
    {
        var errors = new List<ContractDiagnostic>();
        if (scenario is null) return [new("SCENARIO_NULL", "$", "Scenario must be a JSON object.")];
        if (scenario.Applications is null) errors.Add(new("SCENARIO_NULL", "applications", "Applications must be a list."));
        if (scenario.Data is null) errors.Add(new("SCENARIO_NULL", "data", "Data must be an object."));
        if (scenario.Preconditions is null) errors.Add(new("SCENARIO_NULL", "preconditions", "Preconditions must be a list."));
        if (scenario.Steps is null) errors.Add(new("SCENARIO_NULL", "steps", "Steps must be a list."));
        if (scenario.Cleanup is null) errors.Add(new("SCENARIO_NULL", "cleanup", "Cleanup must be a list."));
        if (errors.Count > 0) return errors;
        var applications = scenario.Applications!;
        var data = scenario.Data!;
        var steps = scenario.Steps!;
        void Required(string value, string path) { if (string.IsNullOrWhiteSpace(value)) errors.Add(new("SCENARIO_REQUIRED", path, $"'{path}' is required.")); }
        if (scenario.SchemaVersion != 1) errors.Add(new("SCENARIO_VERSION", "schemaVersion", "Only scenario schemaVersion 1 is supported."));
        Required(scenario.Key, "key"); Required(scenario.Title, "title"); Required(data.Source, "data.source");
        if (applications.Count == 0) errors.Add(new("SCENARIO_APPLICATIONS", "applications", "Declare at least one application alias."));
        for (var i = 0; i < applications.Count; i++)
            if (string.IsNullOrWhiteSpace(applications[i]))
                errors.Add(new("SCENARIO_APPLICATION_ALIAS", $"applications[{i}]", "Application alias must not be null, empty, or whitespace."));
        if (applications.Distinct(StringComparer.Ordinal).Count() != applications.Count)
            errors.Add(new("SCENARIO_DUPLICATE_APPLICATION", "applications", "Application aliases must be unique."));
        if (steps.Count == 0) errors.Add(new("SCENARIO_STEPS", "steps", "At least one business step is required."));
        var keys = new HashSet<string>(StringComparer.Ordinal);
        var hasCheck = false;
        for (var i = 0; i < steps.Count; i++)
        {
            var step = steps[i]; var path = $"steps[{i}]";
            if (step is null) { errors.Add(new("SCENARIO_NULL", path, "Step must be an object.")); continue; }
            if (step.Checks is null) { errors.Add(new("SCENARIO_NULL", path + ".checks", "Checks must be a list.")); continue; }
            Required(step.Key, path + ".key"); Required(step.Instruction, path + ".instruction");
            AddKey(step.Key, path + ".key", keys, errors);
            if (applications.Count > 1 && string.IsNullOrWhiteSpace(step.Application))
                errors.Add(new("SCENARIO_APPLICATION_AMBIGUOUS", path + ".application", "Specify which declared application this step targets."));
            if (step.Application != null && !applications.Contains(step.Application, StringComparer.Ordinal))
                errors.Add(new("SCENARIO_APPLICATION_UNKNOWN", path + ".application", $"Application alias '{step.Application}' is not declared by the scenario."));
            for (var j = 0; j < step.Checks.Count; j++)
            {
                hasCheck = true; var check = step.Checks[j]; var checkPath = $"{path}.checks[{j}]";
                if (check is null) { errors.Add(new("SCENARIO_NULL", checkPath, "Check must be an object.")); continue; }
                Required(check.Key, checkPath + ".key"); Required(check.Observable, checkPath + ".observable"); Required(check.Comparison, checkPath + ".comparison");
                AddKey(check.Key, checkPath + ".key", keys, errors);
                if (!IsKnownComparison(check.Comparison))
                    errors.Add(new("SCENARIO_COMPARISON", checkPath + ".comparison", "Comparison must be equals, contains, visible, present, or count."));
                else if (check.Expected.ValueKind == JsonValueKind.Undefined)
                    errors.Add(new("SCENARIO_EXPECTED_REQUIRED", checkPath + ".expected", "An explicit expected outcome is required."));
                else if (!ValidExpected(check.Comparison, check.Expected))
                    errors.Add(new("SCENARIO_EXPECTED_TYPE", checkPath + ".expected", $"Expected value is not valid for comparison '{check.Comparison}'."));
                if (check.Application != null && !applications.Contains(check.Application, StringComparer.Ordinal))
                    errors.Add(new("SCENARIO_APPLICATION_UNKNOWN", checkPath + ".application", $"Application alias '{check.Application}' is not declared by the scenario."));
            }
        }
        if (!hasCheck) errors.Add(new("SCENARIO_CHECK_REQUIRED", "steps", "At least one observable check with an expected outcome is required."));
        if (data.Inputs is null) errors.Add(new("SCENARIO_NULL", "data.inputs", "Inputs must be a list."));
        else for (var i = 0; i < data.Inputs.Count; i++) Required(data.Inputs[i], $"data.inputs[{i}]");
        return errors;
    }

    public static List<ContractDiagnostic> ValidateCheckDefinitions(IReadOnlyList<ScenarioCheck>? checks, string path)
    {
        var errors = new List<ContractDiagnostic>();
        if (checks is null)
        {
            errors.Add(new("SCENARIO_NULL", path, "Check definitions must be a list."));
            return errors;
        }
        var keys = new HashSet<string>(StringComparer.Ordinal);
        for (var index = 0; index < checks.Count; index++)
        {
            var check = checks[index];
            var checkPath = $"{path}[{index}]";
            if (check is null)
            {
                errors.Add(new("SCENARIO_NULL", checkPath, "Check definition must be an object."));
                continue;
            }
            if (string.IsNullOrWhiteSpace(check.Key)) errors.Add(new("SCENARIO_REQUIRED", checkPath + ".key", "Check key is required."));
            else if (!keys.Add(check.Key)) errors.Add(new("SCENARIO_DUPLICATE_KEY", checkPath + ".key", $"Check key '{check.Key}' is duplicated."));
            if (string.IsNullOrWhiteSpace(check.Observable)) errors.Add(new("SCENARIO_REQUIRED", checkPath + ".observable", "Observable is required."));
            if (!IsKnownComparison(check.Comparison))
                errors.Add(new("SCENARIO_COMPARISON", checkPath + ".comparison", "Comparison must be equals, contains, visible, present, or count."));
            else if (check.Expected.ValueKind == JsonValueKind.Undefined)
                errors.Add(new("SCENARIO_EXPECTED_REQUIRED", checkPath + ".expected", "An explicit expected outcome is required."));
            else if (!ValidExpected(check.Comparison, check.Expected))
                errors.Add(new("SCENARIO_EXPECTED_TYPE", checkPath + ".expected", $"Expected value is not valid for comparison '{check.Comparison}'."));
        }
        return errors;
    }

    public static List<ContractDiagnostic> Validate(TargetProfile profile)
    {
        var errors = new List<ContractDiagnostic>();
        if (profile is null) return [new("PROFILE_NULL", "$", "Profile must be a JSON object.")];
        if (profile.Applications is null) return [new("PROFILE_NULL", "applications", "Applications must be a list.")];
        if (profile.SchemaVersion != 1) errors.Add(new("PROFILE_VERSION", "schemaVersion", "Only profile schemaVersion 1 is supported."));
        if (string.IsNullOrWhiteSpace(profile.Key)) errors.Add(new("PROFILE_REQUIRED", "key", "'key' is required."));
        if (string.IsNullOrWhiteSpace(profile.ScenarioKey)) errors.Add(new("PROFILE_REQUIRED", "scenarioKey", "'scenarioKey' is required."));
        if (string.IsNullOrWhiteSpace(profile.Environment)) errors.Add(new("PROFILE_REQUIRED", "environment", "'environment' is required."));
        if (profile.Applications.Count == 0) errors.Add(new("PROFILE_APPLICATIONS", "applications", "Bind at least one application."));
        for (var i = 0; i < profile.Applications.Count; i++)
        {
            var app = profile.Applications[i];
            if (app is null) { errors.Add(new("PROFILE_NULL", $"applications[{i}]", "Application binding must be an object.")); continue; }
            if (string.IsNullOrWhiteSpace(app.Alias)) errors.Add(new("PROFILE_REQUIRED", $"applications[{i}].alias", "Application alias is required."));
            if (string.IsNullOrWhiteSpace(app.Plugin)) errors.Add(new("PROFILE_REQUIRED", $"applications[{i}].plugin", "Plugin is required."));
            if (string.IsNullOrWhiteSpace(app.WorkspaceAlias) && string.IsNullOrWhiteSpace(app.NativeApplicationId)) errors.Add(new("PROFILE_BINDING_REQUIRED", $"applications[{i}]", "Specify workspaceAlias or nativeApplicationId."));
            if (app.Launch.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Object)) errors.Add(new("PROFILE_LAUNCH", $"applications[{i}].launch", "Launch settings must be an object."));
            if (app.Screens is null) { errors.Add(new("PROFILE_NULL", $"applications[{i}].screens", "Screens must be a list.")); continue; }
            if (app.Screens.Count == 0) errors.Add(new("PROFILE_SCREENS", $"applications[{i}].screens", "Declare at least one screen name."));
            for (var j = 0; j < app.Screens.Count; j++)
                if (app.Screens[j] is null || string.IsNullOrWhiteSpace(app.Screens[j].Name)) errors.Add(new("PROFILE_SCREEN_NAME", $"applications[{i}].screens[{j}].name", "Screen name is required."));
        }
        foreach (var scope in new[] { (profile.SetupScope, "setupScope"), (profile.TeardownScope, "teardownScope") })
            if (scope.Item1 is not ("perDataRow" or "fixture")) errors.Add(new("PROFILE_LIFECYCLE_SCOPE", scope.Item2, "Scope must be 'perDataRow' or 'fixture'."));
        if (profile.Applications.All(a => a is not null) && profile.Applications.Select(a => a.Alias).Distinct(StringComparer.Ordinal).Count() != profile.Applications.Count)
            errors.Add(new("PROFILE_DUPLICATE_APPLICATION", "applications", "Application aliases must be unique."));
        return errors;
    }

    public static List<ContractDiagnostic> ValidateBinding(QaScenario scenario, TargetProfile profile)
    {
        var errors = Validate(scenario).Concat(Validate(profile)).ToList();
        // Typed callers can construct malformed records that JSON parsing would reject. Do not
        // continue semantic binding checks when the structures they enumerate are invalid.
        if (scenario is null || profile is null || scenario.Applications is null || profile.Applications is null ||
            scenario.Applications.Any(a => a is null) || profile.Applications.Any(a => a is null))
            return errors;
        if (scenario.Key != profile.ScenarioKey) errors.Add(new("PROFILE_SCENARIO_MISMATCH", "scenarioKey", $"Profile targets '{profile.ScenarioKey}', scenario key is '{scenario.Key}'."));
        foreach (var alias in scenario.Applications)
            if (!profile.Applications.Any(a => a.Alias == alias)) errors.Add(new("PROFILE_APPLICATION_MISSING", "applications", $"Profile '{profile.Key}' does not bind scenario application '{alias}'."));
        return errors;
    }

    private static void AddKey(string key, string path, HashSet<string> keys, List<ContractDiagnostic> errors)
    {
        if (!string.IsNullOrWhiteSpace(key) && !keys.Add(key)) errors.Add(new("SCENARIO_DUPLICATE_KEY", path, $"Key '{key}' is duplicated in this case."));
    }

    private static bool IsKnownComparison(string comparison) => comparison is "equals" or "contains" or "visible" or "present" or "count";

    private static bool ValidExpected(string comparison, JsonElement expected) => comparison switch
    {
        "equals" or "contains" => expected.ValueKind is JsonValueKind.String or JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False,
        "visible" or "present" => expected.ValueKind is JsonValueKind.True or JsonValueKind.False,
        "count" => expected.ValueKind == JsonValueKind.Number && expected.TryGetInt32(out var count) && count >= 0,
        _ => false
    };

    private static void ValidateJsonDocument(string json, string code)
    {
        using var document = JsonDocument.Parse(json);
        var duplicate = FindDuplicate(document.RootElement, "$", out var path);
        if (duplicate) throw new ScenarioContractException([new(code, path, $"Duplicate JSON property at '{path}'.")]);
        var nullPath = FindExplicitNull(document.RootElement, "$", out path);
        if (nullPath) throw new ScenarioContractException([new(code.Replace("_JSON", "_NULL"), path, $"Null is not allowed at '{path}'.")]);
    }

    private static bool FindDuplicate(JsonElement element, string path, out string duplicatePath)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in element.EnumerateObject())
            {
                var childPath = path + "." + property.Name;
                if (!names.Add(property.Name)) { duplicatePath = childPath; return true; }
                if (FindDuplicate(property.Value, childPath, out duplicatePath)) return true;
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            var i = 0;
            foreach (var item in element.EnumerateArray()) if (FindDuplicate(item, $"{path}[{i++}]", out duplicatePath)) return true;
        }
        duplicatePath = ""; return false;
    }

    private static bool FindExplicitNull(JsonElement element, string path, out string nullPath)
    {
        if (element.ValueKind == JsonValueKind.Null) { nullPath = path; return true; }
        if (element.ValueKind == JsonValueKind.Object)
            foreach (var property in element.EnumerateObject()) if (FindExplicitNull(property.Value, path + "." + property.Name, out nullPath)) return true;
        if (element.ValueKind == JsonValueKind.Array)
        {
            var i = 0;
            foreach (var item in element.EnumerateArray()) if (FindExplicitNull(item, $"{path}[{i++}]", out nullPath)) return true;
        }
        nullPath = ""; return false;
    }
}

public sealed class ScenarioContractException(IReadOnlyList<ContractDiagnostic> diagnostics)
    : Exception(string.Join(Environment.NewLine, diagnostics.Select(d => $"{d.Path}: {d.Message}")))
{
    public IReadOnlyList<ContractDiagnostic> Diagnostics { get; } = diagnostics;
}
