using System.Security.Cryptography;
using System.Text.Json;
using Pixel.Automation.Core.Models;
using NativeSerializer = Pixel.Automation.Authoring.InstallationAwareNativeSerializer;

namespace Pixel.Automation.Authoring;

public sealed record ControlCaptureEvidence(string ApplicationId, string ControlId, string Version,
    string Disposition, string? ScreenId, string CaptureSha256);

internal sealed record ControlCaptureResolution(AutomationSpec Specification, AuthoringContext Context,
    IReadOnlyList<ControlCaptureEvidence> Evidence);

/// <summary>Resolves control identity first, then applies the project's native version pin or numeric latest policy.</summary>
internal static class ControlCaptureBindingResolver
{
    public static void RecheckApprovedEvidence(string project, string version, AutomationSpec originalWorkflow,
        AuthoringContext originalContext, IReadOnlyList<ControlCaptureEvidence>? approved, string operation)
    {
        // Resolve the caller's original proposal again. In particular, an identity-only binding
        // must select the current highest version instead of retaining the version chosen earlier.
        var current = Resolve(project, version, originalWorkflow, originalContext);
        RequireSameApprovalEvidence(approved, current.Evidence, operation);
    }

    public static void RequireSameApprovalEvidence(IReadOnlyList<ControlCaptureEvidence>? approved,
        IReadOnlyList<ControlCaptureEvidence>? current, string operation)
    {
        if (current is { Count: > 0 } && approved is null)
            throw new AuthoringException("CONTROL_CAPTURE_EVIDENCE_REQUIRED", $"The {operation} approval predates selected-capture evidence. Create a fresh plan before applying.");
        if (!SameEvidence(approved, current))
            throw new AuthoringException("CONTROL_CAPTURE_CHANGED", $"A selected capture for the {operation} changed, disappeared, was deleted, moved screens, or is no longer the selected unpinned version. Create a fresh plan.");
    }

    public static bool SameEvidence(IReadOnlyList<ControlCaptureEvidence>? left,
        IReadOnlyList<ControlCaptureEvidence>? right) => (left ?? []).Count == (right ?? []).Count &&
        (left ?? []).OrderBy(item => item.ApplicationId, StringComparer.OrdinalIgnoreCase)
            .ThenBy(item => item.ControlId, StringComparer.OrdinalIgnoreCase)
            .SequenceEqual((right ?? []).OrderBy(item => item.ApplicationId, StringComparer.OrdinalIgnoreCase)
                .ThenBy(item => item.ControlId, StringComparer.OrdinalIgnoreCase));

