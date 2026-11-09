using System.Security.Cryptography;
using System.Text.Json;
using Pixel.Automation.Core.Models;
using NativeSerializer = Pixel.Automation.RunTime.Serialization.JsonSerializer;

namespace Pixel.Automation.Authoring;

public sealed record AppendFileChange(string Path, string Operation);

public sealed record ProjectAppendPlan(
    int SchemaVersion, string ProjectDirectory, string ProjectId, string Version,
    string? ExistingFixtureId, string BaseRevision, string RequestHash,
    IReadOnlyList<AppendFileChange> Changes, string? CaseKey = null, string? TestId = null);

/// <summary>Stages and verifies native project changes before publication.</summary>
public sealed class ProjectAppendService
{
    private const string CaseStore = ".pixel-authoring-cases.json";
    private sealed record CaseBinding(string FixtureId, string TestId, string RequestHash, string AppliedBase, string NativeRevision);

    public ProjectAppendPlan Plan(string projectDirectory, string version, string? existingFixtureId,
        AutomationSpec spec, AuthoringContext context) =>
        Stage(projectDirectory, version, existingFixtureId, spec, context, null);

    public ProjectAppendPlan Apply(string projectDirectory, string version, string? existingFixtureId,
        AutomationSpec spec, AuthoringContext context, ProjectAppendPlan approved) =>
        Stage(projectDirectory, version, existingFixtureId, spec, context, approved);

    public ProjectAppendPlan PlanUpdate(string projectDirectory, string version, string? fixtureId, string? testId,
        AutomationSpec spec, AuthoringContext context) =>
        Stage(projectDirectory, version, fixtureId, spec, context, null, UpdateCaseKey(spec), testId);

    public ProjectAppendPlan ApplyUpdate(string projectDirectory, string version, string? fixtureId, string? testId,
        AutomationSpec spec, AuthoringContext context, ProjectAppendPlan approved) =>
        Stage(projectDirectory, version, fixtureId, spec, context, approved, UpdateCaseKey(spec), testId);

    public int Recover(string projectDirectory)
    {
        var project = Path.GetFullPath(projectDirectory);
        ApplicationAuthoringService.ValidateNoLinks(project);
        if (!Directory.Exists(project) || Directory.GetFiles(project, "*.atm").Length != 1)
            throw new AuthoringException("PROJECT_INVALID", $"Expected one native .atm file in '{project}'.");
        var transaction = new ProjectWriteTransaction(project);
        using var locked = transaction.Lock();
        return transaction.Recover();
    }

    private static string UpdateCaseKey(AutomationSpec spec)
    {
        if (spec.Fixtures is not { Count: 1 } || spec.Fixtures[0]?.Tests is not { Count: 1 } ||
            string.IsNullOrWhiteSpace(spec.Fixtures[0].Tests[0]?.Key))
            throw new AuthoringException("UPDATE_SHAPE", "A case update requires one fixture and one test with its stable case key.");
        return spec.Fixtures[0].Tests[0].Key;
    }

