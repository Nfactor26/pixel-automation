using System.Security.Cryptography;
using System.Text.Json;

namespace Pixel.Automation.Authoring;

internal static class CaseWorkflowBaselineCapture
{
    public static void Write(string stagedProject, string version, string fixtureId, string caseId,
        string appliedMarkdownRelativePath, Action<CaseWorkflowBaseline>? beforeWrite = null)
    {
        var appliedPath = Path.Combine(stagedProject, appliedMarkdownRelativePath.Replace('/', Path.DirectorySeparatorChar));
        var processPath = Path.Combine(stagedProject, version, "TestCases", fixtureId, caseId, caseId + ".proc");
        if (!File.Exists(appliedPath) || !File.Exists(processPath))
            throw new AuthoringException("CASE_BASELINE_CAPTURE_INVALID", "Staged applied.md or native case process is missing during baseline capture.");

        using var process = JsonDocument.Parse(File.ReadAllBytes(processPath));
        var components = new Dictionary<string, NativeComponentSnapshot>(StringComparer.Ordinal);
        var hierarchyOrder = 0;
        Visit(process.RootElement, null, null, 0);
        var origins = ProvenanceMetadata.Read(stagedProject, version, components.Keys.ToHashSet(StringComparer.Ordinal));
        var appliedStepKeys = (MarkdownDraftReader.ReadEnriched(File.ReadAllText(appliedPath)).Associations ?? [])
            .Select(association => association.Key).ToHashSet(StringComparer.Ordinal);
        var mappedActions = origins.OrderBy(pair => components.TryGetValue(pair.Value.ComponentId, out var item) ? item.HierarchyOrder : int.MaxValue)
            .ThenBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair =>
            {
                var origin = pair.Value;
                if (!string.Equals(origin.Version, version, StringComparison.Ordinal) ||
                    !string.Equals(origin.Scope, "testExecution", StringComparison.Ordinal) ||
                    !string.Equals(origin.FixtureId, fixtureId, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(origin.CaseId, caseId, StringComparison.OrdinalIgnoreCase) ||
                    !components.TryGetValue(origin.ComponentId, out var component)) return null;
                var key = string.IsNullOrWhiteSpace(origin.ScenarioStepKey) ? pair.Key[(caseId.Length + 1)..] : origin.ScenarioStepKey;
                return appliedStepKeys.Contains(key) ? new MappedAction(pair.Key, origin, key, component) : null;
            }).Where(item => item != null).Cast<MappedAction>().ToArray();
        var mappedByProvenance = mappedActions.ToDictionary(item => item.ProvenanceKey, StringComparer.Ordinal);
        var ownedByProvenance = mappedActions.ToDictionary(item => item.ProvenanceKey,
            item => OwnedComponents(item.Component, item.ProvenanceKey), StringComparer.Ordinal);
        var steps = new List<CaseWorkflowBaselineStep>();
        foreach (var mapped in mappedActions)
        {
            var origin = mapped.Origin;
            var component = mapped.Component;
            var stepKey = mapped.SpecStepKey;
            var componentOrder = steps.Count(step => string.Equals(step.SpecStepKey, stepKey, StringComparison.Ordinal));
            var children = mappedActions.Where(candidate => candidate.ProvenanceKey != mapped.ProvenanceKey &&
                    IsDescendant(candidate.Component, component.Id) &&
                    !mappedActions.Any(between => between.ProvenanceKey != mapped.ProvenanceKey && between.ProvenanceKey != candidate.ProvenanceKey &&
                        IsDescendant(candidate.Component, between.Component.Id) && IsDescendant(between.Component, component.Id)))
                .Select(child => new CaseWorkflowBaselineChildAction
                {
                    SpecStepKey = child.SpecStepKey,
                    ProvenanceKey = child.ProvenanceKey,
                    NativeComponentId = child.Component.Id,
                    ParentSlotName = child.Component.Slot,
                    ExecutionOrder = child.Component.ProcessOrder,
                    HierarchyOrder = child.Component.HierarchyOrder
                }).ToList();
            var separatelyMappedDescendantIds = mappedActions.Where(candidate => candidate.ProvenanceKey != mapped.ProvenanceKey &&
                    IsDescendant(candidate.Component, component.Id))
                .SelectMany(candidate => ownedByProvenance[candidate.ProvenanceKey])
                .Where(owned => IsDescendantId(owned.Id, component.Id))
                .Select(owned => owned.Id).ToHashSet(StringComparer.Ordinal);
            var savedNativeJson = SerializeWithoutMappedChildren(component.Json, separatelyMappedDescendantIds);
            var scripts = FindScripts(savedNativeJson, stagedProject, version);
            var ownedComponents = ownedByProvenance[mapped.ProvenanceKey]
                .Select(owned => SaveOwned(owned, mapped.ProvenanceKey, separatelyMappedDescendantIds)).ToList();
            steps.Add(new CaseWorkflowBaselineStep
            {
                SpecStepKey = stepKey,
                ProvenanceKey = mapped.ProvenanceKey,
                ProvenanceScenarioStepKey = origin.ScenarioStepKey,
                NativeComponentId = origin.ComponentId,
                ComponentOrder = componentOrder,
                OwnerScope = origin.Scope!,
                OwnerFixtureId = origin.FixtureId!,
                OwnerCaseId = origin.CaseId!,
                NativeComponentType = ReadType(component.Json),
                ParentComponentId = component.ParentId,
                ParentSlotName = component.Slot,
                Order = component.ProcessOrder,
                NativeContentJson = savedNativeJson,
                ReferencedScripts = scripts,
                OwnedComponents = ownedComponents,
                MappedChildActions = children
            });
        }
        var baseline = new CaseWorkflowBaseline
        {
            ProjectVersion = version,
            FixtureId = fixtureId,
            CaseId = caseId,
            AppliedMarkdownSha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(appliedPath))),
            Steps = steps
        };
        beforeWrite?.Invoke(baseline);
        SpecJson.Write(Path.Combine(stagedProject, version, "Specifications", "Fixtures", fixtureId, "Cases", caseId,
            "workflow-baseline.json"), baseline);

        List<NativeComponentSnapshot> OwnedComponents(NativeComponentSnapshot action, string provenanceKey)
        {
            var owned = new List<NativeComponentSnapshot> { action };
            var parentId = action.ParentId;
            while (parentId != null && components.TryGetValue(parentId, out var parent))
            {
                if (mappedByProvenance.Values.Any(mapped => string.Equals(mapped.Component.Id, parent.Id, StringComparison.Ordinal)))
                    break; // The nearest separately mapped action owns its own wrappers.
                var type = ReadType(parent.Json);
                if (type.Contains("SequenceEntity", StringComparison.Ordinal) || type.Contains("TestCase", StringComparison.Ordinal))
                    break; // These parents can contain unrelated actions and are intentionally shared.
                if (IsControlWrapper(parent.Json) || type.Contains("GroupEntity", StringComparison.Ordinal)) owned.Add(parent);
                parentId = parent.ParentId;
            }
            return owned.DistinctBy(component => component.Id).OrderBy(component => component.HierarchyOrder).ToList();
        }

        CaseWorkflowBaselineComponent SaveOwned(NativeComponentSnapshot component, string provenanceKey,
            IReadOnlySet<string> separatelyMappedDescendantIds)
        {
            var ownershipKind = component.Id == mappedByProvenance[provenanceKey].Component.Id ? "action" :
                IsControlWrapper(component.Json) ? "control-wrapper" : "builder-wrapper";
            return new CaseWorkflowBaselineComponent
            {
                NativeComponentId = component.Id,
                OwnerProvenanceKey = provenanceKey,
                OwnershipKind = ownershipKind,
                NativeComponentType = ReadType(component.Json),
                ParentComponentId = component.ParentId,
                ParentSlotName = component.Slot,
                HierarchyOrder = component.HierarchyOrder,
                ProcessOrder = component.ProcessOrder,
                NativeContentJson = SerializeWithoutMappedChildren(component.Json, separatelyMappedDescendantIds),
                ReferencedScripts = FindScripts(SerializeWithoutMappedChildren(component.Json, separatelyMappedDescendantIds), stagedProject, version)
            };
        }

        bool IsDescendant(NativeComponentSnapshot candidate, string ancestorId) => IsDescendantId(candidate.Id, ancestorId);

        bool IsDescendantId(string candidateId, string ancestorId)
        {
            var current = components.GetValueOrDefault(candidateId);
            while (current?.ParentId is { } parentId)
            {
                if (string.Equals(parentId, ancestorId, StringComparison.Ordinal)) return true;
                current = components.GetValueOrDefault(parentId);
            }
            return false;
        }

        void Visit(JsonElement node, string? parentId, string? slot, int order)
        {
            if (node.ValueKind == JsonValueKind.Object)
            {
                var currentId = node.TryGetProperty("Id", out var idValue) && idValue.ValueKind == JsonValueKind.String
                    ? idValue.GetString() : null;
                var nativeOrder = node.TryGetProperty("ProcessOrder", out var orderValue) && orderValue.TryGetInt32(out var processOrder)
                    ? processOrder : order;
                var childSlot = ReadType(node).Contains("PlaceHolderEntity", StringComparison.Ordinal) &&
                    node.TryGetProperty("Name", out var placeholderName) && placeholderName.ValueKind == JsonValueKind.String
                    ? placeholderName.GetString() : slot;
                if (currentId != null)
                {
                    components[currentId] = new(currentId, node, parentId, slot, nativeOrder, hierarchyOrder++);
                    parentId = currentId;
                }
                foreach (var property in node.EnumerateObject())
                {
                    if (property.Value.ValueKind == JsonValueKind.Array)
                    {
                        var index = 0;
                        foreach (var item in property.Value.EnumerateArray()) Visit(item, currentId ?? parentId,
                            childSlot is not null && property.Name == "Components" ? childSlot : property.Name, index++);
                    }
                    else if (property.Value.ValueKind == JsonValueKind.Object)
                        Visit(property.Value, currentId ?? parentId, childSlot is not null && property.Name == "Components" ? childSlot : property.Name, 0);
                }
            }
        }
    }

    private sealed record NativeComponentSnapshot(string Id, JsonElement Json, string? ParentId, string? Slot,
        int ProcessOrder, int HierarchyOrder);
    private sealed record MappedAction(string ProvenanceKey, StepOrigin Origin, string SpecStepKey, NativeComponentSnapshot Component);

    private static bool IsControlWrapper(JsonElement component) =>
        ReadType(component).Contains("ControlEntity", StringComparison.Ordinal) ||
        component.TryGetProperty("ApplicationId", out _) && component.TryGetProperty("ControlId", out _);

    private static string SerializeWithoutMappedChildren(JsonElement component, IReadOnlySet<string> mappedChildIds)
    {
        var root = System.Text.Json.Nodes.JsonNode.Parse(component.GetRawText())!;
        System.Text.Json.Nodes.JsonNode? Strip(System.Text.Json.Nodes.JsonNode? node, bool isRoot)
        {
            if (node is System.Text.Json.Nodes.JsonObject obj)
            {
                if (!isRoot && obj.TryGetPropertyValue("Id", out var idNode) && idNode is System.Text.Json.Nodes.JsonValue idValue &&
                    idValue.TryGetValue<string>(out var id) && mappedChildIds.Contains(id)) return null;
                foreach (var name in obj.Select(property => property.Key).ToArray())
                    if (Strip(obj[name], false) is null) obj[name] = null;
            }
            else if (node is System.Text.Json.Nodes.JsonArray array)
                for (var i = 0; i < array.Count; i++)
                    if (Strip(array[i], false) is null) array[i] = null;
            return node;
        }
        return Strip(root, true)!.ToJsonString(SpecJson.Options);
    }

    private static List<CaseWorkflowBaselineScript> FindScripts(string componentJson, string stagedProject, string version)
    {
        using var component = JsonDocument.Parse(componentJson);
        return FindScripts(component.RootElement, stagedProject, version);
    }

    private static List<CaseWorkflowBaselineScript> FindScripts(JsonElement component, string stagedProject, string version)
    {
        var scripts = new List<CaseWorkflowBaselineScript>();
        Visit(component, "");
        return scripts;

        void Visit(JsonElement node, string prefix)
        {
            if (node.ValueKind == JsonValueKind.Object)
            foreach (var property in node.EnumerateObject())
            {
                var path = prefix.Length == 0 ? property.Name : prefix + "." + property.Name;
                if (property.Name.Equals("ScriptFile", StringComparison.OrdinalIgnoreCase) &&
                    property.Value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(property.Value.GetString()))
                {
                    var relative = property.Value.GetString()!.Replace('\\', '/');
                    if (Path.IsPathRooted(relative) || relative.Contains(':') || relative.Split('/').Any(segment => segment is "" or "." or ".."))
                        throw new AuthoringException("CASE_BASELINE_SCRIPT_INVALID", $"Referenced script path '{relative}' is not a safe version-relative path.");
                    var fullPath = Path.GetFullPath(Path.Combine(stagedProject, version, relative.Replace('/', Path.DirectorySeparatorChar)));
                    var versionRoot = Path.GetFullPath(Path.Combine(stagedProject, version)) + Path.DirectorySeparatorChar;
                    if (!fullPath.StartsWith(versionRoot, StringComparison.OrdinalIgnoreCase) || !File.Exists(fullPath))
                        throw new AuthoringException("CASE_BASELINE_SCRIPT_MISSING", $"Referenced script '{relative}' is missing from staged version '{version}'.");
                    ApplicationAuthoringService.ValidateNoLinks(fullPath);
                    scripts.Add(new CaseWorkflowBaselineScript
                    {
                        Reference = path,
                        VersionRelativePath = relative,
                        Sha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(fullPath)))
                    });
                }
                if (property.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Array) Visit(property.Value, path);
            }
            else if (node.ValueKind == JsonValueKind.Array)
            {
                var index = 0;
                foreach (var item in node.EnumerateArray()) Visit(item, $"{prefix}[{index++}]");
            }
        }
    }

    private static string ReadType(JsonElement component)
    {
        foreach (var property in new[] { "$type", "Type", "ComponentType", "TypeName" })
            if (component.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(value.GetString()))
                return value.GetString()!;
        return "native-component";
    }
}