    public static ControlCaptureResolution Resolve(string project, string version, AutomationSpec input, AuthoringContext source)
    {
        var spec = JsonSerializer.Deserialize<AutomationSpec>(SpecJson.Serialize(input), SpecJson.Options)
            ?? throw new AuthoringException("CONTROL_BINDING_INPUT_INVALID", "Could not copy the workflow proposal for control resolution.");
        var serializer = new NativeSerializer();
        var referencesPath = Path.Combine(Path.GetFullPath(project), version, "References.ref");
        if (!File.Exists(referencesPath)) throw new AuthoringException("PROJECT_REFERENCES_MISSING", $"Selected project version has no References.ref: {referencesPath}");
        var references = serializer.Deserialize<ProjectReferences>(referencesPath);
        var pins = new Dictionary<(string App, string Control), string>();
        foreach (var group in references.ControlReferences.Where(item => item.Version != null)
                     .GroupBy(item => (item.ApplicationId.ToUpperInvariant(), item.ControlId.ToUpperInvariant())))
        {
            var versions = group.Select(item => item.Version!.ToString()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (versions.Length != 1)
                throw new AuthoringException("CONTROL_PIN_AMBIGUOUS", $"Project References.ref has conflicting pins for application '{group.Key.Item1}', control '{group.Key.Item2}'.");
            pins[group.Key] = versions[0];
        }

        var evidence = new Dictionary<(string App, string Control), ControlCaptureEvidence>();
        var selectedControls = new Dictionary<(string App, string Control), ControlResource>();
        foreach (var step in Flatten(spec))
        {
            if (step.Control != null)
                step.Control = ResolveOne(step.Control, step.ControlVersion, step.Key, source, spec, pins, evidence, selectedControls);
            foreach (var control in step.ControlPath)
                control.Resource = ResolveOne(control.Resource, control.Version, step.Key, source, spec, pins, evidence, selectedControls);
        }

        var appAliases = spec.Applications.Concat(Flatten(spec).Where(step => step.Application != null).Select(step => step.Application!))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var selectedScreens = evidence.Values.GroupBy(item => item.ApplicationId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.Select(item => item.ScreenId)
                .Where(id => id != null).ToHashSet(StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase);
        var requestedApps = appAliases.Select(source.Application).Concat(selectedControls.Keys.Select(identity =>
                source.Applications.SingleOrDefault(app => app.Id.Equals(identity.App, StringComparison.OrdinalIgnoreCase))
                    ?? throw new AuthoringException("APPLICATION_NOT_FOUND", $"Native application '{identity.App}' for a control binding is not present in the catalog context.")))
            .DistinctBy(item => item.Id, StringComparer.OrdinalIgnoreCase);
        var applications = requestedApps
            .Select(application => application with
            {
                // Keep unrelated controls/screens out of the approval digest. Selected screen membership is
                // bound separately by ControlCaptureEvidence.
                Screens = application.Screens.Where(screen => selectedScreens.TryGetValue(application.Id, out var ids)
                    && ids.Contains(screen.Id)).ToList()
            }).ToList();
        var context = new AuthoringContext
        {
            PixelHome = source.PixelHome,
            ApplicationsDirectory = source.ApplicationsDirectory,
            Applications = applications,
            Controls = selectedControls.Values.OrderBy(item => item.ApplicationId, StringComparer.OrdinalIgnoreCase)
                .ThenBy(item => item.Id, StringComparer.OrdinalIgnoreCase).ToList()
        };
        context.ValidateWorkspaceBoundary();
        return new(spec, context, evidence.Values.OrderBy(item => item.ApplicationId, StringComparer.OrdinalIgnoreCase)
            .ThenBy(item => item.ControlId, StringComparer.OrdinalIgnoreCase).ToArray());
    }

    private static string ResolveOne(string alias, string? explicitVersion, string stepKey, AuthoringContext source,
        AutomationSpec spec, IReadOnlyDictionary<(string App, string Control), string> pins,
        IDictionary<(string App, string Control), ControlCaptureEvidence> evidence,
        IDictionary<(string App, string Control), ControlResource> selected)
    {
        var identityMatches = source.Controls.Where(item => item.Alias.Equals(alias, StringComparison.OrdinalIgnoreCase)).ToArray();
        ControlResource requested;
        string? aliasVersion;
        if (identityMatches.Length == 1)
        {
            requested = identityMatches[0];
            aliasVersion = requested.Version;
        }
        else if (identityMatches.Length == 0 && TryParseNativeBinding(alias, out var nativeApp, out var nativeControl, out aliasVersion))
        {
            var byIdentity = source.Controls.Where(item => item.ApplicationId.Equals(nativeApp, StringComparison.OrdinalIgnoreCase) &&
                item.Id.Equals(nativeControl, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (byIdentity.Length == 0)
                throw new AuthoringException("CONTROL_IDENTITY_NOT_FOUND", $"Native control binding '{alias}' at step '{stepKey}' is not present in the selected catalog. Refresh or correct the app/control IDs.", stepKey);
            requested = byIdentity[0];
        }
        else
            throw new AuthoringException("CONTROL_IDENTITY_AMBIGUOUS", $"Control binding '{alias}' at step '{stepKey}' resolves to {identityMatches.Length} captured native identities. Clarify the native application ID and control ID.", stepKey);
        if (explicitVersion != null && aliasVersion != null && !explicitVersion.Equals(aliasVersion, StringComparison.OrdinalIgnoreCase))
            throw new AuthoringException("CONTROL_VERSION_CONFLICT", $"Workflow step '{stepKey}' names version '{aliasVersion}' in its control binding and version '{explicitVersion}' in its explicit version field. Correct the workflow proposal.", stepKey);
        explicitVersion ??= aliasVersion;
        var identity = (requested.ApplicationId.ToUpperInvariant(), requested.Id.ToUpperInvariant());
        pins.TryGetValue(identity, out var pinnedVersion);
        var available = ReadLiveCaptures(source, requested.ApplicationId, requested.Id, pinnedVersion);
        var desired = pinnedVersion ?? available.Select(item => item.Resource.Version).OrderByDescending(NumericVersion).FirstOrDefault();
        if (desired == null)
            throw new AuthoringException("CONTROL_CAPTURE_NOT_FOUND", $"No live captures exist for application '{requested.ApplicationId}', control '{requested.Id}'.", stepKey);
        if (explicitVersion != null && !string.Equals(explicitVersion, desired, StringComparison.OrdinalIgnoreCase))
            throw new AuthoringException("CONTROL_VERSION_CONFLICT", $"Workflow step '{stepKey}' explicitly requests version '{explicitVersion}' for application '{requested.ApplicationId}', control '{requested.Id}', but the selected project policy requires '{desired}'. Correct the workflow proposal.", stepKey);
        var capture = available.SingleOrDefault(item => item.Resource.Version.Equals(desired, StringComparison.OrdinalIgnoreCase));
        if (capture == null)
            throw new AuthoringException("CONTROL_PINNED_CAPTURE_UNAVAILABLE", $"Application '{requested.ApplicationId}', control '{requested.Id}' is pinned to version '{desired}', but that capture is missing or deleted. Restore the pinned capture or explicitly revise the project pin.", stepKey);
        var disposition = pinnedVersion == null ? "proposed pin" : "existing pin";
        if (evidence.TryGetValue(identity, out var prior) && prior != capture.Evidence(disposition))
            throw new AuthoringException("CONTROL_BINDING_CONFLICT", $"Workflow uses conflicting versions for application '{requested.ApplicationId}', control '{requested.Id}'.", stepKey);
        evidence[identity] = capture.Evidence(disposition);
        selected[identity] = capture.Resource;
        return capture.Resource.Alias;
    }

    private static List<LiveCapture> ReadLiveCaptures(AuthoringContext context, string appId, string controlId, string? pinnedVersion)
    {
        var appFile = Path.Combine(context.ApplicationsDirectory, appId, appId + ".app");
        EnsureSafeInventoryPath(context.ApplicationsDirectory, appFile);
        if (!File.Exists(appFile)) return [];
        using var appDoc = JsonDocument.Parse(File.ReadAllText(appFile));
        var appRoot = appDoc.RootElement;
        var details = appRoot.GetProperty("ApplicationDetails");
        if (!Guid.TryParse(details.GetProperty("ApplicationId").GetString(), out var foundApp) ||
            !foundApp.ToString("D").Equals(appId, StringComparison.OrdinalIgnoreCase))
            throw new AuthoringException("CONTROL_APPLICATION_ID_MISMATCH", $"Native application file for '{appId}' has a mismatched embedded ID.");
        if (appRoot.TryGetProperty("IsDeleted", out var appDeleted) && appDeleted.ValueKind == JsonValueKind.True)
            throw new AuthoringException("CONTROL_APPLICATION_UNAVAILABLE", $"Native application '{appId}' is soft-deleted in '{appFile}'. Restore the application before planning or applying control bindings.");
        var screens = appRoot.GetProperty("Screens").EnumerateArray()
            .Where(screen => screen.GetProperty("AvailableControls").EnumerateArray().Any(control => control.GetString() == controlId))
            .Select(screen => screen.GetProperty("ScreenId").GetString()).Distinct(StringComparer.Ordinal).ToArray();
        if (screens.Length > 1)
            throw new AuthoringException("CONTROL_SCREEN_AMBIGUOUS", $"Control '{controlId}' in application '{appId}' belongs to multiple screens; clarify its screen association.");
        var screenId = screens.SingleOrDefault();
        var controlRoot = Path.Combine(Path.GetDirectoryName(appFile)!, "Controls", controlId);
        EnsureSafeInventoryPath(context.ApplicationsDirectory, controlRoot);
        if (!Directory.Exists(controlRoot)) return [];
        var result = new List<LiveCapture>();
        var versionDirectories = pinnedVersion == null
            ? Directory.EnumerateDirectories(controlRoot)
            : new[] { Path.Combine(controlRoot, pinnedVersion) };
        foreach (var directory in versionDirectories)
        {
            EnsureSafeInventoryPath(context.ApplicationsDirectory, directory);
            var versionText = Path.GetFileName(directory);
            if (!System.Version.TryParse(versionText, out var numericVersion) || numericVersion.ToString() != versionText) continue;
            var path = Path.Combine(directory, controlId + ".dat");
            EnsureSafeInventoryPath(context.ApplicationsDirectory, path);
            if (!File.Exists(path)) continue;
            var bytes = File.ReadAllBytes(path);
            using var doc = JsonDocument.Parse(bytes);
            var root = doc.RootElement;
            if (root.TryGetProperty("IsDeleted", out var deleted) && deleted.ValueKind == JsonValueKind.True) continue;
            if (!string.Equals(root.GetProperty("ControlId").GetString(), controlId, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(root.GetProperty("Version").GetString(), versionText, StringComparison.OrdinalIgnoreCase)) continue;
            var type = root.TryGetProperty("ControlDetails", out var detailsElement) && detailsElement.TryGetProperty("$type", out var typeElement)
                ? typeElement.GetString() ?? "unknown" : "unknown";
            var resource = new ControlResource($"{appId}/{controlId}@{versionText}", appId, controlId,
                root.GetProperty("ControlName").GetString() ?? controlId, versionText, path) { ScreenId = screenId, Type = type };
            result.Add(new(resource, SHA256.HashData(bytes), screenId));
        }
        return result;
    }

    private static void EnsureSafeInventoryPath(string inventory, string path)
    {
        var root = Path.GetFullPath(inventory);
        var full = Path.GetFullPath(path);
        var relative = Path.GetRelativePath(root, full);
        if (Path.IsPathRooted(relative) || relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw new AuthoringException("RESOURCE_OUTSIDE_INVENTORY", $"Selected control resource '{path}' is outside application inventory '{inventory}'.");
        for (var current = full; !string.IsNullOrEmpty(current); current = Path.GetDirectoryName(current)!)
        {
            if ((File.Exists(current) || Directory.Exists(current)) &&
                (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new AuthoringException("WORKSPACE_LINK_NOT_ALLOWED", $"Selected control resource '{current}' is a symbolic link or junction.");
            if (string.Equals(current.TrimEnd(Path.DirectorySeparatorChar), root.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase)) break;
        }
    }

    private static Version NumericVersion(string value) => System.Version.TryParse(value, out var parsed) ? parsed : new Version(0, 0);
    private static bool TryParseNativeBinding(string binding, out string applicationId, out string controlId, out string? version)
    {
        applicationId = controlId = "";
        version = null;
        var slash = binding.IndexOf('/');
        if (slash <= 0 || slash != binding.LastIndexOf('/')) return false;
        applicationId = binding[..slash];
        var tail = binding[(slash + 1)..];
        var at = tail.LastIndexOf('@');
        if (at >= 0)
        {
            controlId = tail[..at];
            version = tail[(at + 1)..];
            if (!System.Version.TryParse(version, out _) || System.Version.Parse(version).ToString() != version) return false;
        }
        else controlId = tail;
        return Guid.TryParse(applicationId, out _) && Guid.TryParse(controlId, out _);
    }
    private static IEnumerable<StepSpec> Flatten(AutomationSpec spec) =>
        spec.Setup.Concat(spec.Teardown).Concat(spec.Fixtures.SelectMany(fixture => fixture.OneTimeSetup.Concat(fixture.Setup)
            .Concat(fixture.Teardown).Concat(fixture.OneTimeTeardown).Concat(fixture.Tests.SelectMany(test => test.Steps))))
            .SelectMany(FlattenStep);
    private static IEnumerable<StepSpec> FlattenStep(StepSpec step)
    {
        yield return step;
        foreach (var child in step.Slots.Values.SelectMany(slot => slot).SelectMany(FlattenStep)) yield return child;
    }

    private sealed record LiveCapture(ControlResource Resource, byte[] Digest, string? ScreenId)
    {
        public ControlCaptureEvidence Evidence(string disposition) => new(Resource.ApplicationId, Resource.Id,
            Resource.Version, disposition, ScreenId, Convert.ToHexString(Digest));
    }

}