    private static ProjectAppendPlan Stage(string projectDirectory, string version, string? existingFixtureId,
        AutomationSpec spec, AuthoringContext context, ProjectAppendPlan? approved,
        string? caseKey = null, string? testId = null)
    {
        var project = Path.TrimEndingDirectorySeparator(Path.GetFullPath(projectDirectory));
        ApplicationAuthoringService.ValidateNoLinks(project);
        if (!Version.TryParse(version, out var nativeVersion) || nativeVersion.ToString() != version)
            throw new AuthoringException("VERSION_INVALID", "Specify the native project version exactly as shown in the project.");
        if (existingFixtureId != null && !Guid.TryParseExact(existingFixtureId, "D", out _))
            throw new AuthoringException("FIXTURE_ID_INVALID", "Specify the existing fixture's native ID in GUID form.");
        if (!Directory.Exists(project))
            throw new AuthoringException("PROJECT_NOT_FOUND", $"Project directory '{project}' does not exist.");
        var transaction = new ProjectWriteTransaction(project);
        using var locked = transaction.Lock();
        transaction.RequireClean();
        var projectFiles = Directory.GetFiles(project, "*.atm");
        if (projectFiles.Length != 1)
            throw new AuthoringException("PROJECT_INVALID", $"Expected one native .atm file in '{project}'.");
        var projectFile = projectFiles[0];
        ApplicationAuthoringService.ValidateNoLinks(projectFile);
        var metadata = new NativeSerializer().Deserialize<AutomationProject>(projectFile);
        if (!Guid.TryParseExact(metadata.ProjectId, "D", out _) ||
            !string.Equals(metadata.ProjectId, Path.GetFileNameWithoutExtension(projectFile), StringComparison.OrdinalIgnoreCase))
            throw new AuthoringException("PROJECT_INVALID", "The native project ID must match its .atm filename.");
        var versionInfo = metadata.AvailableVersions.SingleOrDefault(item => item.Version == nativeVersion);
        if (versionInfo == null || !Directory.Exists(Path.Combine(project, version)))
            throw new AuthoringException("VERSION_NOT_FOUND", $"Project '{metadata.ProjectId}' has no local version '{version}'.");
        if (!versionInfo.IsActive)
            throw new AuthoringException("VERSION_READ_ONLY", $"Project version '{version}' is published and cannot be edited.");
        var projectFileName = Path.GetFileName(projectFile);
        var before = Snapshot(project, version, projectFileName);
        var revision = Digest(before);
        var requestHash = Digest(new { spec, context });
        var caseStore = $"{version}/{CaseStore}";
        Dictionary<string, CaseBinding>? bindings = null;
        CaseBinding? current = null;
        if (caseKey != null)
        {
            bindings = ReadBindings(project, caseStore);
            bindings.TryGetValue(caseKey, out current);
            (existingFixtureId, testId) = ResolveCase(bindings, caseKey, current, existingFixtureId, testId);
        }
        if (approved != null && (approved.SchemaVersion != 1 || approved.ProjectId != metadata.ProjectId ||
            !string.Equals(approved.ProjectDirectory, project, StringComparison.OrdinalIgnoreCase) ||
            approved.Version != version || approved.ExistingFixtureId != existingFixtureId ||
            approved.CaseKey != caseKey || approved.TestId != testId || approved.RequestHash != requestHash))
            throw new AuthoringException("PROJECT_PLAN_MISMATCH", "The plan does not match this request or project target.");

        // A replay can use its original plan even though the successful write advanced the revision.
        var alreadyApplied = current != null && current.RequestHash == requestHash &&
            current.NativeRevision == NativeRevision(before, caseStore);
        if (approved != null && approved.BaseRevision != revision &&
            !(alreadyApplied && current!.AppliedBase == approved.BaseRevision && approved.Changes?.Count > 0))
            throw new AuthoringException("STALE_REVISION", "The native project changed after planning. Create a new plan.");
        if (alreadyApplied)
            return new ProjectAppendPlan(1, project, metadata.ProjectId, version, existingFixtureId,
                revision, requestHash, [], caseKey, testId);

        // A sibling keeps staged files on the same volume for publication by rename.
        var parent = Path.GetDirectoryName(project) ??
            throw new AuthoringException("PROJECT_INVALID", "The project directory must have a parent directory for staging.");
        var stage = Path.Combine(parent, ".pixel-append-" + Guid.NewGuid().ToString("N"));
        var stagedProject = Path.Combine(stage, metadata.ProjectId);
        Directory.CreateDirectory(stage);
        try
        {
            foreach (var relative in before.Keys)
            {
                var destination = Path.Combine(stagedProject, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                File.Copy(Path.Combine(project, relative), destination);
            }
            if (Digest(Snapshot(stagedProject, version, projectFileName)) != revision)
                throw new AuthoringException("STALE_REVISION", "The project changed while it was being copied. Create a new plan.");
            var exporter = new ProjectExporter();
            if (caseKey == null) exporter.BuildAppendArtifacts(spec, context, stagedProject, version, existingFixtureId);
            else exporter.BuildUpdateArtifacts(spec, context, stagedProject, version, existingFixtureId!, testId!);
            NativeProjectVerifier.VerifyVersion(stagedProject, version, context);
            var after = Snapshot(stagedProject, version, projectFileName);
            if (caseKey != null)
            {
                bindings![caseKey] = new(existingFixtureId!, testId!, requestHash, revision, NativeRevision(after, caseStore));
                var receipt = Path.Combine(stagedProject, caseStore);
                SpecJson.Write(receipt, bindings);
                after[caseStore] = ProjectWriteTransaction.HashIfPresent(receipt)!;
            }
            var changes = Compare(before, after, version, existingFixtureId, testId);
            var result = new ProjectAppendPlan(1, project, metadata.ProjectId, version,
                existingFixtureId, revision, requestHash, changes, caseKey, testId);
            if (approved != null)
            {
                if (approved.Changes == null || !changes.SequenceEqual(approved.Changes))
                    throw new AuthoringException("PROJECT_PLAN_MISMATCH", "The proposed files changed. Create a new plan.");
                if (Digest(Snapshot(project, version, projectFileName)) != revision)
                    throw new AuthoringException("STALE_REVISION", "The native project changed while staging the edit. Create a new plan.");
                var writes = changes.OrderBy(change =>
                        change.Path == caseStore ? 3 :
                        change.Operation == "add" ? 0 :
                        Path.GetFileName(change.Path) == "References.ref" ? 2 : 1)
                    .Select(change => new ProjectWriteTransaction.Entry(change.Path,
                        before.GetValueOrDefault(change.Path), after[change.Path])).ToList();
                transaction.Publish(stagedProject, version, writes);
            }
            return result;
        }
        finally
        {
            if (Directory.Exists(stage))
                Directory.Delete(stage, recursive: true);
        }
    }

    private static Dictionary<string, CaseBinding> ReadBindings(string project, string caseStore)
    {
        var path = Path.Combine(project, caseStore);
        var bindings = File.Exists(path) ? SpecJson.Read<Dictionary<string, CaseBinding>>(path) : [];
        if (bindings.Any(pair => string.IsNullOrWhiteSpace(pair.Key) || pair.Value == null ||
                !Guid.TryParseExact(pair.Value.FixtureId, "D", out _) || !Guid.TryParseExact(pair.Value.TestId, "D", out _)) ||
            bindings.Values.Select(binding => binding.TestId).Distinct(StringComparer.OrdinalIgnoreCase).Count() != bindings.Count)
            throw new AuthoringException("CASE_MAP_INVALID", "The saved case-to-native ID mapping is invalid.");
        return bindings;
    }

    private static (string FixtureId, string TestId) ResolveCase(Dictionary<string, CaseBinding> bindings, string key,
        CaseBinding? current, string? fixtureId, string? testId)
    {
        if ((fixtureId == null) != (testId == null) || (testId != null && !Guid.TryParseExact(testId, "D", out _)))
            throw new AuthoringException("UPDATE_TARGET_INVALID", "Supply both native GUIDs with --fixture and --test, or use an existing case key mapping.");
        if (current != null)
        {
            if (testId != null && (!string.Equals(testId, current.TestId, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(fixtureId, current.FixtureId, StringComparison.OrdinalIgnoreCase)))
                throw new AuthoringException("CASE_MAPPING_CONFLICT", $"Case '{key}' is already mapped to a different native test.");
            return (current.FixtureId, current.TestId);
        }
        if (testId == null)
            throw new AuthoringException("CASE_MAPPING_REQUIRED", $"Case '{key}' needs explicit native fixture and test IDs for its first update.");
        if (bindings.Values.Any(binding => string.Equals(binding.TestId, testId, StringComparison.OrdinalIgnoreCase)))
            throw new AuthoringException("CASE_MAPPING_CONFLICT", "The native test already has a different case key.");
        return (fixtureId!, testId);
    }

    private static string NativeRevision(SortedDictionary<string, string> snapshot, string caseStore) =>
        Digest(snapshot.Where(entry => !string.Equals(entry.Key, caseStore, StringComparison.OrdinalIgnoreCase)));

    private static List<AppendFileChange> Compare(SortedDictionary<string, string> before,
        SortedDictionary<string, string> after, string version, string? existingFixtureId, string? testId)
    {
        if (before.Keys.Except(after.Keys, StringComparer.OrdinalIgnoreCase).Any())
            throw new AuthoringException("PROJECT_WRITE_SCOPE", "An authoring change cannot delete existing native files.");
        var references = $"{version}/References.ref";
        var fixture = $"{version}/TestCases/{existingFixtureId}/{existingFixtureId}.fixture";
        var testDirectory = $"{version}/TestCases/{existingFixtureId}/{testId}/";
        var testFiles = new[] { ".test", ".proc" }.Select(extension => testDirectory + testId + extension)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var receipt = $"{version}/{CaseStore}";
        var changes = new List<AppendFileChange>();
        foreach (var (path, hash) in after)
        {
            if (before.TryGetValue(path, out var previous))
            {
                if (hash == previous) continue;
                var allowed = string.Equals(path, references, StringComparison.OrdinalIgnoreCase) ||
                    (testId == null ? existingFixtureId != null && string.Equals(path, fixture, StringComparison.OrdinalIgnoreCase) :
                        testFiles.Contains(path) || string.Equals(path, receipt, StringComparison.OrdinalIgnoreCase));
                if (!allowed)
                    throw new AuthoringException("PROJECT_WRITE_SCOPE", $"The operation cannot replace '{path}'.");
                changes.Add(new(path, "update"));
            }
            else
            {
                var allowed = path.StartsWith($"{version}/TestData/", StringComparison.OrdinalIgnoreCase) ||
                    path.StartsWith($"{version}/Scripts/", StringComparison.OrdinalIgnoreCase) ||
                    (testId == null ? path.StartsWith($"{version}/TestCases/", StringComparison.OrdinalIgnoreCase) :
                        path.StartsWith(testDirectory, StringComparison.OrdinalIgnoreCase) || string.Equals(path, receipt, StringComparison.OrdinalIgnoreCase));
                if (!allowed)
                    throw new AuthoringException("PROJECT_WRITE_SCOPE", $"The operation cannot add '{path}'.");
                changes.Add(new(path, "add"));
            }
        }
        return changes;
    }

    private static SortedDictionary<string, string> Snapshot(string project, string version, string projectFile)
    {
        var result = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        void Add(string file)
        {
            using var contents = File.OpenRead(file);
            result.Add(Path.GetRelativePath(project, file).Replace('\\', '/'), Convert.ToHexString(SHA256.HashData(contents)));
        }
        var metadata = Path.Combine(project, projectFile);
        ApplicationAuthoringService.ValidateNoLinks(metadata);
        Add(metadata);
        var pending = new Stack<string>();
        pending.Push(Path.Combine(project, version));
        while (pending.TryPop(out var directory))
        {
            ApplicationAuthoringService.ValidateNoLinks(directory);
            foreach (var entry in new DirectoryInfo(directory).EnumerateFileSystemInfos())
            {
                var attributes = entry.Attributes;
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                    throw new AuthoringException("WORKSPACE_LINK_NOT_ALLOWED", $"Project path '{entry.FullName}' is a link or junction.");
                if ((attributes & FileAttributes.Directory) != 0) pending.Push(entry.FullName);
                else Add(entry.FullName);
            }
        }
        return result;
    }

    private static string Digest<T>(T value) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value, SpecJson.Options)));
}
