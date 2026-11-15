using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Pixel.Automation.Core.Models;
using Pixel.Automation.Core.TestData;

namespace Pixel.Automation.Authoring;

public sealed record LocalRunRequest(
    string ProjectDirectory,
    string Version,
    string? Fixture,
    string? Case,
    string RunnerRuntime,
    string Workspace,
    string ReportPath,
    string? ApplicationsInventory = null);

public sealed class LocalRunReport
{
    public int SchemaVersion { get; init; } = 1;
    public string Outcome { get; set; } = "runnerFailure";
    public string ProjectId { get; init; } = "";
    public string ProjectName { get; init; } = "";
    public string Version { get; init; } = "";
    public string FixtureId { get; init; } = "";
    public string FixtureName { get; init; } = "";
    public string? CaseId { get; init; }
    public string? CaseName { get; init; }
    public int RunnerExitCode { get; set; } = -1;
    public int ExecutedRows { get; set; }
    public List<LocalRunRow> Rows { get; init; } = [];
    public List<string> SkippedCaseIds { get; init; } = [];
    public List<string> AbortedCaseIds { get; init; } = [];
    public string LifecyclePhase { get; set; } = "notStarted";
    public List<string> CompletedLifecyclePhases { get; init; } = [];
    public List<string> FailedLifecyclePhases { get; init; } = [];
    public List<LocalLifecycleFailure> LifecycleFailures { get; init; } = [];
    public bool FixtureTeardownObserved { get; set; }
    public List<string> NativeComponentIds { get; init; } = [];
    public List<LocalScenarioMapping> ScenarioMappings { get; init; } = [];
    public List<LocalControlId> NativeControlIds { get; init; } = [];
    public List<string> LookupEvidence { get; init; } = [];
    public List<string> Diagnostics { get; init; } = [];
    public Dictionary<string, string> EvidencePaths { get; init; } = new();
    public bool SourceProjectPreserved { get; set; }
    public string CleanupStatus { get; set; } = "workspace-retained-for-evidence";
}

public sealed class LocalRunRow
{
    public int Row { get; init; }
    public string? FixtureId { get; init; }
    public string? CaseId { get; init; }
    public string? TestData { get; init; }
    public string Outcome { get; init; } = "unknown";
    public string? Exception { get; init; }
    public string? Message { get; init; }
    public string? StackTrace { get; init; }
    public double ExecutionTimeSeconds { get; init; }
}

public sealed record LocalControlId(string ApplicationId, string ControlId, string? Version);
public sealed record LocalScenarioMapping(string PlanKey, string? ScenarioStepKey, List<string> ScenarioCheckKeys,
    string? NativeComponentId, string Status, string? FixtureId, string? CaseId, string? LifecyclePhase);
public sealed record LocalLifecycleFailure(string Phase, string Exception, string Message, string StackTrace, string? FixtureId, string? CaseId, bool AbortsRun, string? ComponentId);

/// <summary>Executes a selected native project version using a disposable copy of Pixel's normal runner.</summary>
public sealed class LocalRunService
{
    public LocalRunReport Run(LocalRunRequest request)
    {
        var sourceProject = Path.GetFullPath(request.ProjectDirectory);
        var sourceRunner = Path.GetFullPath(request.RunnerRuntime);
        var sourceApplications = string.IsNullOrWhiteSpace(request.ApplicationsInventory)
            ? null : Path.GetFullPath(request.ApplicationsInventory);
        var workspace = Path.GetFullPath(request.Workspace);
        if (!Directory.Exists(sourceProject))
            throw new AuthoringException("RUN_PROJECT_INVALID", $"Project directory '{sourceProject}' does not exist.");
        ApplicationAuthoringService.ValidateNoLinks(sourceProject);
        ApplicationAuthoringService.ValidateNoLinks(sourceRunner);
        if (sourceApplications != null) ApplicationAuthoringService.ValidateNoLinks(sourceApplications);
        ApplicationAuthoringService.ValidateNoLinks(workspace);
        ValidateTreeNoLinks(sourceProject);
        if (PathsOverlap(workspace, sourceProject) || PathsOverlap(workspace, sourceRunner) ||
            sourceApplications != null && PathsOverlap(workspace, sourceApplications))
            throw new AuthoringException("RUN_WORKSPACE_INVALID", "The disposable run workspace must be separate from the source project, selected runner runtime, and application inventory.");
        var projectFiles = Directory.Exists(sourceProject)
            ? Directory.GetFiles(sourceProject, "*.atm", SearchOption.TopDirectoryOnly)
            : [];
        if (projectFiles.Length != 1)
            throw new AuthoringException("RUN_PROJECT_INVALID", $"Project '{sourceProject}' must contain exactly one native .atm file.");
        var projectFile = projectFiles[0];
        if (!Directory.Exists(sourceRunner) || !File.Exists(Path.Combine(sourceRunner, "pixel-run.exe")))
            throw new AuthoringException("RUNNER_RUNTIME_INVALID", $"Runner runtime '{sourceRunner}' must contain pixel-run.exe and its runtime files.");
        var reservedReport = Path.GetFullPath(request.ReportPath);
        var reportRelativePath = Path.GetRelativePath(workspace, reservedReport);
        var workspaceEntries = Directory.Exists(workspace)
            ? Directory.EnumerateFileSystemEntries(workspace, "*", SearchOption.AllDirectories).ToArray()
            : [];
        if (Path.IsPathRooted(reportRelativePath) || reportRelativePath == ".." || reportRelativePath.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) ||
            (workspaceEntries.Length > 0 && (!File.Exists(reservedReport) || workspaceEntries.Any(entry =>
                File.Exists(entry)
                    ? !string.Equals(Path.GetFullPath(entry), reservedReport, StringComparison.OrdinalIgnoreCase)
                    : !IsStrictAncestor(Path.GetFullPath(entry), reservedReport)))))
            throw new AuthoringException("RUN_WORKSPACE_NOT_EMPTY", $"Run workspace '{workspace}' must be new or empty apart from the reserved report file '{reservedReport}'. The normal runner clears its configured Applications and Automations directories.");

