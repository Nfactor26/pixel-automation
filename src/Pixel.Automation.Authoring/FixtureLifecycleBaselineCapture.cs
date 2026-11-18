using System.Security.Cryptography;
using System.Text.Json;

namespace Pixel.Automation.Authoring;

internal static class FixtureLifecycleBaselineCapture
{
    private static readonly (string MarkdownScope, string NativeScope)[] ScopeMap =
    [
        ("setup once", "fixtureSetup"),
        ("setup for each data row", "testSetup"),
        ("teardown for each data row", "testTeardown"),
        ("teardown once", "fixtureTeardown")
    ];

    public static string RelativePath(string version, string fixtureId) =>
        $"{version}/Specifications/Fixtures/{fixtureId}/lifecycle-baseline.json";

    public static void Write(string stagedProject, string version, string fixtureId, string appliedMarkdownRelativePath)
    {
        var appliedPath = Full(appliedMarkdownRelativePath);
        var processPath = Path.Combine(stagedProject, version, "TestCases", fixtureId, fixtureId + ".proc");
        if (!File.Exists(appliedPath) || !File.Exists(processPath))
            throw new AuthoringException("FIXTURE_BASELINE_CAPTURE_INVALID", "Staged applied.md or native fixture process is missing during lifecycle baseline capture.");

        var document = MarkdownDraftReader.ReadEnriched(File.ReadAllText(appliedPath));
        var associations = document.Associations ?? [];
        var components = new Dictionary<string, Component>(StringComparer.Ordinal);
        using (var process = JsonDocument.Parse(File.ReadAllBytes(processPath)))
        {
            var hierarchyOrder = 0;
            Visit(process.RootElement, null, null, 0);

            void Visit(JsonElement node, string? parentId, string? slot, int order)
            {
                if (node.ValueKind != JsonValueKind.Object) return;
                var id = node.TryGetProperty("Id", out var idElement) && idElement.ValueKind == JsonValueKind.String ? idElement.GetString() : null;
                var type = ReadType(node);
                var processOrder = node.TryGetProperty("ProcessOrder", out var po) && po.TryGetInt32(out var value) ? value : order;
                var childSlot = type.Contains("PlaceHolderEntity", StringComparison.Ordinal) &&
                    node.TryGetProperty("Name", out var name) && name.ValueKind == JsonValueKind.String ? name.GetString() : slot;
                if (id != null)
                {
                    components[id] = new(id, node.Clone(), parentId, slot, processOrder, hierarchyOrder++);
                    parentId = id;
                }
                foreach (var property in node.EnumerateObject())
                {
                    if (property.Value.ValueKind == JsonValueKind.Array)
                    {
                        var childOrder = 0;
                        foreach (var child in property.Value.EnumerateArray())
                            Visit(child, parentId, childSlot is not null && property.Name == "Components" ? childSlot : property.Name, childOrder++);
                    }
                    else if (property.Value.ValueKind == JsonValueKind.Object)
                        Visit(property.Value, parentId, childSlot is not null && property.Name == "Components" ? childSlot : property.Name, 0);
                }
            }
        }

        var origins = ProvenanceMetadata.Read(stagedProject, version, components.Keys.ToHashSet(StringComparer.Ordinal));
        var scopes = ScopeMap.Select(mapping =>
        {
            var scopeAssociations = associations.Where(item => item.Scope == mapping.MarkdownScope)
                .OrderBy(item => item.DisplayNumber).ToArray();
            var steps = new List<FixtureLifecycleBaselineStep>();
            foreach (var association in scopeAssociations)
            {
                var mapped = origins.Where(pair =>
                        string.Equals(string.IsNullOrWhiteSpace(pair.Value.ScenarioStepKey) ? pair.Key : pair.Value.ScenarioStepKey,
                            association.Key, StringComparison.Ordinal) && components.ContainsKey(pair.Value.ComponentId))
                    .ToArray();
                if (mapped.Length == 0)
                    throw new AuthoringException("FIXTURE_BASELINE_OWNERSHIP_MISSING",
                        $"Applied lifecycle step '{association.Key}' in scope '{mapping.MarkdownScope}' has no native provenance mapping in fixture '{fixtureId}'.");
                if (mapped.Length != 1)
                    throw new AuthoringException("FIXTURE_BASELINE_OWNERSHIP_INVALID",
                        $"Applied lifecycle step '{association.Key}' in scope '{mapping.MarkdownScope}' maps to {mapped.Length} native components; exactly one owner is required.");
                var (key, origin) = mapped[0];
                if (!string.Equals(origin.Scope, mapping.NativeScope, StringComparison.Ordinal) ||
                    !string.Equals(origin.FixtureId, fixtureId, StringComparison.OrdinalIgnoreCase) || !string.IsNullOrEmpty(origin.CaseId))
                    throw new AuthoringException("FIXTURE_BASELINE_OWNERSHIP_MISMATCH",
                        $"Applied lifecycle step '{association.Key}' in scope '{mapping.MarkdownScope}' is mapped to native scope '{origin.Scope}' and fixture '{origin.FixtureId}', not native scope '{mapping.NativeScope}' in fixture '{fixtureId}'.");
                var component = components[origin.ComponentId];
                steps.Add(new FixtureLifecycleBaselineStep
                {
                    SpecStepKey = association.Key,
                    ProvenanceKey = key,
                    ProvenanceScenarioStepKey = string.IsNullOrWhiteSpace(origin.ScenarioStepKey) ? null : origin.ScenarioStepKey,
                    NativeComponentId = component.Id,
                    NativeComponentType = ReadType(component.Json),
                    ParentComponentId = component.ParentId,
                    ParentSlotName = component.Slot,
                    ComponentOrder = steps.Count,
                    NativeOrder = component.ProcessOrder,
                    NativeContentJson = component.Json.GetRawText()
                });
            }
            return new FixtureLifecycleBaselineScope { Scope = mapping.MarkdownScope, FixtureId = fixtureId, Steps = steps };
        }).ToList();

        var baseline = new FixtureLifecycleBaseline
        {
            ProjectVersion = version,
            FixtureId = fixtureId,
            AppliedMarkdownSha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(appliedPath))),
            Scopes = scopes
        };
        SpecJson.Write(Path.Combine(stagedProject, RelativePath(version, fixtureId).Replace('/', Path.DirectorySeparatorChar)), baseline);

        string Full(string relative) => Path.Combine(stagedProject, relative.Replace('/', Path.DirectorySeparatorChar));
    }

    internal static string? NativeScope(string markdownScope) => ScopeMap.SingleOrDefault(item => item.MarkdownScope == markdownScope).NativeScope;

    internal static string ReadType(JsonElement component)
    {
        foreach (var property in new[] { "$type", "Type", "ComponentType", "TypeName" })
            if (component.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(value.GetString()))
                return value.GetString()!;
        return "native-component";
    }

    private sealed record Component(string Id, JsonElement Json, string? ParentId, string? Slot, int ProcessOrder, int HierarchyOrder);
}
