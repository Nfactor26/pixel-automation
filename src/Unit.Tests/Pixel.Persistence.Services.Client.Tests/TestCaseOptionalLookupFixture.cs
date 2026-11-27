using NSubstitute;
using NUnit.Framework;
using Pixel.Automation.Core.TestData;
using Pixel.Automation.Core;
using Pixel.Automation.Core.Models;
using Pixel.Automation.RunTime.Serialization;
using Pixel.Persistence.Services.Client;
using Pixel.Persistence.Services.Client.Interfaces;
using Pixel.Persistence.Services.Client.Models;
using RestSharp;
using System.Net;

namespace Pixel.Persistence.Services.Client.Tests;

[TestFixture]
public sealed class TestCaseOptionalLookupFixture
{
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

    private sealed class ResponseHandler(HttpStatusCode status, string content) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(status)
            {
                Content = new StringContent(content)
            });
    }
}
