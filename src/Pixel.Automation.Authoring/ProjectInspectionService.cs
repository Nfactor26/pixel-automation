using Pixel.Automation.Core;
using Pixel.Automation.Core.Components;
using Pixel.Automation.Core.Components.TestCase;
using Pixel.Automation.Core.Models;
using Pixel.Automation.Core.TestData;
using NativeSerializer = Pixel.Automation.Authoring.InstallationAwareNativeSerializer;

namespace Pixel.Automation.Authoring;

public sealed record InspectedControl(string ApplicationId, string ControlId, string? Version);
public sealed record InspectedLifecycleScope(bool Exists, bool HasSteps, IReadOnlyList<InspectedControl> Controls);
public sealed record InspectedCase(string Id, string Name, string? DataSourceId, string FixtureId, IReadOnlyList<InspectedControl> Controls);
public sealed record InspectedFixture(string Id, string Name, InspectedLifecycleScope SetupOnce,
    InspectedLifecycleScope SetupPerRow, InspectedLifecycleScope TeardownPerRow,
    InspectedLifecycleScope TeardownOnce, IReadOnlyList<InspectedCase> Cases);
public sealed record ProjectInspection(string ProjectId, string ProjectName, string Version, string Revision, IReadOnlyList<InspectedFixture> Fixtures,
    IReadOnlyList<InspectedDataSource> DataSources)
{
    public IReadOnlyList<InspectedControl> ControlPins { get; init; } = [];
}
public sealed record InspectedDataSource(string Id, string Name);

/// <summary>Reads one native project version without modifying its files.</summary>
public sealed class ProjectInspectionService
{
    public ProjectInspection Inspect(string projectDirectory, string version)
    {
        var serializer = new NativeSerializer();
        var root = Path.GetFullPath(projectDirectory);
        var projectFile = Directory.GetFiles(root, "*.atm", SearchOption.TopDirectoryOnly).Single();
        var project = serializer.Deserialize<AutomationProject>(projectFile);
        var selected = project.AvailableVersions.SingleOrDefault(item => item.ToString() == version)
            ?? throw new AuthoringException("PROJECT_VERSION_NOT_FOUND", $"Project version '{version}' was not found.");
        var versionRoot = Path.Combine(root, selected.ToString());
        ApplicationAuthoringService.ValidateNoLinks(root);
        var revision = ProjectAppendService.CalculateRevision(root, selected.ToString());
        var references = serializer.Deserialize<ProjectReferences>(Path.Combine(versionRoot, "References.ref"));
        var pins = references.ControlReferences.GroupBy(item => (item.ApplicationId, item.ControlId))
            .ToDictionary(group => group.Key, group => group.Select(item => item.Version?.ToString()).Distinct().SingleOrDefault());
        IReadOnlyList<InspectedControl> Controls(Entity entity) => entity.GetComponentsOfType<ControlEntity>(Pixel.Automation.Core.Enums.SearchScope.Descendants)
            .Select(control => new InspectedControl(control.ApplicationId, control.ControlId,
                pins.GetValueOrDefault((control.ApplicationId, control.ControlId)))).ToArray();

        var fixtures = references.Fixtures.Select(id =>
        {
            var fixtureBase = Path.Combine(versionRoot, "TestCases", id, id);
            var metadata = serializer.Deserialize<TestFixture>(fixtureBase + ".fixture");
            var tree = serializer.Deserialize<Entity>(fixtureBase + ".proc");
            var setup = tree.GetFirstComponentOfType<OneTimeSetUpEntity>(Pixel.Automation.Core.Enums.SearchScope.Children, false);
            var teardown = tree.GetFirstComponentOfType<OneTimeTearDownEntity>(Pixel.Automation.Core.Enums.SearchScope.Children, false);
            var setupPerRow = tree.GetFirstComponentOfType<SetUpEntity>(Pixel.Automation.Core.Enums.SearchScope.Children, false);
            var teardownPerRow = tree.GetFirstComponentOfType<TearDownEntity>(Pixel.Automation.Core.Enums.SearchScope.Children, false);
            var cases = metadata.TestCases.Select(caseId =>
            {
                var caseBase = Path.Combine(versionRoot, "TestCases", id, caseId, caseId);
                var item = serializer.Deserialize<TestCase>(caseBase + ".test");
                var caseTree = serializer.Deserialize<Entity>(caseBase + ".proc");
                return new InspectedCase(item.TestCaseId, item.DisplayName, item.TestDataId, item.FixtureId, Controls(caseTree));
            }).ToArray();
            return new InspectedFixture(metadata.FixtureId, metadata.DisplayName,
                Scope(setup), Scope(setupPerRow), Scope(teardownPerRow), Scope(teardown), cases);
        }).ToArray();
        var sources = references.TestDataSources.SelectMany(group => group.Collection).Distinct(StringComparer.Ordinal)
            .Select(id =>
            {
                var file = Path.Combine(versionRoot, "TestData", id + ".dat");
                var data = serializer.Deserialize<TestDataSource>(file);
                return new InspectedDataSource(id, data.Name);
            }).ToArray();
        return new ProjectInspection(project.ProjectId, project.Name, selected.ToString(), revision, fixtures, sources)
        {
            ControlPins = pins.Select(pin => new InspectedControl(pin.Key.ApplicationId, pin.Key.ControlId, pin.Value))
                .OrderBy(pin => pin.ApplicationId, StringComparer.Ordinal)
                .ThenBy(pin => pin.ControlId, StringComparer.Ordinal).ToArray()
        };

        InspectedLifecycleScope Scope(Entity? entity) => new(entity != null, entity != null && (entity.Entities.Any() || entity.Components.Count > 0),
            entity == null ? [] : Controls(entity));
    }

}