        Directory.CreateDirectory(workspace);
        var project = new Pixel.Automation.RunTime.Serialization.JsonSerializer()
            .Deserialize<AutomationProject>(projectFile);
        if (!string.Equals(Path.GetFileNameWithoutExtension(projectFile), project.ProjectId, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(Path.GetFileName(sourceProject), project.ProjectId, StringComparison.OrdinalIgnoreCase))
            throw new AuthoringException("RUN_PROJECT_INVALID", $"Native project ID '{project.ProjectId}' must match its directory and .atm filename.");
        if (!Version.TryParse(request.Version, out var selectedVersion) ||
            !project.AvailableVersions.Any(v => v.Version == selectedVersion))
            throw new AuthoringException("RUN_VERSION_NOT_FOUND", $"Project '{project.ProjectId}' has no version '{request.Version}'.");
        var versionText = project.AvailableVersions.Single(v => v.Version == selectedVersion).ToString();
        var sourceVersionDirectory = Path.Combine(sourceProject, versionText);
        if (!Directory.Exists(sourceVersionDirectory))
            throw new AuthoringException("RUN_VERSION_NOT_FOUND", $"Native version directory '{sourceVersionDirectory}' does not exist.");
        RejectLink(projectFile);
        ValidateTreeNoLinks(sourceVersionDirectory);

        var serializer = new Pixel.Automation.RunTime.Serialization.JsonSerializer();
        var referencesPath = Path.Combine(sourceVersionDirectory, "References.ref");
        var references = serializer.Deserialize<ProjectReferences>(referencesPath);
        var fixturesDirectory = Path.Combine(sourceVersionDirectory, "TestCases");
        var fixtures = LoadFixtures(fixturesDirectory, serializer);
        foreach (var item in fixtures) RequireNativeId(item.FixtureId, "fixture");
        var allCases = fixtures.SelectMany(f => LoadTestCases(fixturesDirectory, f, serializer)).ToList();
        foreach (var item in allCases) RequireNativeId(item.TestCaseId, "case");
        if (string.IsNullOrWhiteSpace(request.Fixture) && string.IsNullOrWhiteSpace(request.Case))
            throw new AuthoringException("RUN_SELECTION_REQUIRED", "Specify --fixture, --case, or both to select what will run.");
        var fixtureMatches = string.IsNullOrWhiteSpace(request.Fixture)
            ? []
            : fixtures.Where(f => Match(request.Fixture!, f.FixtureId, f.DisplayName)).ToList();
        if (!string.IsNullOrWhiteSpace(request.Fixture) && fixtureMatches.Count == 0)
            throw new AuthoringException("RUN_FIXTURE_NOT_FOUND", $"Fixture '{request.Fixture}' was not found in project version '{versionText}'.");
        if (fixtureMatches.Count > 1)
            throw new AuthoringException("RUN_SELECTION_AMBIGUOUS", $"Fixture selector '{request.Fixture}' matches multiple fixtures; use a native fixture ID.");
        TestCase? selectedCase = null;
        TestFixture? fixture = fixtureMatches.SingleOrDefault();
        if (!string.IsNullOrWhiteSpace(request.Case))
        {
            var cases = allCases.Where(c => Match(request.Case!, c.TestCaseId, c.DisplayName) &&
                (fixture is null || c.FixtureId == fixture.FixtureId)).ToList();
            if (cases.Count == 0)
                throw new AuthoringException("RUN_CASE_NOT_FOUND", $"Case '{request.Case}' was not found in the selected project version and fixture.");
            if (cases.Count > 1)
                throw new AuthoringException("RUN_SELECTION_AMBIGUOUS", $"Case selector '{request.Case}' matches multiple cases; use a native case ID.");
            selectedCase = cases[0];
            fixture ??= fixtures.Single(f => f.FixtureId == selectedCase.FixtureId);
        }
        if (fixture is null)
            throw new AuthoringException("RUN_FIXTURE_NOT_FOUND", $"Fixture '{request.Fixture}' was not found in project version '{versionText}'.");

        var sourceHashes = Snapshot(sourceProject);
        var report = new LocalRunReport
        {
            ProjectId = project.ProjectId,
            ProjectName = project.Name,
            Version = versionText,
            FixtureId = fixture.FixtureId,
            FixtureName = fixture.DisplayName,
            CaseId = selectedCase?.TestCaseId,
            CaseName = selectedCase?.DisplayName
        };
        var runtimeDirectory = Path.Combine(workspace, "runtime");
        CopyRunnerRuntime(sourceRunner, runtimeDirectory);
        ConfigureOfflineRuntime(runtimeDirectory);

        var packagePath = Path.Combine(workspace, "selected-project.zip");
        var packageRoot = Path.Combine(workspace, "package");
        Directory.CreateDirectory(packageRoot);
        var stagedProject = Path.Combine(packageRoot, "Automations", project.ProjectId);
        Directory.CreateDirectory(stagedProject);
        File.Copy(projectFile, Path.Combine(stagedProject, Path.GetFileName(projectFile)));
        CopyDirectory(sourceVersionDirectory, Path.Combine(stagedProject, versionText));
        CopyReferencedApplications(sourceRunner, sourceApplications, runtimeDirectory, packageRoot, references, sourceVersionDirectory);
        ZipFile.CreateFromDirectory(packageRoot, packagePath, CompressionLevel.Optimal, false);

        var evidenceDirectory = Path.Combine(workspace, "evidence");
        Directory.CreateDirectory(evidenceDirectory);
        var localResultsDirectory = Path.Combine(runtimeDirectory, "local-results");
        Directory.CreateDirectory(localResultsDirectory);
        var resultFile = Path.Combine(localResultsDirectory, "pixel-runner-results.json");
        var stdoutFile = Path.Combine(evidenceDirectory, "runner-console.txt");
        var stderrFile = Path.Combine(evidenceDirectory, "runner-stderr.txt");
        var logFile = Path.Combine(runtimeDirectory, "logs", $"Pixel-Automation-{DateTime.Now:yyyyMMdd}.txt");
        report.EvidencePaths["runnerResults"] = resultFile;
        report.EvidencePaths["runnerConsole"] = stdoutFile;
        report.EvidencePaths["runnerStderr"] = stderrFile;
        report.EvidencePaths["runnerLog"] = logFile;
        report.EvidencePaths["package"] = packagePath;
        report.EvidencePaths["runtimeWorkspace"] = runtimeDirectory;

        var start = new ProcessStartInfo(Path.Combine(runtimeDirectory, "pixel-run.exe"))
        {
            WorkingDirectory = runtimeDirectory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        start.ArgumentList.Add("run");
        start.ArgumentList.Add("with-import");
        start.ArgumentList.Add(packagePath);
        start.ArgumentList.Add($"fixture.FixtureId == \"{fixture.FixtureId}\"" +
            (selectedCase is null ? "" : $" && testCase.TestCaseId == \"{selectedCase.TestCaseId}\""));
        start.ArgumentList.Add("InitializeDefault()");
        start.Environment["PIXEL_LOCAL_RUN_RESULTS"] = resultFile;

        try
        {
            using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start pixel-run.exe.");
            var stdoutTask = process.StandardOutput.ReadToEndAsync();
            var stderrTask = process.StandardError.ReadToEndAsync();
            process.WaitForExit();
            File.WriteAllText(stdoutFile, stdoutTask.GetAwaiter().GetResult());
            File.WriteAllText(stderrFile, stderrTask.GetAwaiter().GetResult());
            report.RunnerExitCode = process.ExitCode;
        }
        catch (Exception ex)
        {
            report.Diagnostics.Add($"Runner process failed: {ex.GetType().FullName}: {ex.Message}");
            report.LifecyclePhase = "runner";
            report.Outcome = "runnerFailure";
        }

        var hasRuntimeResults = File.Exists(resultFile);
        if (!File.Exists(logFile))
        {
            report.EvidencePaths.Remove("runnerLog");
            var existingLog = Directory.Exists(Path.GetDirectoryName(logFile))
                ? Directory.GetFiles(Path.GetDirectoryName(logFile)!, "Pixel-Automation-*.txt").OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault()
                : null;
            if (existingLog is not null) report.EvidencePaths["runnerLog"] = existingLog;
            logFile = existingLog ?? logFile;
        }
        var log = File.Exists(logFile) ? File.ReadAllText(logFile) : "";
        PopulateLifecycle(report, log, useLogFailures: !hasRuntimeResults);
        report.LookupEvidence.AddRange(log.Split('\n')
            .Where(line => !line.Contains("Loaded Plugin", StringComparison.OrdinalIgnoreCase) &&
                System.Text.RegularExpressions.Regex.IsMatch(line, @"MatchProcessId|NameProperty|RootElement|\bPID\b|\bprocess(?:Id|\s+id)\b|\blocator\b|Failed to find|Could not find|not found.*(?:control|window|element)|(?:control|window|element).*not found|(?:match|find).*(?:UIA|control|window|element)|(?:UIA|control|window|element).*(?:match|find|fail)", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            .Take(250)
            .Select(line => line.Trim()));
        var executionAborted = false;
        if (hasRuntimeResults)
        {
            using var runtimeResults = JsonDocument.Parse(File.ReadAllText(resultFile));
            executionAborted = runtimeResults.RootElement.TryGetProperty("executionAborted", out var aborted) && aborted.ValueKind == JsonValueKind.True;
            PopulateRuntimeResults(report, resultFile);
            PopulateExecutionStatus(report, runtimeResults.RootElement);
        }
        if (report.RunnerExitCode != 0)
        {
            report.Outcome = "runnerFailure";
            report.LifecyclePhase = "runner";
            report.Diagnostics.Add($"pixel-run.exe exited with code {report.RunnerExitCode}.");
        }
        else if (!hasRuntimeResults)
        {
            report.Outcome = "runnerFailure";
            report.LifecyclePhase = report.LifecyclePhase == "notStarted" ? "runner" : report.LifecyclePhase;
            report.Diagnostics.Add("The runner exited without writing its opt-in native session result file; execution outcome is unknown.");
        }
        else if (executionAborted && report.LifecycleFailures.Any(failure =>
                     failure.Phase.Equals("fixtureSetup", StringComparison.Ordinal) && failure.AbortsRun))
        {
            report.Outcome = "setupFailure";
            report.LifecyclePhase = "fixtureSetup";
        }
        else if (executionAborted)
        {
            report.Outcome = "runnerFailure";
            report.LifecyclePhase = "runner";
        }
        else if (report.Rows.Count == 0)
        {
            if (report.FailedLifecyclePhases.Any(IsSetupFailure))
            {
                report.Outcome = "setupFailure";
                report.LifecyclePhase = report.FailedLifecyclePhases.First(IsSetupFailure);
            }
            else if (report.Diagnostics.Count > 0)
            {
                report.Outcome = "runnerFailure";
                report.LifecyclePhase = "runner";
            }
            else
            {
                report.Outcome = "zeroExecuted";
                report.LifecyclePhase = "selection";
            }
        }
        else if (report.FailedLifecyclePhases.Any(IsSetupFailure))
        {
            report.Outcome = "setupFailure";
            report.LifecyclePhase = report.FailedLifecyclePhases.First(IsSetupFailure);
        }
        else if (report.Rows.Any(r => r.Outcome == "failed"))
        {
            var failed = report.Rows.First(r => r.Outcome == "failed");
            report.Outcome = IsAssertionFailure(failed) ? "assertionFailure" : "testFailure";
            if (report.LifecyclePhase == "notStarted") report.LifecyclePhase = "testExecution";
        }
        else if (report.Rows.All(r => r.Outcome == "passed"))
        {
            var failedLifecycle = report.FailedLifecyclePhases.FirstOrDefault();
            if (failedLifecycle is not null)
            {
                report.Outcome = IsSetupFailure(failedLifecycle)
                    ? "setupFailure" : "runnerFailure";
                report.LifecyclePhase = failedLifecycle;
            }
            else
            {
                report.Outcome = "passed";
                report.LifecyclePhase = "complete";
            }
        }
        else if (report.FailedLifecyclePhases.Count > 0)
        {
            var failedLifecycle = report.FailedLifecyclePhases[0];
            report.Outcome = IsSetupFailure(failedLifecycle)
                ? "setupFailure" : "runnerFailure";
            report.LifecyclePhase = failedLifecycle;
        }

        AddNativeIds(report, sourceVersionDirectory, selectedCase);
        AddScenarioMappings(report, sourceProject, log);
        if (!executionAborted && report.SkippedCaseIds.Count == 0 && report.AbortedCaseIds.Count == 0)
        {
            var executedIds = report.Rows.Select(r => r.CaseId).Where(id => !string.IsNullOrEmpty(id)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            report.SkippedCaseIds.AddRange(allCases.Where(c => !executedIds.Contains(c.TestCaseId)).Select(c => c.TestCaseId));
        }
        report.ExecutedRows = report.Rows.Count;
        report.SourceProjectPreserved = sourceHashes.SequenceEqual(Snapshot(sourceProject));
        if (!report.SourceProjectPreserved)
        {
            report.Outcome = "runnerFailure";
            report.Diagnostics.Add("Source project files changed during isolated execution.");
        }
        report.CleanupStatus = "Runner process exited; disposable workspace retained with report and evidence.";
        return report;
    }

    private static bool Match(string selector, string id, string? name) =>
        string.Equals(selector, id, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(selector, name, StringComparison.OrdinalIgnoreCase);

    private static bool IsStrictAncestor(string directory, string path)
    {
        var prefix = Path.TrimEndingDirectorySeparator(directory) + Path.DirectorySeparatorChar;
        return path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    private static void RequireNativeId(string id, string kind)
    {
        if (!Guid.TryParse(id, out _))
            throw new AuthoringException("RUN_PROJECT_INVALID", $"Native {kind} ID '{id}' is not a valid GUID and cannot be safely selected or staged.");
    }

    private static List<TestFixture> LoadFixtures(string path, Pixel.Automation.RunTime.Serialization.JsonSerializer serializer)
    {
        if (!Directory.Exists(path)) return [];
        return Directory.GetDirectories(path)
            .SelectMany(d => Directory.GetFiles(d, "*.fixture").Take(1))
            .Select(f => serializer.Deserialize<TestFixture>(f))
            .Where(f => !f.IsDeleted).ToList();
    }

    private static List<TestCase> LoadTestCases(string path, TestFixture fixture, Pixel.Automation.RunTime.Serialization.JsonSerializer serializer)
    {
        var directory = Path.Combine(path, fixture.FixtureId);
        if (!Directory.Exists(directory)) return [];
        return Directory.GetDirectories(directory)
            .SelectMany(d => Directory.GetFiles(d, "*.test").Take(1))
            .Select(f => serializer.Deserialize<TestCase>(f))
            .Where(c => !c.IsDeleted && fixture.TestCases.Contains(c.TestCaseId)).ToList();
    }

    private static void CopyRunnerRuntime(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var file in Directory.GetFiles(source)) File.Copy(file, Path.Combine(destination, Path.GetFileName(file)));
        foreach (var directory in Directory.GetDirectories(source))
        {
            var name = Path.GetFileName(directory);
            if (name.Equals("Applications", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("Automations", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("logs", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("local-results", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("Traces", StringComparison.OrdinalIgnoreCase)) continue;
            CopyDirectory(directory, Path.Combine(destination, name));
        }
    }

    private static void ConfigureOfflineRuntime(string runtime)
    {
        var path = Path.Combine(runtime, "appsettings.json");
        RejectLink(path);
        var root = JsonNode.Parse(File.ReadAllText(path)) ?? new JsonObject();
        var settings = root["applicationSettings"] as JsonObject ?? new JsonObject();
        root["applicationSettings"] = settings;
        settings["isOfflineMode"] = "true";
        settings["applicationDirectory"] = "Applications";
        settings["automationDirectory"] = "Automations";
        settings["persistenceServiceUri"] = "http://127.0.0.1:1/persistence/api";
        // File sinks in a supplied runner configuration may use absolute paths. The
        // copied runner is disposable, so keep its file logging local and disable
        // external sinks that could write or send data outside that workspace.
        if (root["Serilog"] is JsonObject serilog)
        {
            serilog["WriteTo"] = new JsonArray
            {
                new JsonObject { ["Name"] = "SpectreConsole" },
                new JsonObject
                {
                    ["Name"] = "File",
                    ["Args"] = new JsonObject
                    {
                        ["path"] = "logs\\Pixel-Automation-.txt",
                        ["outputTemplate"] = "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level}] [Thread:{ThreadId}] [{SourceContext:l}] {Message:lj}{NewLine}{Exception}",
                        ["rollingInterval"] = "Day"
                    }
                }
            };
            serilog["AuditTo"] = new JsonArray
            {
                new JsonObject { ["Name"] = "SpectreConsole" },
                new JsonObject
                {
                    ["Name"] = "File",
                    ["Args"] = new JsonObject
                    {
                        ["path"] = "logs\\Pixel-Automation-Audit-.txt",
                        ["outputTemplate"] = "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level}] [Thread:{ThreadId}] [{SourceContext:l}] {Message:lj}{NewLine}{Exception}",
                        ["rollingInterval"] = "Day"
                    }
                }
            };
        }
        File.WriteAllText(path, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }

    private static void CopyReferencedApplications(string originalRunner, string? applicationInventory, string stagedRunner, string packageRoot,
        ProjectReferences references, string versionDirectory)
    {
        var ids = new HashSet<string>(references.ControlReferences.Select(c => c.ApplicationId), StringComparer.OrdinalIgnoreCase);
        foreach (var file in Directory.EnumerateFiles(versionDirectory, "*.proc", SearchOption.AllDirectories))
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(file));
                CollectApplicationIds(doc.RootElement, ids);
            }
            catch (JsonException) { }
        }
        var sourceApplications = applicationInventory ?? ResolveApplicationsDirectory(originalRunner);
        ApplicationAuthoringService.ValidateNoLinks(sourceApplications);
        var stagedApplications = Path.Combine(stagedRunner, "Applications");
        Directory.CreateDirectory(stagedApplications);
        var packageApplications = Path.Combine(packageRoot, "Applications");
        foreach (var id in ids)
        {
            RequireNativeId(id, "application");
            var source = Path.Combine(sourceApplications, id);
            if (!Directory.Exists(source))
                throw new AuthoringException("RUN_APPLICATION_MISSING", $"Native application '{id}' is missing from the selected runner inventory '{sourceApplications}'.");
            CopyDirectory(source, Path.Combine(stagedApplications, id));
            CopyDirectory(source, Path.Combine(packageApplications, id));
        }
    }

    private static string ResolveApplicationsDirectory(string runner)
    {
        var settingsPath = Path.Combine(runner, "appsettings.json");
        RejectLink(settingsPath);
        var json = JsonNode.Parse(File.ReadAllText(settingsPath));
        var configured = json?["applicationSettings"]?["applicationDirectory"]?.GetValue<string>() ?? "Applications";
        return Path.GetFullPath(Path.IsPathRooted(configured) ? configured : Path.Combine(runner, configured));
    }

    private static void CollectApplicationIds(JsonElement element, HashSet<string> ids)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
            {
                if (property.NameEquals("ApplicationId") && property.Value.ValueKind == JsonValueKind.String && property.Value.GetString() is { Length: > 0 } id)
                    ids.Add(id);
                CollectApplicationIds(property.Value, ids);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
            foreach (var item in element.EnumerateArray()) CollectApplicationIds(item, ids);
    }

    private static void PopulateRuntimeResults(LocalRunReport report, string path)
    {
        using var json = JsonDocument.Parse(File.ReadAllText(path));
        if (!json.RootElement.TryGetProperty("results", out var rows) || rows.ValueKind != JsonValueKind.Array) return;
        var index = 0;
        foreach (var row in rows.EnumerateArray())
        {
            var result = EnumOutcome(row, "Result");
            var failure = row.TryGetProperty("FailureDetails", out var details) && details.ValueKind == JsonValueKind.Object ? details : default;
            var parsed = new LocalRunRow
            {
                Row = ++index,
                FixtureId = String(row, "FixtureId"),
                CaseId = String(row, "TestId"),
                TestData = String(row, "TestData"),
                Outcome = result,
                Exception = String(failure, "Exception"),
                Message = String(failure, "Message"),
                StackTrace = String(failure, "StackTrace"),
                ExecutionTimeSeconds = Number(row, "ExecutionTime")
            };
            report.Rows.Add(parsed);
            if (parsed.Outcome == "failed")
                report.Diagnostics.Add($"{parsed.Exception ?? "TestFailure"}: {parsed.Message ?? "No failure message was recorded."}");
        }
    }

    private static void PopulateExecutionStatus(LocalRunReport report, JsonElement root)
    {
        if (root.TryGetProperty("lifecycleFailures", out var failures) && failures.ValueKind == JsonValueKind.Array)
        {
            foreach (var failure in failures.EnumerateArray())
            {
                var phase = String(failure, "phase");
                var exception = String(failure, "exception");
                var message = String(failure, "message");
                var stack = String(failure, "stackTrace");
                var fixtureId = String(failure, "fixtureId");
                var caseId = String(failure, "caseId");
                var abortsRun = Bool(failure, "abortsRun");
                if (phase.Length > 0 && !report.FailedLifecyclePhases.Contains(phase)) report.FailedLifecyclePhases.Add(phase);
                report.Diagnostics.Add($"{phase}: {exception}: {message}{(stack.Length > 0 ? Environment.NewLine + stack : "")}");
                report.LifecycleFailures.Add(new LocalLifecycleFailure(phase, exception, message, stack,
                    string.IsNullOrEmpty(fixtureId) ? null : fixtureId, string.IsNullOrEmpty(caseId) ? null : caseId,
                    abortsRun, String(failure, "componentId")));
                if (abortsRun && caseId.Length > 0 && !report.AbortedCaseIds.Contains(caseId))
                    report.AbortedCaseIds.Add(caseId);
            }
        }
        if (root.TryGetProperty("skippedCaseIds", out var skipped) && skipped.ValueKind == JsonValueKind.Array)
            foreach (var item in skipped.EnumerateArray())
                if (item.ValueKind == JsonValueKind.String && item.GetString() is { } id && !report.SkippedCaseIds.Contains(id))
                    report.SkippedCaseIds.Add(id);
    }

    private static string String(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";
    private static double Number(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.TryGetDouble(out var number) ? number : 0;
    private static bool Bool(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    private static string EnumOutcome(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out var value)) return "unknown";
        if (value.ValueKind == JsonValueKind.String)
            return value.GetString()?.ToLowerInvariant() switch { "success" => "passed", "failed" => "failed", "aborted" => "aborted", _ => "unknown" };
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var numeric))
            return numeric switch { 1 => "passed", 2 => "failed", 3 => "aborted", _ => "unknown" };
        return "unknown";
    }

    private static void PopulateLifecycle(LocalRunReport report, string log, bool useLogFailures)
    {
        var phases = new (string Begin, string End, string Name)[]
        {
            ("Performing environment setup", "Environment setup completed", "environmentSetup"),
            ("Performing one time setup for fixture", "One time setup completed for fixture", "fixtureSetup"),
            ("There was an error while executing setup stage", "", "testSetup"),
            ("Starting execution of test case", "Finished execution of test case", "testExecution"),
            ("There was an error while executing teardown stage", "", "testTeardown"),
            ("Performing one time teardown for fixture", "One time teardown completed for fixture", "fixtureTeardown"),
            ("Performing environment teardown", "Environment teardown completed", "environmentTeardown")
        };
        foreach (var phase in phases)
        {
            var started = log.Contains(phase.Begin, StringComparison.OrdinalIgnoreCase);
            var completed = phase.End.Length > 0 && log.Contains(phase.End, StringComparison.OrdinalIgnoreCase);
            if (completed) report.CompletedLifecyclePhases.Add(phase.Name);
            if (phase.Name.Contains("Setup", StringComparison.OrdinalIgnoreCase) || phase.Name.Contains("Teardown", StringComparison.OrdinalIgnoreCase))
            {
                if (useLogFailures && started && phase.End.Length > 0 && !completed)
                {
                    report.FailedLifecyclePhases.Add(phase.Name);
                    report.LifecyclePhase = phase.Name;
                }
            }
            if (useLogFailures && started && phase.End.Length == 0)
            {
                report.FailedLifecyclePhases.Add(phase.Name);
                report.LifecyclePhase = phase.Name;
            }
        }
        if (useLogFailures && (log.Contains("There was an error while executing setup stage", StringComparison.OrdinalIgnoreCase) ||
            log.Contains("Failed to open test case", StringComparison.OrdinalIgnoreCase))
            )
        {
            report.FailedLifecyclePhases.Add("testSetup");
            report.LifecyclePhase = "testSetup";
        }
        if (useLogFailures && log.Contains("There was an error while executing teardown stage", StringComparison.OrdinalIgnoreCase))
        {
            report.FailedLifecyclePhases.Add("testTeardown");
            report.LifecyclePhase = "testTeardown";
        }
        if (useLogFailures && log.Contains("Failed to execute Initialization script", StringComparison.OrdinalIgnoreCase))
        {
            report.FailedLifecyclePhases.Add("environmentInitialization");
            report.LifecyclePhase = "environmentInitialization";
        }
        if (useLogFailures && log.Contains("[Error]", StringComparison.OrdinalIgnoreCase))
        {
            foreach (var line in log.Split('\n').Where(line => line.Contains("[Error]", StringComparison.OrdinalIgnoreCase)))
                report.Diagnostics.Add(line.Trim());
        }
        report.FixtureTeardownObserved = report.CompletedLifecyclePhases.Contains("fixtureTeardown");
        if (report.LifecyclePhase == "notStarted" && report.CompletedLifecyclePhases.Any()) report.LifecyclePhase = "testExecution";
    }

    private static bool IsAssertionFailure(LocalRunRow row) =>
        (row.Exception ?? "").Contains("assert", StringComparison.OrdinalIgnoreCase) ||
        (row.Exception ?? "").Contains("EqualException", StringComparison.OrdinalIgnoreCase) ||
        (row.Exception ?? "").Contains("AssertionException", StringComparison.OrdinalIgnoreCase) ||
        (row.Message ?? "").Contains("Assertion failed", StringComparison.OrdinalIgnoreCase) ||
        (row.Message ?? "").Contains("Expected", StringComparison.OrdinalIgnoreCase) && (row.Message ?? "").Contains("but", StringComparison.OrdinalIgnoreCase);

    private static bool IsSetupFailure(string phase) =>
        phase.EndsWith("Setup", StringComparison.OrdinalIgnoreCase) ||
        phase.Equals("environmentInitialization", StringComparison.OrdinalIgnoreCase);

    private static void AddNativeIds(LocalRunReport report, string versionDirectory, TestCase? selectedCase)
    {
        var files = new List<string> { Path.Combine(versionDirectory, "Automation.proc") };
        var fixtureDirectory = Path.Combine(versionDirectory, "TestCases", report.FixtureId);
        files.Add(Path.Combine(fixtureDirectory, $"{report.FixtureId}.proc"));
        if (selectedCase is not null)
        {
            var caseDirectory = Path.Combine(fixtureDirectory, selectedCase.TestCaseId);
            files.Add(Path.Combine(caseDirectory, $"{selectedCase.TestCaseId}.proc"));
        }
        foreach (var file in files.Where(File.Exists))
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(file));
                CollectIds(doc.RootElement, report.NativeComponentIds);
            }
            catch (JsonException) { }
        }
        var refsPath = Path.Combine(versionDirectory, "References.ref");
        if (File.Exists(refsPath))
        {
            var refs = new Pixel.Automation.RunTime.Serialization.JsonSerializer().Deserialize<ProjectReferences>(refsPath);
            report.NativeControlIds.AddRange(refs.ControlReferences.Select(c => new LocalControlId(c.ApplicationId, c.ControlId, c.Version?.ToString())));
        }
    }

    private static void AddScenarioMappings(LocalRunReport report, string projectDirectory, string log)
    {
        var versionDirectory = Path.Combine(projectDirectory, report.Version);
        Dictionary<string, StepOrigin> origins = new(StringComparer.Ordinal);
        try
        {
            var nativeComponentIds = ReadNativeComponentIds(versionDirectory);
            origins = ProvenanceMetadata.Read(projectDirectory, report.Version, nativeComponentIds);
        }
        catch (Exception ex)
        {
            report.Diagnostics.Add($"Scenario provenance could not be read: {ex.Message}");
            return;
        }
        foreach (var failure in report.LifecycleFailures.Where(failure => !string.IsNullOrWhiteSpace(failure.ComponentId)))
        {
            var matches = origins.Where(pair =>
            {
                var origin = pair.Value;
                if (!string.Equals(origin.ComponentId, failure.ComponentId, StringComparison.OrdinalIgnoreCase)) return false;
                if (origin.Scope == null) return true; // Legacy entries have component identity only.
                return origin.Version == report.Version && origin.Scope == failure.Phase &&
                    string.Equals(origin.FixtureId, failure.FixtureId, StringComparison.OrdinalIgnoreCase) &&
                    (origin.Scope is "testSetup" or "testTeardown" ||
                     string.Equals(origin.CaseId, failure.CaseId, StringComparison.OrdinalIgnoreCase));
            }).ToArray();
            if (matches.Length != 1)
            {
                report.ScenarioMappings.Add(new LocalScenarioMapping("", null, [], failure.ComponentId,
                    "unresolved", failure.FixtureId, failure.CaseId, failure.Phase));
                continue;
            }
            var pair = matches[0];
            report.ScenarioMappings.Add(new LocalScenarioMapping(pair.Key, pair.Value.ScenarioStepKey,
                pair.Value.ScenarioCheckKeys ?? [], failure.ComponentId, "matched",
                failure.FixtureId, pair.Value.Scope is "testSetup" or "testTeardown" ? null : failure.CaseId, failure.Phase));
        }
    }

    private static HashSet<string> ReadNativeComponentIds(string versionDirectory)
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!Directory.Exists(versionDirectory)) return result;
        foreach (var file in Directory.EnumerateFiles(versionDirectory, "*.proc", SearchOption.AllDirectories))
        {
            try
            {
                using var document = JsonDocument.Parse(File.ReadAllText(file));
                void Collect(JsonElement element)
                {
                    if (element.ValueKind == JsonValueKind.Object)
                    {
                        if (element.TryGetProperty("Id", out var id) && id.ValueKind == JsonValueKind.String && id.GetString() is { } value)
                            result.Add(value);
                        foreach (var property in element.EnumerateObject()) Collect(property.Value);
                    }
                    else if (element.ValueKind == JsonValueKind.Array)
                        foreach (var item in element.EnumerateArray()) Collect(item);
                }
                Collect(document.RootElement);
            }
            catch (Exception ex) when (ex is IOException or JsonException) { }
        }
        return result;
    }

    private static void CollectIds(JsonElement element, List<string> ids)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
            {
                if (property.NameEquals("Id") && property.Value.ValueKind == JsonValueKind.String && Guid.TryParse(property.Value.GetString(), out _))
                    ids.Add(property.Value.GetString()!);
                CollectIds(property.Value, ids);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
            foreach (var item in element.EnumerateArray()) CollectIds(item, ids);
    }

    private static void CopyDirectory(string source, string destination)
    {
        RejectLink(source);
        Directory.CreateDirectory(destination);
        foreach (var file in Directory.GetFiles(source))
        {
            RejectLink(file);
            File.Copy(file, Path.Combine(destination, Path.GetFileName(file)), overwrite: true);
        }
        foreach (var directory in Directory.GetDirectories(source))
        {
            RejectLink(directory);
            CopyDirectory(directory, Path.Combine(destination, Path.GetFileName(directory)));
        }
    }

    private static void RejectLink(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new AuthoringException("RUN_PATH_LINK_NOT_ALLOWED", $"Run staging will not follow linked file or directory '{path}'.");
    }

    private static void ValidateTreeNoLinks(string root)
    {
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            RejectLink(current);
            foreach (var file in Directory.GetFiles(current)) RejectLink(file);
            foreach (var directory in Directory.GetDirectories(current))
            {
                RejectLink(directory);
                pending.Push(directory);
            }
        }
    }

    private static string[] Snapshot(string path) => Directory.Exists(path)
        ? Directory.GetFiles(path, "*", SearchOption.AllDirectories)
            .OrderBy(f => Path.GetRelativePath(path, f), StringComparer.OrdinalIgnoreCase)
            .Select(f => Path.GetRelativePath(path, f) + ":" + Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f))))
            .ToArray()
        : [];

    private static bool PathsOverlap(string first, string second) => IsWithin(first, second) || IsWithin(second, first);

    private static bool IsWithin(string path, string root)
    {
        var relative = Path.GetRelativePath(root, path);
        return relative == "." || (!Path.IsPathRooted(relative) && relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal));
    }
}
