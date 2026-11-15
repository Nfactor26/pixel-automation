using Dawn;
using Pixel.Automation.Core;
using Pixel.Persistence.Services.Client;
using Pixel.Persistence.Services.Client.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace Pixel.Automation.Test.Runner;

public class TestSessionManager
{
    private readonly ApplicationSettings appSettings;
    private readonly ITestSessionClient testSessionClient;

    private TestSession testSession = null;
    private readonly List<TestResult> testResults = new List<TestResult>();

    bool IsOnlineMode
    {
        get => !this.appSettings.IsOfflineMode;
    }

    public TestSessionManager(ApplicationSettings appSettings, ITestSessionClient testSessionClienet)
    {
        this.appSettings = Guard.Argument(appSettings, nameof(appSettings)).NotNull();
        this.testSessionClient = Guard.Argument(testSessionClienet, nameof(testSessionClienet)).NotNull().Value;
    }


    public async Task<string> AddSessionAsync(TestSession testSession)
    {
        if(IsOnlineMode)
        {
            return await this.testSessionClient.AddSessionAsync(testSession);
        }
        this.testSession = testSession;
        this.testSession.Id = Guid.NewGuid().ToString();
        return this.testSession.Id;
    }

    public async Task UpdateSessionAsync(string sessionId, TestSession testSession)
    {
        if(IsOnlineMode)
        {
            await this.testSessionClient.UpdateSessionAsync(sessionId, testSession);
        }
        this.testSession = testSession;

        // The authoring CLI uses the normal runner in offline mode and opts in to this
        // file so it can report actual per-row outcomes (including failures that the
        // runner intentionally does not propagate through its process exit code).
        var localResultPath = Environment.GetEnvironmentVariable("PIXEL_LOCAL_RUN_RESULTS");
        if (!string.IsNullOrWhiteSpace(localResultPath))
        {
            var fullPath = Path.GetFullPath(localResultPath);
            var relativePath = Path.GetRelativePath(Path.GetFullPath(Environment.CurrentDirectory), fullPath);
            if (Path.IsPathRooted(relativePath) || relativePath == ".." || relativePath.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                throw new InvalidOperationException("Local runner result file must be inside the runner working directory.");
            var workingDirectory = new DirectoryInfo(Path.GetFullPath(Environment.CurrentDirectory));
            var current = new DirectoryInfo(Path.GetDirectoryName(fullPath)!);
            while (current != null)
            {
                if (current.Exists && (current.Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidOperationException($"Local runner result path contains a link: {current.FullName}");
                if (string.Equals(current.FullName, workingDirectory.FullName, StringComparison.OrdinalIgnoreCase)) break;
                current = current.Parent;
            }
            if (File.Exists(fullPath) || Directory.Exists(fullPath))
                throw new IOException($"Local runner result file already exists: {fullPath}");
            var failures = RunExecutionStatus.GetFailures();
            var json = JsonSerializer.Serialize(new
            {
                schemaVersion = 2,
                session = testSession,
                results = testResults,
                lifecycleFailures = failures.Select(failure => new
                {
                    phase = failure.Phase,
                    exception = failure.Exception,
                    message = failure.Message,
                    stackTrace = failure.StackTrace,
                    abortsRun = failure.AbortsRun,
                    fixtureId = failure.FixtureId,
                    caseId = failure.CaseId,
                    componentId = failure.ComponentId
                }),
                skippedCaseIds = RunExecutionStatus.GetSkippedCases(),
                executionAborted = failures.Any(failure => failure.AbortsRun)
            });
            using var stream = new FileStream(fullPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            using var writer = new StreamWriter(stream);
            writer.Write(json);
        }
    }

    public async Task<TestResult> AddResultAsync(TestResult testResult)
    {
        if(IsOnlineMode)
        {
            return await this.testSessionClient.AddResultAsync(testResult);
        }
        testResult.Id = testResult.TestId;
        this.testResults.Add(testResult);
        return testResult;
    }

    public async Task AddTraceImagesAsync(TestResult testResult, IEnumerable<string> imageFiles)
    {
        if(IsOnlineMode)
        {
            await this.testSessionClient.AddTraceImagesAsync(testResult, imageFiles);
        }
    }
}
