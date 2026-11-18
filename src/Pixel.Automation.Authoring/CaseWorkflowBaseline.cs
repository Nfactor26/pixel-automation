namespace Pixel.Automation.Authoring;

/// <summary>Versioned, read-only snapshot of the native workflow represented by an applied case specification.</summary>
public sealed record CaseWorkflowBaseline
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; init; } = CurrentSchemaVersion;
    public string ProjectVersion { get; init; } = "";
    public string FixtureId { get; init; } = "";
    public string CaseId { get; init; } = "";
    /// <summary>Uppercase SHA-256 hex digest of the exact applied.md bytes.</summary>
    public string AppliedMarkdownSha256 { get; init; } = "";
    public List<CaseWorkflowBaselineStep> Steps { get; init; } = [];
}

/// <summary>A saved native component owned by one stable case-specification step.</summary>
public sealed record CaseWorkflowBaselineStep
{
    public string SpecStepKey { get; init; } = "";
    /// <summary>Persisted provenance key that originally supplied the stable key-to-component association.</summary>
    public string ProvenanceKey { get; init; } = "";
    /// <summary>Saved StepOrigin.ScenarioStepKey; null means the provenance-key suffix was the stable spec key.</summary>
    public string? ProvenanceScenarioStepKey { get; init; }
    public string NativeComponentId { get; init; } = "";
    /// <summary>Order among this spec step's mapped native components, starting at zero.</summary>
    public int ComponentOrder { get; init; }
    public string OwnerScope { get; init; } = "testExecution";
    public string OwnerFixtureId { get; init; } = "";
    public string OwnerCaseId { get; init; } = "";
    public string NativeComponentType { get; init; } = "";
    public string? ParentComponentId { get; init; }
    public string? ParentSlotName { get; init; }
    public int Order { get; init; }
    /// <summary>Exact serialized native component JSON captured when the workflow was applied.</summary>
    public string NativeContentJson { get; init; } = "";
    /// <summary>Version-relative script dependencies, including scripted argument files.</summary>
    public List<CaseWorkflowBaselineScript> ReferencedScripts { get; init; } = [];
    /// <summary>Generated native wrappers owned by this action, plus the action component itself.</summary>
    public List<CaseWorkflowBaselineComponent> OwnedComponents { get; init; } = [];
    /// <summary>Nearest separately mapped actions nested below this action, with their native slot order.</summary>
    public List<CaseWorkflowBaselineChildAction> MappedChildActions { get; init; } = [];
}

public sealed record CaseWorkflowBaselineChildAction
{
    public string SpecStepKey { get; init; } = "";
    public string ProvenanceKey { get; init; } = "";
    public string NativeComponentId { get; init; } = "";
    public string? ParentSlotName { get; init; }
    public int ExecutionOrder { get; init; }
    public int HierarchyOrder { get; init; }
}

public sealed record CaseWorkflowBaselineComponent
{
    public string NativeComponentId { get; init; } = "";
    public string OwnerProvenanceKey { get; init; } = "";
    public string OwnershipKind { get; init; } = "";
    public string NativeComponentType { get; init; } = "";
    public string? ParentComponentId { get; init; }
    public string? ParentSlotName { get; init; }
    /// <summary>Zero-based position in the serialized native hierarchy traversal.</summary>
    public int HierarchyOrder { get; init; }
    /// <summary>Local ProcessOrder in this component's native parent.</summary>
    public int ProcessOrder { get; init; }
    public string NativeContentJson { get; init; } = "";
    public List<CaseWorkflowBaselineScript> ReferencedScripts { get; init; } = [];
}

public sealed record CaseWorkflowBaselineScript
{
    /// <summary>Component property or scripted argument path that references the file.</summary>
    public string Reference { get; init; } = "";
    /// <summary>Slash-separated path relative to the native project version directory.</summary>
    public string VersionRelativePath { get; init; } = "";
    /// <summary>Uppercase SHA-256 hex digest of the script bytes captured with the baseline.</summary>
    public string Sha256 { get; init; } = "";
}

public enum CaseWorkflowBaselineStatus
{
    Available,
    Missing
}

public sealed record CaseWorkflowBaselineReadback(CaseWorkflowBaseline? Baseline, CaseWorkflowBaselineStatus Status);
