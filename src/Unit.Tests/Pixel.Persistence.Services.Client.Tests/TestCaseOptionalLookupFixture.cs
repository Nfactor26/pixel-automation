using NSubstitute;
using NUnit.Framework;
using Pixel.Automation.Core.TestData;
using Pixel.Automation.Core;
using Pixel.Automation.Core.Models;
using Pixel.Automation.Core.Interfaces;
using Pixel.Automation.RunTime.Serialization;
using Pixel.Persistence.Services.Client;
using Pixel.Persistence.Services.Client.Interfaces;
using Pixel.Persistence.Services.Client.Models;
using RestSharp;
using System.Net;
using System.Net.Http;

namespace Pixel.Persistence.Services.Client.Tests;

[TestFixture]
public sealed class TestCaseOptionalLookupFixture
{
    [Test]
    public async Task RejectedOnlineDataSourceAssignmentPreservesCanonicalCaseBytes()
    {
        var setup = CreateAssignmentPersistenceFixture("rejected-assignment");
        try
        {
            var original = new TestCase
            {
                TestCaseId = "case-assignment",
                FixtureId = "fixture-parent",
                DisplayName = "Case",
                TestDataId = "old-source"
            };
            setup.Serializer.Serialize(setup.CaseFile, original);
            var originalBytes = await File.ReadAllBytesAsync(setup.CaseFile);
            setup.TestsRepository.UpdateTestCaseAsync(setup.Project.ProjectId, setup.Version.ToString(), Arg.Any<TestCase>())
                .Returns<Task<TestCase>>(_ => throw new HttpRequestException("remote rejected assignment", null, HttpStatusCode.Conflict));
            setup.Manager.Initialize(setup.Project, setup.Version);
            original.TestDataId = "new-source";

            var failure = await Assert.ThrowsAsync<TestCaseDataSourceAssignmentException>(async () =>
                await setup.Manager.AssignTestCaseDataSourceAsync(original));

            Assert.That(failure!.RemoteCommitUncertain, Is.False);
            Assert.That(await File.ReadAllBytesAsync(setup.CaseFile), Is.EqualTo(originalBytes));
            Assert.That(setup.Serializer.Deserialize<TestCase>(setup.CaseFile).TestDataId, Is.EqualTo("old-source"));
            await setup.TestsRepository.Received(1).UpdateTestCaseAsync(setup.Project.ProjectId,
                setup.Version.ToString(), Arg.Is<TestCase>(testCase => testCase.TestDataId == "new-source"));
        }
        finally
        {
            if (Directory.Exists(setup.Root)) Directory.Delete(setup.Root, recursive: true);
        }
    }

    [Test]
    public async Task SuccessfulRemoteAssignmentReportsLocalCachePublicationFailureAsCommitted()
    {
        var setup = CreateAssignmentPersistenceFixture("postcommit-assignment");
        try
        {
            var original = new TestCase
            {
                TestCaseId = "case-assignment",
                FixtureId = "fixture-parent",
                DisplayName = "Case",
                TestDataId = "old-source"
            };
            setup.Serializer.Serialize(setup.CaseFile, original);
            var originalBytes = await File.ReadAllBytesAsync(setup.CaseFile);
            setup.TestsRepository.UpdateTestCaseAsync(setup.Project.ProjectId, setup.Version.ToString(), Arg.Any<TestCase>())
                .Returns(call => Task.FromResult(call.Arg<TestCase>()));
            setup.Manager.Initialize(setup.Project, setup.Version);
            File.SetAttributes(setup.CaseFile, FileAttributes.ReadOnly);
            original.TestDataId = "new-source";

            var result = await setup.Manager.AssignTestCaseDataSourceAsync(original);

            Assert.That(result.RemoteCommitted, Is.True);
            Assert.That(result.Warning, Does.Contain("remote assignment committed"));
            Assert.That(await File.ReadAllBytesAsync(setup.CaseFile), Is.EqualTo(originalBytes));
        }
        finally
        {
            if (File.Exists(setup.CaseFile)) File.SetAttributes(setup.CaseFile, FileAttributes.Normal);
            if (Directory.Exists(setup.Root)) Directory.Delete(setup.Root, recursive: true);
        }
    }

