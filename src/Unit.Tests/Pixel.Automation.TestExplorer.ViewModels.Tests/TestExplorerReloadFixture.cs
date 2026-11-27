using Caliburn.Micro;
using NSubstitute;
using NUnit.Framework;
using Pixel.Automation.Core;
using Pixel.Automation.Core.Components.TestCase;
using Pixel.Automation.Core.Interfaces;
using Pixel.Automation.Core.Models;
using Pixel.Automation.Core.TestData;
using Pixel.Automation.Editor.Core.Interfaces;
using Pixel.Persistence.Services.Client.Interfaces;
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace Pixel.Automation.TestExplorer.ViewModels.Tests;

[TestFixture]
public sealed class TestExplorerReloadFixture
{
    [Test]
    public async Task PersistedCaseChangesRefreshTheLiveExplorerWithoutReopening()
    {
        var eventAggregator = Substitute.For<IEventAggregator>();
        var windowManager = Substitute.For<IWindowManager>();
        var notifications = Substitute.For<Notifications.Wpf.Core.INotificationManager>();
        var platformProvider = Substitute.For<IPlatformProvider>();
        var projectManager = Substitute.For<IAutomationProjectManager>();
        var fileSystem = Substitute.For<IProjectFileSystem>();
        var componentViewBuilder = Substitute.For<IComponentViewBuilder>();
        var runner = Substitute.For<ITestRunner>();
        var referenceManager = Substitute.For<Pixel.Automation.Reference.Manager.Contracts.IReferenceManager>();
        projectManager.GetReferenceManager().Returns(referenceManager);

        var viewModel = new TestExplorerViewModel(eventAggregator, projectManager, fileSystem, runner,
            Substitute.For<IProjectAssetsDataManager>(), componentViewBuilder, windowManager, notifications,
            platformProvider, new ApplicationSettings());
        var fixture = new TestFixture { FixtureId = "fixture-live", DisplayName = "Parent" };
        var existingCase = new TestCase { TestCaseId = "case-live", FixtureId = fixture.FixtureId, DisplayName = "Before" };
        fixture.TestCases.Add(existingCase.TestCaseId);
        var fixtureViewModel = new TestFixtureViewModel(fixture);
        fixtureViewModel.ApplyPersistedCases(fixture, new[] { existingCase });
        viewModel.TestFixtures.Add(fixtureViewModel);
        var selectedCase = fixtureViewModel.Tests.Single();
        selectedCase.IsSelected = true;

        var updatedCase = new TestCase { TestCaseId = existingCase.TestCaseId, FixtureId = fixture.FixtureId, DisplayName = "After" };
        var createdCase = new TestCase { TestCaseId = "case-new", FixtureId = fixture.FixtureId, DisplayName = "Created" };
        var updatedFixture = new TestFixture { FixtureId = fixture.FixtureId, DisplayName = "Parent" };
        updatedFixture.TestCases.AddRange(new[] { existingCase.TestCaseId, createdCase.TestCaseId });
        var references = new ProjectReferences();
        references.Fixtures.Add(fixture.FixtureId);

        await viewModel.ApplyPersistedTestCaseChangesAsync(updatedFixture, new[] { updatedCase, createdCase }, references);
        Assert.That(fixtureViewModel.Tests.Select(testCase => testCase.TestCaseId),
            Is.EqualTo(new[] { "case-live", "case-new" }));
        Assert.That(selectedCase.DisplayName, Is.EqualTo("After"));
        Assert.That(selectedCase.IsSelected, Is.True);

        var finalFixture = new TestFixture { FixtureId = fixture.FixtureId, DisplayName = "Parent" };
        finalFixture.TestCases.Add(createdCase.TestCaseId);
        await viewModel.ApplyPersistedTestCaseChangesAsync(finalFixture, new[] { createdCase }, references);
        Assert.That(fixtureViewModel.Tests.Select(testCase => testCase.TestCaseId), Is.EqualTo(new[] { "case-new" }));
        Assert.That(fixtureViewModel.TestFixture.TestCases, Is.EqualTo(new[] { "case-new" }));
    }

