namespace Pixel.Automation.Authoring;

/// <summary>Saved native ownership evidence for all lifecycle scopes of one fixture specification.</summary>
public sealed record FixtureLifecycleBaseline
{
    public const int CurrentSchemaVersion = 1;
    public int SchemaVersion { get; init; } = CurrentSchemaVersion;
    public string ProjectVersion { get; init; } = "";
    public string FixtureId { get; init; } = "";
    /// <summary>Uppercase SHA-256 of the exact applied fixture Markdown bytes.</summary>
    public string AppliedMarkdownSha256 { get; init; } = "";
    public List<FixtureLifecycleBaselineScope> Scopes { get; init; } = [];
}

public sealed record FixtureLifecycleBaselineScope
{
    public string Scope { get; init; } = "";
    public string FixtureId { get; init; } = "";
    public List<FixtureLifecycleBaselineStep> Steps { get; init; } = [];
}

public sealed record FixtureLifecycleBaselineStep
{
    public string SpecStepKey { get; init; } = "";
    /// <summary>Native provenance dictionary key. When ScenarioStepKey is absent, this is the stable specification key.</summary>
    public string ProvenanceKey { get; init; } = "";
    /// <summary>Saved StepOrigin.ScenarioStepKey; null means ProvenanceKey supplies the stable specification key.</summary>
    public string? ProvenanceScenarioStepKey { get; init; }
    public string NativeComponentId { get; init; } = "";
    public string NativeComponentType { get; init; } = "";
    public string? ParentComponentId { get; init; }
    public string? ParentSlotName { get; init; }
    public int ComponentOrder { get; init; }
    public int NativeOrder { get; init; }
    public string NativeContentJson { get; init; } = "";
}

public enum FixtureLifecycleBaselineStatus { Available, Missing }

public sealed record FixtureLifecycleBaselineReadback(FixtureLifecycleBaseline? Baseline,
    FixtureLifecycleBaselineStatus Status);