    [Test]
    public async Task ScaffoldRecoveryRegistersLocallySavedCaseWhenFirstOnlineRegistrationFails()
    {
        var relativeDirectory = Path.Combine(".builds", "test-case-registration-recovery-" + Guid.NewGuid().ToString("N"));
        var absoluteDirectory = Path.Combine(Environment.CurrentDirectory, relativeDirectory);
        var settings = new ApplicationSettings
        {
            AutomationDirectory = relativeDirectory,
            IsOfflineMode = false
        };
        var project = new AutomationProject { ProjectId = "project-recovery", Name = "Recovery test project" };
        var version = new VersionInfo(new Version(1, 2));
        project.AvailableVersions.Add(version);
        var projectFileSystem = new ProjectFileSystem(new JsonSerializer(), settings);
        projectFileSystem.Initialize(project, version);
        var testRepository = Substitute.For<ITestsRepositoryClient>();
        var filesRepository = Substitute.For<IProjectFilesRepositoryClient>();
        var fixtureRepository = Substitute.For<IFixturesRepositoryClient>();
        var dataRepository = Substitute.For<ITestDataRepositoryClient>();
        var remoteCases = new Dictionary<string, TestCase>(StringComparer.Ordinal);
        var registrationAttempts = new List<string>();
        testRepository.GetByIdIfExistsAsync(project.ProjectId, version.ToString(), "case-retry")
            .Returns(_ => Task.FromResult(remoteCases.GetValueOrDefault("case-retry")));
        testRepository.AddTestCaseAsync(project.ProjectId, version.ToString(), Arg.Any<TestCase>())
            .Returns(call =>
            {
                var testCase = call.Arg<TestCase>();
                registrationAttempts.Add(testCase.TestCaseId);
                if (registrationAttempts.Count == 1)
                    throw new IOException("simulated registration failure");
                remoteCases[testCase.TestCaseId] = testCase;
                return Task.FromResult(testCase);
            });
        filesRepository.DownProjectDataFileIfExists(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>())
            .Returns(Task.FromResult<ProjectDataFile>(null!));
        filesRepository.AddProjectDataFile(Arg.Any<ProjectDataFile>(), Arg.Any<string>())
            .Returns(call =>
            {
                Assert.That(File.Exists(call.ArgAt<string>(1)), Is.True);
                return Task.CompletedTask;
            });

        var manager = new TestAndFixtureAndTestDataManager(new JsonSerializer(), filesRepository,
            fixtureRepository, testRepository, Substitute.For<IApplicationFileSystem>(), projectFileSystem,
            settings, dataRepository);
        manager.Initialize(project, version);
        var initialCase = new TestCase
        {
            TestCaseId = "case-retry",
            FixtureId = "fixture-parent",
            DisplayName = "Retried case"
        };

        try
        {
            await Assert.ThrowsAsync<IOException>(async () => await manager.EnsureTestCaseCreatedAsync(initialCase));
            var localCasePath = Path.Combine(projectFileSystem.TestCaseRepository, initialCase.FixtureId,
                initialCase.TestCaseId, $"{initialCase.TestCaseId}.test");
            Assert.That(File.Exists(localCasePath), Is.True, "the first attempt leaves a local recovery scaffold");

            var recoveredCase = await manager.EnsureTestCaseCreatedAsync(initialCase);
            var onlineReadback = await manager.GetTestCaseIfExistsAsync(initialCase.TestCaseId);

            Assert.That(registrationAttempts, Is.EqualTo(new[] { initialCase.TestCaseId, initialCase.TestCaseId }));
            Assert.That(recoveredCase.TestCaseId, Is.EqualTo(initialCase.TestCaseId));
            Assert.That(recoveredCase.FixtureId, Is.EqualTo(initialCase.FixtureId));
            Assert.That(onlineReadback, Is.Not.Null);
            Assert.That(onlineReadback!.TestCaseId, Is.EqualTo(initialCase.TestCaseId));
            Assert.That(onlineReadback.FixtureId, Is.EqualTo(initialCase.FixtureId));
        }
        finally
        {
            if (Directory.Exists(absoluteDirectory)) Directory.Delete(absoluteDirectory, recursive: true);
        }
    }

    [Test]
    public async Task ExactOptionalLookupTreatsOnlyNotFoundAsMissing()
    {
        var notFoundClient = CreateClient(HttpStatusCode.NotFound, "missing");
        var missing = await notFoundClient.GetByIdIfExistsAsync("project", "1.0", "missing-case");
        Assert.That(missing, Is.Null);

        var failedClient = CreateClient(HttpStatusCode.ServiceUnavailable, "temporarily unavailable");
        await Assert.ThrowsAsync<Exception>(async () =>
            await failedClient.GetByIdIfExistsAsync("project", "1.0", "case-1"));
    }

    private static TestsRepositoryClient CreateClient(HttpStatusCode status, string content)
    {
        var handler = new ResponseHandler(status, content);
        var httpClient = new HttpClient(handler);
        var restClient = new RestClient(httpClient, new RestClientOptions
        {
            BaseUrl = new Uri("http://persistence.test/")
        });
        var factory = Substitute.For<IRestClientFactory>();
        factory.GetOrCreateClient().Returns(restClient);
        return new TestsRepositoryClient(factory, new JsonSerializer());
    }

    private static (string Root, JsonSerializer Serializer, AutomationProject Project, VersionInfo Version,
        string CaseFile, TestAndFixtureAndTestDataManager Manager, ITestsRepositoryClient TestsRepository)
        CreateAssignmentPersistenceFixture(string name)
    {
        var root = Path.Combine(Path.GetTempPath(), "pixel-" + name + "-" + Guid.NewGuid().ToString("N"));
        var settings = new ApplicationSettings { AutomationDirectory = root, IsOfflineMode = false };
        var serializer = new JsonSerializer();
        var project = new AutomationProject { ProjectId = "project-assignment", Name = "Assignment project" };
        var version = new VersionInfo(new Version(1, 0));
        project.AvailableVersions.Add(version);
        var projectFileSystem = new ProjectFileSystem(serializer, settings);
        projectFileSystem.Initialize(project, version);
        var testsRepository = Substitute.For<ITestsRepositoryClient>();
        var manager = new TestAndFixtureAndTestDataManager(serializer,
            Substitute.For<IProjectFilesRepositoryClient>(), Substitute.For<IFixturesRepositoryClient>(),
            testsRepository, Substitute.For<IApplicationFileSystem>(), projectFileSystem, settings,
            Substitute.For<ITestDataRepositoryClient>());
        var testCase = new TestCase { TestCaseId = "case-assignment", FixtureId = "fixture-parent" };
        var caseFile = projectFileSystem.GetTestCaseFiles(testCase).TestFile;
        return (root, serializer, project, version, caseFile, manager, testsRepository);
    }

    private sealed class ResponseHandler(HttpStatusCode status, string content) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(status)
            {
                Content = new StringContent(content)
            });
    }
}