    [Test]
    public async Task RefreshStagesFixtureAndCaseReadsBeforeReplacingVisibleState()
    {
        var root = Path.Combine(Path.GetTempPath(), "pixel-test-explorer-reload-" + Guid.NewGuid().ToString("N"));
        var fixtureDirectory = Path.Combine(root, "fixture-1");
        Directory.CreateDirectory(Path.Combine(fixtureDirectory, Constants.TestCasesDirectory, "case-1"));
        try
        {
            var eventAggregator = Substitute.For<IEventAggregator>();
            var windowManager = Substitute.For<IWindowManager>();
            var notifications = Substitute.For<Notifications.Wpf.Core.INotificationManager>();
            var platformProvider = Substitute.For<IPlatformProvider>();
            var projectManager = Substitute.For<IAutomationProjectManager>();
            var projectAssets = Substitute.For<IProjectAssetsDataManager>();
            var fileSystem = Substitute.For<IProjectFileSystem>();
            var componentViewBuilder = Substitute.For<IComponentViewBuilder>();
            var runner = Substitute.For<ITestRunner>();
            var referenceManager = Substitute.For<Pixel.Automation.Reference.Manager.Contracts.IReferenceManager>();
            var shouldFailFixtureRead = false;
            var persistedFixture = new TestFixture { FixtureId = "fixture-1", DisplayName = "Reloaded fixture", TestCases = { "case-1" } };
            var persistedCase = new TestCase { TestCaseId = "case-1", FixtureId = "fixture-1", DisplayName = "Reloaded case" };

            projectManager.GetReferenceManager().Returns(referenceManager);
            referenceManager.GetAllFixtures().Returns(new[] { "stale-fixture" });
            fileSystem.TestCaseRepository.Returns(root);
            projectAssets.DownloadAllFixturesAsync().Returns(Task.CompletedTask);
            projectAssets.DownloadAllTestsAsync().Returns(Task.CompletedTask);
            fileSystem.LoadFiles<TestFixture>(fixtureDirectory).Returns(_ => shouldFailFixtureRead
                ? throw new InvalidDataException("invalid fixture") : new[] { persistedFixture });
            fileSystem.LoadFiles<TestCase>(Path.Combine(fixtureDirectory, Constants.TestCasesDirectory, "case-1"))
                .Returns(new[] { persistedCase });

            var viewModel = new TestExplorerViewModel(eventAggregator, projectManager, fileSystem, runner, projectAssets,
                componentViewBuilder, windowManager, notifications, platformProvider, new ApplicationSettings());
            var oldFixture = new TestFixture { FixtureId = "old-fixture", DisplayName = "Previous fixture" };
            viewModel.TestFixtures.Add(new TestFixtureViewModel(oldFixture));

            var persistedReferences = new ProjectReferences();
            persistedReferences.Fixtures.Add("fixture-1");
            var stagedSnapshot = await viewModel.StageReloadFromDiskAsync(persistedReferences);
            await viewModel.CommitReloadFromDiskAsync(stagedSnapshot);
            Assert.That(viewModel.TestFixtures.Single().DisplayName, Is.EqualTo("Reloaded fixture"));
            Assert.That(viewModel.TestFixtures.Single().Tests.Single().DisplayName, Is.EqualTo("Reloaded case"));

            var committedFixture = viewModel.TestFixtures.Single();
            shouldFailFixtureRead = true;
            var failure = await Assert.ThrowsAsync<InvalidDataException>(async () => await viewModel.StageReloadFromDiskAsync(persistedReferences));
            Assert.That(failure!.Message, Does.Contain("invalid fixture"));
            Assert.That(viewModel.TestFixtures.Single(), Is.SameAs(committedFixture));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
