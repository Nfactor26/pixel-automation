using System.Reflection;
using System.Runtime.Serialization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.CodeAnalysis.Scripting;
using Pixel.Automation.Core;
using Pixel.Automation.Core.Arguments;
using Pixel.Automation.Core.Attributes;
using Pixel.Automation.Core.Components;
using Pixel.Automation.Core.Components.Decisions;
using Pixel.Automation.Core.Components.Entities;
using Pixel.Automation.Core.Components.Loops;
using Pixel.Automation.Core.Components.Sequences;
using Pixel.Automation.Core.Components.TestCase;
using Pixel.Automation.Core.Interfaces;
using Pixel.Automation.Core.Models;
using Pixel.Automation.Core.TestData;
using Pixel.Automation.Web.Playwright.Components;
using Pixel.Automation.UIA.Components;
using NativeSerializer = Pixel.Automation.Authoring.InstallationAwareNativeSerializer;
using IComponent = Pixel.Automation.Core.Interfaces.IComponent;

namespace Pixel.Automation.Authoring;

/// <summary>Headless, deterministic construction of active Pixel projects. Does not execute test code.</summary>
public sealed class ProjectExporter
{
    private readonly NativeSerializer serializer = new();
    private readonly ComponentCatalog catalog = new();
    private AuthoringContext context = null!;
    private AutomationSpec spec = null!;
    private CompilationSession compiler = null!;
    private ProjectFileSystem filesystem = null!;
    private EntityManager manager = null!;
    private ProjectReferences references = null!;
    private AuthoringReport report = null!;
    private readonly HashSet<string> keys = new(StringComparer.Ordinal);
    private readonly List<ControlResource> usedControls = [];
    private string working = "";
    private HashSet<string>? appendProtectedFiles;
    private HashSet<string>? updateWritableFiles;
    private string? identityScope;
    private string? originScope;
    private string? originFixture;
    private string? originCase;

    public AuthoringReport Export(AutomationSpec specification, AuthoringContext resources, string destination)
    {
        return Process(specification, resources, destination, publish: true, scaffold: false);
    }

    /// <summary>Creates a valid native project root and application pool without registering fixtures or tests.</summary>
    public AuthoringReport Scaffold(AutomationSpec specification, AuthoringContext resources, string destination)
    {
        return Process(specification, resources, destination, publish: true, scaffold: true);
    }

    public AuthoringReport Validate(AutomationSpec specification, AuthoringContext resources)
    {
        var temp = Path.Combine(Path.GetTempPath(), "pixel-authoring-validation-" + Guid.NewGuid().ToString("N"));
        return Process(specification, resources, temp, publish: false, scaffold: false);
    }

    /// <summary>Appends the single requested fixture's data and tests to a disposable native project copy.</summary>
    internal void BuildAppendArtifacts(AutomationSpec appendSpec, AuthoringContext resources,
        string stagedProjectDirectory, string version, string? existingFixtureId, bool allowEmptyFixture = false,
        IReadOnlyDictionary<string, string>? existingDataSourceIds = null)
    {
        report = new AuthoringReport(); context = resources;
        keys.Clear(); usedControls.Clear();
        context.ValidateWorkspaceBoundary();
        if (appendSpec.SchemaVersion != 1)
            throw new AuthoringException("SCHEMA_VERSION", $"Unsupported append schema version {appendSpec.SchemaVersion}.");
        var nativeProjectRoot = Path.GetFullPath(stagedProjectDirectory);
        var projectFile = Directory.GetFiles(nativeProjectRoot, "*.atm").Single();
        var projectDirectory = Path.GetDirectoryName(projectFile)!;
        var project = serializer.Deserialize<AutomationProject>(projectFile);
        var versionInfo = project.AvailableVersions.SingleOrDefault(v => v.ToString() == version)
            ?? throw new AuthoringException("APPEND_VERSION", $"Project has no version '{version}'.");
        var versionDirectory = Path.Combine(projectDirectory, version);
        if (!Directory.Exists(versionDirectory)) throw new AuthoringException("APPEND_VERSION", $"Native version directory is missing: {versionDirectory}");
        // Stable project identity comes from the native project. The request supplies only the new fixture content.
        if (appendSpec.Fixtures.Count != 1 || appendSpec.Fixtures[0].Tests == null ||
            (!allowEmptyFixture && appendSpec.Fixtures[0].Tests.Count == 0))
            throw new AuthoringException("APPEND_SHAPE", "Append requires exactly one fixture with at least one test.");
        if (appendSpec.DataModels.Count != 0 || !string.IsNullOrWhiteSpace(appendSpec.Initialization) ||
            appendSpec.Setup.Count != 0 || appendSpec.Teardown.Count != 0)
            throw new AuthoringException("APPEND_PROJECT_EDIT", "Append requests cannot change project data models, initialization, setup, or teardown.");
        spec = AutomationSpecDefaults.WithDefaults(appendSpec);
        spec.Name = project.Name; spec.Namespace = project.Namespace; spec.Version = version;
        spec.DataModels = Directory.GetFiles(Path.Combine(versionDirectory, "DataModel"), "*.cs")
            .ToDictionary(path => Path.GetFileName(path), File.ReadAllText, StringComparer.Ordinal);
        using var compilation = new CompilationSession(spec);
        compiler = compilation;
        working = versionDirectory;
        var manifest = new NativeReferenceManifest(Path.Combine(versionDirectory, "References.ref"), serializer);
        references = manifest.References;
        PluginScriptDependencies.ValidateExistingProject(spec, context, references);
        var procFile = Path.Combine(versionDirectory, "Automation.proc");
        var root = serializer.Deserialize<Entity>(procFile);
        filesystem = new ProjectFileSystem(serializer, new ApplicationSettings { AutomationDirectory = Path.GetDirectoryName(nativeProjectRoot)! });
        filesystem.Initialize(project, versionInfo);
        manager = new EntityManager(new ExportServices(serializer)); manager.SetCurrentFileSystem(filesystem); manager.RootEntity = root;

        var protectedFiles = Directory.GetFiles(versionDirectory, "*", SearchOption.AllDirectories).ToHashSet(StringComparer.OrdinalIgnoreCase);
        // Every generated write is new. Fail before mutating the staged copy if deterministic IDs collide with native files.
        appendProtectedFiles = protectedFiles;
        if (existingFixtureId != null && !references.Fixtures.Contains(existingFixtureId, StringComparer.Ordinal))
            throw new AuthoringException("FIXTURE_NOT_FOUND", $"Fixture '{existingFixtureId}' is not registered in this project version.");
        (TestFixture Metadata, Entity Entity)? existing = existingFixtureId == null ? null : LoadAppendFixture(existingFixtureId);
        if (existingFixtureId == null && references.Fixtures.Any(id => id == Id("fixture/" + spec.Fixtures[0].Key)))
            throw new AuthoringException("FIXTURE_COLLISION", "Generated fixture ID already exists in the native project.");
        var liveApplicationIds = root.GetComponentsOfType<IApplicationEntity>(Pixel.Automation.Core.Enums.SearchScope.Descendants)
            .Select(application => application.ApplicationId).ToHashSet(StringComparer.Ordinal);
        foreach (var alias in spec.Applications)
        {
            var application = context.Application(alias);
            if (!liveApplicationIds.Contains(application.Id))
                throw new AuthoringException("APPEND_APPLICATION_NOT_REGISTERED", $"Application alias '{alias}' resolves to '{application.Id}', which is not registered in the live project application pool.");
        }
        var defaultSource = spec.DataSources.Single(AutomationSpecDefaults.IsCanonicalEmptyDataSource);
        var defaultRequested = spec.Fixtures[0].Tests.Any(test => test.DataSource == defaultSource.Key);
        var nativeDefaultId = defaultRequested ? FindAppendDefaultSource(defaultSource) : null;
        spec.DataSources = spec.DataSources.Where(source => !AutomationSpecDefaults.IsCanonicalEmptyDataSource(source) ||
            (defaultRequested && nativeDefaultId == null)).ToList();
        var sources = BuildDataSources();
        if (existingDataSourceIds != null)
        {
            var registeredIds = references.TestDataSources.SelectMany(item => item.Collection).ToHashSet(StringComparer.Ordinal);
            foreach (var (key, id) in existingDataSourceIds)
            {
                if (!registeredIds.Contains(id))
                    throw new AuthoringException("DATA_SOURCE_NOT_FOUND", $"Data source '{id}' is not registered in this project version.");
                var dataPath = ResolveInVersion("TestData/" + id + ".dat");
                if (!File.Exists(dataPath))
                    throw new AuthoringException("DATA_SOURCE_NOT_FOUND", $"Registered data source '{id}' has no native metadata at '{dataPath}'.");
                var data = serializer.Deserialize<TestDataSource>(dataPath);
                var targetType = data.MetaData?.TargetTypeName;
                if (string.IsNullOrWhiteSpace(targetType))
                    throw new AuthoringException("DATA_SOURCE_INVALID", $"Registered data source '{id}' has no target row type.");
                if (sources.ContainsKey(key))
                    throw new AuthoringException("APPEND_COLLISION", $"Append source key '{key}' is both newly defined and bound to an existing source.");
                sources.Add(key, (null!, id, compiler.ResolveType(targetType)));
            }
        }
        if (nativeDefaultId != null)
            sources.Add(defaultSource.Key, (defaultSource, nativeDefaultId, compiler.ResolveType(defaultSource.RowType)));
        if (existing == null) BuildFixture(spec.Fixtures[0], NextFixtureOrder(), sources);
        else AppendTests(existing.Value.Metadata, existing.Value.Entity, spec.Fixtures[0], sources);
        manifest.SaveAppends();
        PersistScenarioProvenance(versionDirectory);
    }

    /// <summary>Rebuilds one existing native test in place on a staged project copy.</summary>
    internal void BuildUpdateArtifacts(AutomationSpec request, AuthoringContext resources,
        string stagedProjectDirectory, string version, string fixtureId, string testId,
        IReadOnlyDictionary<string, string>? existingDataSourceIds = null,
        IReadOnlyCollection<string>? approvedCaseScriptReplacements = null)
    {
        report = new AuthoringReport(); context = resources;
        keys.Clear(); usedControls.Clear();
        context.ValidateWorkspaceBoundary();
        if (request.SchemaVersion != 1)
            throw new AuthoringException("SCHEMA_VERSION", $"Unsupported update schema version {request.SchemaVersion}.");
        if (!Guid.TryParseExact(fixtureId, "D", out _) || !Guid.TryParseExact(testId, "D", out _))
            throw new AuthoringException("UPDATE_ID_INVALID", "Fixture and test IDs must be native GUIDs.");
        var nativeProjectRoot = Path.GetFullPath(stagedProjectDirectory);
        var projectFile = Directory.GetFiles(nativeProjectRoot, "*.atm").Single();
        var projectDirectory = Path.GetDirectoryName(projectFile)!;
        var project = serializer.Deserialize<AutomationProject>(projectFile);
        var versionInfo = project.AvailableVersions.SingleOrDefault(v => v.ToString() == version)
            ?? throw new AuthoringException("UPDATE_VERSION", $"Project has no version '{version}'.");
        var versionDirectory = Path.Combine(projectDirectory, version);
        if (!Directory.Exists(versionDirectory)) throw new AuthoringException("UPDATE_VERSION", $"Native version directory is missing: {versionDirectory}");
        if (request.Fixtures.Count != 1 || request.Fixtures[0].Tests.Count != 1)
            throw new AuthoringException("UPDATE_SHAPE", "An update requires exactly one fixture containing exactly one test.");
        if (request.DataModels.Count != 0 || !string.IsNullOrWhiteSpace(request.Initialization) ||
            request.Setup.Count != 0 || request.Teardown.Count != 0)
            throw new AuthoringException("UPDATE_PROJECT_EDIT", "A test update cannot change project data models, initialization, setup, or teardown.");
        var fixtureSpec = request.Fixtures[0];
        if (!string.IsNullOrWhiteSpace(fixtureSpec.Initialization) || fixtureSpec.OneTimeSetup.Count != 0 ||
            fixtureSpec.OneTimeTeardown.Count != 0 || fixtureSpec.Setup.Count != 0 || fixtureSpec.Teardown.Count != 0)
            throw new AuthoringException("UPDATE_FIXTURE_EDIT", "A test update cannot change fixture initialization or lifecycle steps.");

        spec = AutomationSpecDefaults.WithDefaults(request);
        spec.Name = project.Name; spec.Namespace = project.Namespace; spec.Version = version;
        spec.DataModels = Directory.GetFiles(Path.Combine(versionDirectory, "DataModel"), "*.cs")
            .ToDictionary(path => Path.GetFileName(path), File.ReadAllText, StringComparer.Ordinal);
        using var compilation = new CompilationSession(spec);
        compiler = compilation;
        working = versionDirectory;
        var manifest = new NativeReferenceManifest(Path.Combine(versionDirectory, "References.ref"), serializer);
        references = manifest.References;
        PluginScriptDependencies.ValidateExistingProject(spec, context, references);
        var root = serializer.Deserialize<Entity>(Path.Combine(versionDirectory, "Automation.proc"));
        filesystem = new ProjectFileSystem(serializer, new ApplicationSettings { AutomationDirectory = Path.GetDirectoryName(nativeProjectRoot)! });
        filesystem.Initialize(project, versionInfo);
        manager = new EntityManager(new ExportServices(serializer)); manager.SetCurrentFileSystem(filesystem); manager.RootEntity = root;

        if (!references.Fixtures.Contains(fixtureId, StringComparer.Ordinal))
            throw new AuthoringException("FIXTURE_NOT_FOUND", $"Fixture '{fixtureId}' is not registered in this project version.");
        var fixtureDirectory = Path.Combine(working, "TestCases", fixtureId);
        var fixtureMetadataFile = Path.Combine(fixtureDirectory, fixtureId + ".fixture");
        var fixtureEntityFile = Path.Combine(fixtureDirectory, fixtureId + ".proc");
        if (!File.Exists(fixtureMetadataFile) || !File.Exists(fixtureEntityFile))
            throw new AuthoringException("FIXTURE_INVALID", $"Fixture '{fixtureId}' is missing its native metadata or process file.");
        var fixtureMetadata = serializer.Deserialize<TestFixture>(fixtureMetadataFile);
        if (fixtureMetadata.FixtureId != fixtureId || !fixtureMetadata.TestCases.Contains(testId, StringComparer.Ordinal))
            throw new AuthoringException("TEST_NOT_FOUND", $"Test '{testId}' is not a member of fixture '{fixtureId}'.");
        var testDirectory = Path.Combine(fixtureDirectory, testId);
        var testMetadataFile = Path.Combine(testDirectory, testId + ".test");
        var testProcessFile = Path.Combine(testDirectory, testId + ".proc");
        if (!File.Exists(testMetadataFile) || !File.Exists(testProcessFile))
            throw new AuthoringException("TEST_INVALID", $"Test '{testId}' is missing its native metadata or process file.");
        var testMetadata = serializer.Deserialize<TestCase>(testMetadataFile);
        if (testMetadata.TestCaseId != testId || testMetadata.FixtureId != fixtureId)
            throw new AuthoringException("TEST_INVALID", $"Test '{testId}' metadata does not match its native membership.");
        var oldTestEntity = serializer.Deserialize<Entity>(testProcessFile);

        var liveApplicationIds = root.GetComponentsOfType<IApplicationEntity>(Pixel.Automation.Core.Enums.SearchScope.Descendants)
            .Select(application => application.ApplicationId).ToHashSet(StringComparer.Ordinal);
        foreach (var alias in spec.Applications)
        {
            var application = context.Application(alias);
            if (!liveApplicationIds.Contains(application.Id))
                throw new AuthoringException("UPDATE_APPLICATION_NOT_REGISTERED", $"Application alias '{alias}' resolves to '{application.Id}', which is not registered in the live project application pool.");
        }

        appendProtectedFiles = Directory.GetFiles(versionDirectory, "*", SearchOption.AllDirectories)
            .Select(Path.GetFullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        updateWritableFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            Path.GetFullPath(testMetadataFile), Path.GetFullPath(testProcessFile)
        };
        if (approvedCaseScriptReplacements != null)
        {
            var caseRoot = Path.GetFullPath(testDirectory) + Path.DirectorySeparatorChar;
            foreach (var approvedScript in approvedCaseScriptReplacements)
            {
                var fullPath = Path.GetFullPath(approvedScript);
                if (!fullPath.StartsWith(caseRoot, StringComparison.OrdinalIgnoreCase) || !File.Exists(fullPath))
                    throw new AuthoringException("UPDATE_SCRIPT_REPLACEMENT_INVALID",
                        $"Approved script replacement '{approvedScript}' must name an existing script within the selected case directory.");
                updateWritableFiles.Add(fullPath);
            }
        }
        identityScope = testId;
        var testSpec = spec.Fixtures[0].Tests[0];
        var fixtureScriptFile = ResolveInVersion(fixtureMetadata.ScriptFile);
        if (!File.Exists(fixtureScriptFile)) throw new AuthoringException("FIXTURE_INVALID", "Existing fixture initialization script is missing.");
        var fixtureInitialization = File.ReadAllText(fixtureScriptFile);

        var sourceSpecs = spec.DataSources.Where(source => !AutomationSpecDefaults.IsCanonicalEmptyDataSource(source)).ToList();
        if (sourceSpecs.Count > 1)
            throw new AuthoringException("UPDATE_DATA_SOURCE_SHAPE", "An update may add at most one explicit data source.");
        (string Id, Type Type) source;
        if (string.IsNullOrWhiteSpace(testSpec.DataSource))
        {
            if (sourceSpecs.Count != 0)
                throw new AuthoringException("UPDATE_DATA_SOURCE_AMBIGUOUS", "Leave dataSource blank to reuse the existing test source, or name the new explicit source.");
            var dataPath = ResolveInVersion($"TestData/{testMetadata.TestDataId}.dat");
            if (!File.Exists(dataPath))
                throw new AuthoringException("TEST_DATA_INVALID", $"Test '{testId}' has no existing data source. Supply a new explicit source.");
            var existingData = serializer.Deserialize<TestDataSource>(dataPath);
            if (existingData.DataSourceId != testMetadata.TestDataId || existingData.IsDeleted)
                throw new AuthoringException("TEST_DATA_INVALID", $"Test '{testId}' references missing or deleted test data.");
            source = (existingData.DataSourceId, compiler.ResolveType(existingData.MetaData.TargetTypeName));
        }
        else if (existingDataSourceIds != null && existingDataSourceIds.TryGetValue(testSpec.DataSource, out var registeredId))
        {
            if (!references.TestDataSources.SelectMany(group => group.Collection).Contains(registeredId, StringComparer.Ordinal))
                throw new AuthoringException("UPDATE_DATA_SOURCE_NOT_FOUND", $"Registered data source '{registeredId}' is not listed in the project references.");
            var dataPath = ResolveInVersion($"TestData/{registeredId}.dat");
            if (!File.Exists(dataPath))
                throw new AuthoringException("UPDATE_DATA_SOURCE_NOT_FOUND", $"Registered data source '{registeredId}' has no native metadata.");
            var existingData = serializer.Deserialize<TestDataSource>(dataPath);
            if (existingData.DataSourceId != registeredId || existingData.IsDeleted)
                throw new AuthoringException("UPDATE_DATA_SOURCE_NOT_FOUND", $"Registered data source '{registeredId}' is missing or deleted.");
            source = (registeredId, compiler.ResolveType(existingData.MetaData.TargetTypeName));
        }
        else
        {
            if (sourceSpecs.Count != 1 || sourceSpecs[0].Key != testSpec.DataSource)
                throw new AuthoringException("UPDATE_DATA_SOURCE_NOT_FOUND", "A named update dataSource must match the single new explicit data source in the request.");
            spec.DataSources = sourceSpecs;
            var generated = BuildDataSources()[testSpec.DataSource];
            source = (generated.Id, generated.Type);
        }

        var displayName = string.IsNullOrWhiteSpace(testSpec.Name) ? testMetadata.DisplayName : testSpec.Name;
        var entity = new TestCaseEntity { Tag = oldTestEntity.Tag, Name = displayName, EntityManager = manager,
            Parent = serializer.Deserialize<Entity>(fixtureEntityFile) };
        typeof(Component).GetProperty(nameof(Component.Id))!.SetValue(entity, oldTestEntity.Id);
        var script = compiler.Start(source.Type, fixtureInitialization);
        script = compiler.Continue(script, testSpec.Initialization);
        testMetadata.DisplayName = displayName;
        testMetadata.TestDataId = source.Id;
        var oldInitialization = ResolveInVersion(testMetadata.ScriptFile);
        if (!File.Exists(oldInitialization) || File.ReadAllText(oldInitialization) != testSpec.Initialization)
        {
            testMetadata.ScriptFile = $"TestCases/{fixtureId}/{testId}/init-{Id(ContentKey("initialization", testSpec.Initialization))}.csx";
            Write(testMetadata.ScriptFile, testSpec.Initialization);
        }
        usedControls.Clear();
        BuildOwnedSteps(entity, testSpec.Steps, script, "testExecution", fixtureId, testId);
        testMetadata.ControlsUsed.Clear();
        testMetadata.ControlsUsed.AddRange(Usage());
        Save($"TestCases/{fixtureId}/{testId}/{testId}.test", testMetadata);
        Save<Entity>($"TestCases/{fixtureId}/{testId}/{testId}.proc", entity);
        manifest.SaveAppends();
        PersistScenarioProvenance(versionDirectory, testId);
        appendProtectedFiles = null; updateWritableFiles = null;
        identityScope = null;
    }

    private string? FindAppendDefaultSource(DataSourceSpec canonical)
    {
        foreach (var id in references.TestDataSources.SelectMany(group => group.Collection))
        {
            var dataPath = ResolveInVersion($"TestData/{id}.dat");
            var scriptPath = ResolveInVersion($"TestData/{id}.csx");
            if (!File.Exists(dataPath) || !File.Exists(scriptPath)) continue;
            var source = serializer.Deserialize<TestDataSource>(dataPath);
            if (source.DataSourceId != id || source.Name != canonical.Name || source.IsDeleted ||
                source.DataSource != DataSource.Code || source.ScriptFile != $"TestData/{id}.csx" ||
                source.MetaData?.GetType() != typeof(DataSourceConfiguration)) continue;
            var script = NormalizeLineEndings(File.ReadAllText(scriptPath));
            if ((source.MetaData.TargetTypeName == canonical.RowType && script == NormalizeLineEndings(canonical.Code)) ||
                (source.MetaData.TargetTypeName == "EmptyModel" && script == DesignerEmptySourceScript))
                return id;
        }
        return null;
    }

    private (TestFixture Metadata, Entity Entity) LoadAppendFixture(string fixtureId)
    {
        var directory = Path.Combine(working, "TestCases", fixtureId);
        var metaFile = Path.Combine(directory, fixtureId + ".fixture");
        var entityFile = Path.Combine(directory, fixtureId + ".proc");
        if (!File.Exists(metaFile) || !File.Exists(entityFile)) throw new AuthoringException("FIXTURE_INVALID", $"Fixture '{fixtureId}' is missing its native metadata or process file.");
        var metadata = serializer.Deserialize<TestFixture>(metaFile);
        if (!string.Equals(metadata.FixtureId, fixtureId, StringComparison.Ordinal))
            throw new AuthoringException("FIXTURE_INVALID", $"Fixture metadata ID does not match requested ID '{fixtureId}'.");
        return (metadata, serializer.Deserialize<Entity>(entityFile));
    }

    private void AppendTests(TestFixture metadata, Entity entity, FixtureSpec fixture,
        Dictionary<string, (DataSourceSpec Spec, string Id, Type Type)> sources)
    {
        if (!string.IsNullOrWhiteSpace(fixture.Initialization) || fixture.OneTimeSetup.Count != 0 ||
            fixture.OneTimeTeardown.Count != 0 || fixture.Setup.Count != 0 || fixture.Teardown.Count != 0)
            throw new AuthoringException("APPEND_FIXTURE_EDIT", "Appending tests to an existing fixture cannot change its initialization or lifecycle steps.");
        // Continue the live fixture script so existing user initialization remains in scope.
        var fixtureScriptPath = ResolveInVersion(metadata.ScriptFile);
        if (!File.Exists(fixtureScriptPath)) throw new AuthoringException("FIXTURE_INVALID", "Existing fixture initialization script is missing.");
        var initialization = File.ReadAllText(fixtureScriptPath);
        var nextOrder = metadata.TestCases.Select(id =>
        {
            var file = ResolveInVersion($"TestCases/{metadata.FixtureId}/{id}/{id}.test");
            return File.Exists(file) ? serializer.Deserialize<TestCase>(file).Order : 0;
        }).DefaultIfEmpty(0).Max();
        BuildTests(fixture.Tests, metadata, entity, initialization, nextOrder, sources);
        // Metadata is the registration index and must be updated; fixture process and script remain untouched.
        serializer.Serialize(Path.Combine(working, "TestCases", metadata.FixtureId, metadata.FixtureId + ".fixture"), metadata);
    }

    private string ResolveInVersion(string relative)
    {
        if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative) || relative.Contains(':') ||
            relative.Split('/', '\\').Any(part => part == ".."))
            throw new AuthoringException("ARTIFACT_PATH", "Native artifact paths must remain inside the selected project version.");
        var path = Path.GetFullPath(Path.Combine(working, relative.Replace('/', Path.DirectorySeparatorChar)));
        var root = Path.GetFullPath(working).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            throw new AuthoringException("ARTIFACT_PATH", "Native artifact paths must remain inside the selected project version.");
        return path;
    }

    private int NextFixtureOrder() => references.Fixtures.Select(id =>
    {
        var path = ResolveInVersion($"TestCases/{id}/{id}.fixture");
        return File.Exists(path) ? serializer.Deserialize<TestFixture>(path).Order : 0;
    }).DefaultIfEmpty(0).Max() + 1;

    private AuthoringReport Process(AutomationSpec specification, AuthoringContext resources, string destination, bool publish, bool scaffold)
    {
        report = new(); context = resources;
        keys.Clear(); usedControls.Clear();
        var target = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destination));
        var stage = target + ".staging-" + Guid.NewGuid().ToString("N");
        try
        {
            if (scaffold && specification.DataSources.Any(source => !AutomationSpecDefaults.IsCanonicalEmptyDataSource(source)))
                throw new AuthoringException("SCAFFOLD_TEST_DATA", "Scaffolds cannot contain explicit test data sources; remove dataSources and add fixtures with export.", property: "dataSources");
            spec = AutomationSpecDefaults.WithDefaults(specification);
            references = CreateProjectReferences(scaffold);
            if (scaffold && Directory.Exists(target))
            {
                ReuseScaffold(target);
                return report;
            }
            if (File.Exists(target) || Directory.Exists(target))
                throw new AuthoringException("OUTPUT_EXISTS", "Choose a new output directory; existing projects are never overwritten.");
            ValidateHeader(scaffold);
            using var compilation = new CompilationSession(spec);
            compiler = compilation;
            var processType = compiler.ResolveType(spec.Namespace + ".ProcessDataModel");
            if (processType.GetConstructor(Type.EmptyTypes) == null)
                throw new AuthoringException("MODEL_CONSTRUCTOR", "ProcessDataModel requires a public parameterless constructor.");
            Directory.CreateDirectory(stage);
            var project = new AutomationProject
            {
                ProjectId = Id("project"), Name = spec.Name, Namespace = spec.Namespace
            };
            var version = new VersionInfo(Version.Parse(spec.Version));
            project.AvailableVersions.Add(version);
            filesystem = new ProjectFileSystem(serializer, new ApplicationSettings
            {
                AutomationDirectory = Path.Combine(stage, "Automations"), IsOfflineMode = true
            });
            filesystem.Initialize(project, version);
            working = filesystem.WorkingDirectory;
            manager = new EntityManager(new ExportServices(serializer));
            manager.SetCurrentFileSystem(filesystem);
            var root = new ProcessRootEntity(); SetId(root, "root");
            manager.RootEntity = root;
            foreach (var model in spec.DataModels)
                Write("DataModel/" + model.Key, model.Value);
            var initialization = spec.Initialization;
            var initTree = Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText(initialization, new Microsoft.CodeAnalysis.CSharp.CSharpParseOptions(kind: Microsoft.CodeAnalysis.SourceCodeKind.Script));
            if (!initTree.GetRoot().DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.MethodDeclarationSyntax>().Any(m => m.Identifier.ValueText == "InitializeDefault"))
                initialization += "\nvoid InitializeDefault() { }\n";
            var processScript = compiler.Start(processType, initialization);
            compiler.Continue(processScript, "InitializeDefault();");
            Write("Scripts/InitializeEnvironment.csx", initialization);
            BuildApplications(root);
            var setup = Add(root, new OneTimeSetUpEntity());
            var teardown = Add(root, new OneTimeTearDownEntity());
            BuildOwnedSteps(setup, spec.Setup, processScript, "environmentSetup");
            BuildOwnedSteps(teardown, spec.Teardown, processScript, "environmentTeardown");
            var sources = scaffold
                ? new Dictionary<string, (DataSourceSpec Spec, string Id, Type Type)>(StringComparer.Ordinal)
                : BuildDataSources();
            var index = 0;
            foreach (var fixture in spec.Fixtures) BuildFixture(fixture, ++index, sources);
            if (!scaffold)
            {
                var caseBindings = new Dictionary<string, AuthoringCaseBinding>(StringComparer.Ordinal);
                foreach (var fixture in spec.Fixtures)
                {
                    var fixtureId = Id("fixture/" + fixture.Key);
                    foreach (var test in fixture.Tests)
                    {
                        if (string.IsNullOrWhiteSpace(test.Key)) continue;
                        caseBindings[test.Key] = new(fixtureId, Id("test/" + test.Key), "", "", "", spec.ScenarioChecks);
                    }
                }
                if (caseBindings.Count > 0)
                    SpecJson.Write(Path.Combine(working, "Temp", ".pixel-authoring-cases.json"), caseBindings);
            }
            serializer.Serialize(filesystem.ProjectFile, project);
            serializer.Serialize<Entity>(filesystem.ProcessFile, root);
            serializer.Serialize(filesystem.ReferencesFile, references);
            if (scaffold) SpecJson.Write(Path.Combine(working, "Temp", "automation-spec.json"), spec);
            PersistScenarioProvenance(working);
            VerifyNative(Path.GetDirectoryName(filesystem.ProjectFile)!, context);
            report.ProjectState = NativeProjectVerifier.ClassifyProject(Path.GetDirectoryName(filesystem.ProjectFile)!) ;
            if (publish)
            {
                var projectRelative = Path.GetRelativePath(stage, filesystem.ProjectFile);
                Directory.Move(stage, target);
                report.ProjectFile = Path.Combine(target, projectRelative);
            }
        }
        catch (AuthoringException ex) { report.Diagnostics.Add(ex.Diagnostic); }
        catch (Exception ex)
        {
            report.Diagnostics.Add(new("AUTHORING_FAILURE", "authoring", ex.GetBaseException().Message));
        }
        finally
        {
            // stage is constructed locally from the supplied output plus a unique suffix.
            if (Directory.Exists(stage)) Directory.Delete(stage, true);
        }
        return report;
    }

    private void ReuseScaffold(string target)
    {
        ValidateHeader(scaffold: true);
        var projects = Directory.GetFiles(target, "*.atm", SearchOption.AllDirectories);
        if (projects.Length != 1)
            throw new AuthoringException("OUTPUT_EXISTS", "The scaffold destination already exists and does not contain exactly one native Pixel project.");
        var projectFile = projects[0];
        var projectDirectory = Path.GetDirectoryName(projectFile)!;
        var project = serializer.Deserialize<AutomationProject>(projectFile);
        var expectedId = Id("project");
        var expectedProjectDirectory = Path.Combine(target, "Automations", project.ProjectId);
        var expectedProjectFile = Path.Combine(expectedProjectDirectory, project.ProjectId + ".atm");
        if (!string.Equals(project.ProjectId, expectedId, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(Path.GetFullPath(projectDirectory), Path.GetFullPath(expectedProjectDirectory), StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(Path.GetFullPath(projectFile), Path.GetFullPath(expectedProjectFile), StringComparison.OrdinalIgnoreCase))
            throw new AuthoringException("SCAFFOLD_IDENTITY_MISMATCH", $"Existing scaffold project ID, native directory, and .atm filename must match requested project ID '{expectedId}' at '{expectedProjectFile}'.");
        if (project.AvailableVersions.Count != 1)
            throw new AuthoringException("SCAFFOLD_VERSION", "The existing scaffold must contain exactly one project version.");
        var version = project.AvailableVersions[0].ToString();
        var versionDirectory = Path.Combine(projectDirectory, version);
        if (!string.Equals(version, spec.Version, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(Path.GetFileName(versionDirectory), version, StringComparison.OrdinalIgnoreCase))
            throw new AuthoringException("SCAFFOLD_VERSION_MISMATCH", $"Existing scaffold version '{version}' does not match requested version '{spec.Version}'.");
        var savedSpecPath = Path.Combine(versionDirectory, "Temp", "automation-spec.json");
        if (!File.Exists(savedSpecPath)) savedSpecPath = Path.Combine(target, "automation-spec.json");
        if (!File.Exists(savedSpecPath))
            throw new AuthoringException("OUTPUT_EXISTS", "The existing project was not created as an authoring scaffold.");
        var savedSpec = SpecJson.Read<AutomationSpec>(savedSpecPath);
        var requestedSpec = AutomationSpecDefaults.WithDefaults(spec);
        if (!string.Equals(JsonSerializer.Serialize(savedSpec, SpecJson.Options), JsonSerializer.Serialize(requestedSpec, SpecJson.Options), StringComparison.Ordinal))
            throw new AuthoringException("OUTPUT_EXISTS", "The scaffold destination belongs to a different request; existing projects are never overwritten.");
        VerifyNative(projectDirectory, context);
        var references = serializer.Deserialize<ProjectReferences>(Path.Combine(versionDirectory, "References.ref"));
        if (references.Fixtures.Count != 0)
            throw new AuthoringException("OUTPUT_EXISTS", "The destination contains a project with fixtures, not an empty scaffold.");
        ValidateScaffoldDataSources(versionDirectory, references);
        var expectedEditorReferences = this.references.EditorReferences;
        if (!references.EditorReferences.Equals(expectedEditorReferences))
            throw new AuthoringException("SCAFFOLD_REFERENCES_MISMATCH",
                "The existing scaffold's EditorReferences do not match the selected runtime and application profile. Create a new scaffold or repair its References.ref before retrying.");
        var process = serializer.Deserialize<Entity>(Path.Combine(versionDirectory, "Automation.proc"));
        var registeredApplications = process.GetComponentsOfType<IApplicationEntity>(Pixel.Automation.Core.Enums.SearchScope.Descendants)
            .Select(application => application.ApplicationId).OrderBy(id => id, StringComparer.Ordinal).ToArray();
        var requestedApplications = spec.Applications.Select(alias =>
        {
            var resource = context.Application(alias);
            if (!File.Exists(resource.File))
                throw new AuthoringException("APPLICATION_NOT_FOUND", $"Native application file for '{alias}' is missing: {resource.File}");
            var details = serializer.Deserialize<ApplicationDescription>(resource.File);
            if (details.ApplicationId != resource.Id)
                throw new AuthoringException("APPLICATION_MISMATCH", $"Application snapshot does not match {alias}.");
            return resource.Id;
        }).OrderBy(id => id, StringComparer.Ordinal).ToArray();
        if (!registeredApplications.SequenceEqual(requestedApplications, StringComparer.Ordinal))
            throw new AuthoringException("OUTPUT_EXISTS", "The scaffold destination is registered to different applications; existing projects are never overwritten.");
        report.ProjectFile = projectFile;
        report.ProjectState = "scaffold";
    }

    private void ValidateScaffoldDataSources(string versionDirectory, ProjectReferences references)
    {
        var registered = references.TestDataSources.SelectMany(group => group.Collection).ToArray();
        if (registered.Length == 0)
        {
            if (Directory.Exists(Path.Combine(versionDirectory, "TestData")) &&
                Directory.EnumerateFiles(Path.Combine(versionDirectory, "TestData")).Any())
                throw new AuthoringException("OUTPUT_EXISTS", "The scaffold contains unregistered test data files.");
            return;
        }

        if (registered.Length != 1 || references.TestDataSources.Count != 1 ||
            references.TestDataSources[0].GroupName != "Group-1")
            throw new AuthoringException("OUTPUT_EXISTS", "Only Pixel Designer's single default Empty Data Source in Group-1 may be present in a reusable empty scaffold.");

        var id = registered[0];
        var dataPath = Path.Combine(versionDirectory, "TestData", id + ".dat");
        var scriptPath = Path.Combine(versionDirectory, "TestData", id + ".csx");
        if (!Guid.TryParse(id, out _) || !File.Exists(dataPath) || !File.Exists(scriptPath))
            throw new AuthoringException("OUTPUT_EXISTS", $"The scaffold's default Empty Data Source '{id}' is missing or has an invalid ID.");
        var source = serializer.Deserialize<TestDataSource>(dataPath);
        var actualScript = NormalizeLineEndings(File.ReadAllText(scriptPath));
        if (source.DataSourceId != id || source.Name != "Empty Data Source" ||
            source.ScriptFile != $"TestData/{id}.csx" || source.DataSource != DataSource.Code ||
            source.MetaData?.GetType() != typeof(DataSourceConfiguration) ||
            source.MetaData.TargetTypeName != "EmptyModel" || source.IsDeleted ||
            actualScript != DesignerEmptySourceScript ||
            Directory.EnumerateFiles(Path.Combine(versionDirectory, "TestData"), "*.dat").Count() != 1 ||
            Directory.EnumerateFiles(Path.Combine(versionDirectory, "TestData"), "*.csx").Count() != 1)
            throw new AuthoringException("OUTPUT_EXISTS", $"The scaffold's registered source '{id}' is not Pixel Designer's unchanged default Empty Data Source.");
    }

    private static readonly string DesignerEmptySourceScript = string.Join('\n',
        "using System;", "using System.Collections.Generic;", "using Pixel.Automation.Core.TestData;", "",
        "IEnumerable<EmptyModel> GetDataRows()", "{", "   yield return new EmptyModel();", "}");

    private static string NormalizeLineEndings(string script) =>
        script.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');

    private void ValidateHeader(bool scaffold = false)
    {
        context.ValidateWorkspaceBoundary();
        if (scaffold && (references?.EditorReferences == null ||
            references.EditorReferences.CommonEditorReferences == null || references.EditorReferences.CommonEditorReferences.Count == 0 ||
            references.EditorReferences.CodeEditorReferences == null || references.EditorReferences.CodeEditorReferences.Count == 0 ||
            references.EditorReferences.ScriptEditorReferences == null || references.EditorReferences.ScriptEditorReferences.Count == 0 ||
            references.EditorReferences.ScriptEngineReferences == null || references.EditorReferences.ScriptEngineReferences.Count == 0))
            throw new AuthoringException("EDITOR_REFERENCES_REQUIRED",
                "Scaffolding requires the runtime's common, code, script-editor, and script-engine references. Check the selected installation's appsettings.json and selected applications.");
        if (scaffold)
            NativeProjectVerifier.ValidateRuntimeReferences(references.EditorReferences, context.PixelHome);
        if (spec.SchemaVersion != 1) throw new AuthoringException("SCHEMA_VERSION", "Only schemaVersion 1 is supported.");
        if (string.IsNullOrWhiteSpace(spec.Name) || string.IsNullOrWhiteSpace(spec.Namespace) ||
            !Version.TryParse(spec.Version, out _))
            throw new AuthoringException("PROJECT_METADATA", "Name, namespace and a valid version are required.");
        if (spec.DataModels.Count == 0 || (!scaffold && spec.Fixtures.Count == 0) || (scaffold && spec.Fixtures.Count != 0))
            throw new AuthoringException(scaffold ? "SCAFFOLD_SPEC" : "EMPTY_PROJECT",
                scaffold ? "A scaffold requires at least one data model and no fixtures; use export for runnable projects." : "At least one data-model source and fixture are required.");
        foreach (var file in spec.DataModels.Keys)
            if (Path.GetFileName(file) != file || !file.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
                throw new AuthoringException("MODEL_PATH", "Data model keys must be simple .cs filenames.");
        if (scaffold) ValidateScaffoldModels();
        if (spec.Applications.Distinct().Count() != spec.Applications.Count)
            throw new AuthoringException("DUPLICATE_APPLICATION", "Application aliases must be unique.");
        foreach (var alias in spec.Applications) context.Application(alias);
    }

    private ProjectReferences CreateProjectReferences(bool scaffold)
    {
        if (string.IsNullOrWhiteSpace(context.PixelHome) && !scaffold)
        {
            // Keep pure validation/compiler use independent of an installed Designer runtime.
            var editor = (EditorReferences)context.References.Clone();
            editor.ScriptImports = editor.ScriptImports.Append(spec.Namespace).Distinct().ToArray();
            editor.CodeEditorReferences = editor.CodeEditorReferences.Concat(editor.ScriptEditorReferences)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var fallback = new ProjectReferences { EditorReferences = editor };
            fallback.TestDataSources.Add(new KeyCollectionPair<string>("Group-1"));
            return fallback;
        }
        var references = context.CreateDefaultProjectReferences(spec.Applications, spec.Namespace);
        if (!scaffold) PluginScriptDependencies.AddForNewProject(spec, context, references);
        return references;
    }

    private void ValidateScaffoldModels()
    {
        foreach (var model in spec.DataModels)
            if (CountTopLevelTypes(model.Value) > 1)
                throw new AuthoringException("SCAFFOLD_MODEL_LAYOUT", $"Data model file '{model.Key}' must contain exactly one top-level model class.", property: "DataModel/" + model.Key);
        if (!spec.DataModels.TryGetValue("ProcessDataModel.cs", out var processModel) ||
            !ContainsSingleTopLevelClass(processModel, "ProcessDataModel"))
            throw new AuthoringException("SCAFFOLD_MODEL_LAYOUT", "Scaffolds require exactly one top-level ProcessDataModel class in DataModel/ProcessDataModel.cs.", property: "DataModel/ProcessDataModel.cs");
        foreach (var model in spec.DataModels)
            if (CountTopLevelTypes(model.Value) != 1)
                throw new AuthoringException("SCAFFOLD_MODEL_LAYOUT", $"Data model file '{model.Key}' must contain exactly one top-level model class.", property: "DataModel/" + model.Key);
    }

    private static bool ContainsSingleTopLevelClass(string source, string name)
    {
        var declarations = TopLevelTypes(Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText(source).GetRoot());
        return declarations.Count == 1 && declarations[0] is Microsoft.CodeAnalysis.CSharp.Syntax.ClassDeclarationSyntax cls && cls.Identifier.ValueText == name;
    }

    private static int CountTopLevelTypes(string source) => TopLevelTypes(Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText(source).GetRoot()).Count;

    private static List<Microsoft.CodeAnalysis.CSharp.Syntax.BaseTypeDeclarationSyntax> TopLevelTypes(Microsoft.CodeAnalysis.SyntaxNode root)
    {
        var result = new List<Microsoft.CodeAnalysis.CSharp.Syntax.BaseTypeDeclarationSyntax>();
        void Visit(Microsoft.CodeAnalysis.SyntaxNode node)
        {
            foreach (var member in node.ChildNodes())
            {
                if (member is Microsoft.CodeAnalysis.CSharp.Syntax.BaseTypeDeclarationSyntax type) result.Add(type);
                else if (member is Microsoft.CodeAnalysis.CSharp.Syntax.NamespaceDeclarationSyntax or Microsoft.CodeAnalysis.CSharp.Syntax.FileScopedNamespaceDeclarationSyntax) Visit(member);
            }
        }
        Visit(root);
        return result;
    }

    private void BuildApplications(Entity root)
    {
        var pool = Add(root, new ApplicationPoolEntity());
        foreach (var alias in spec.Applications)
        {
            var resource = context.Application(alias);
            var details = serializer.Deserialize<ApplicationDescription>(resource.File);
            if (details.ApplicationId != resource.Id)
                throw new AuthoringException("APPLICATION_MISMATCH", $"Application snapshot does not match {alias}.");
            ApplicationEntity entity = details.ApplicationDetails switch
            {
                WebApplication => new WebApplicationEntity
                {
                    AutoInstallBrowser = new InArgument<bool> { DefaultValue = false }
                },
                WinApplication => new WinApplicationEntity(),
                _ => throw new AuthoringException("APPLICATION_PLUGIN", $"Unsupported native application type for '{alias}'.")
            };
            entity.ApplicationId = resource.Id;
            entity.Name = resource.Name;
            entity.ApplicationFile = AuthoringContext.Relative(context.PixelHome, resource.File);
            // Set details before AddComponent invokes locator dependency creation; no browser is launched.
            entity.SetTargetApplicationDetails(details.ApplicationDetails);
            Add(pool, entity);
        }
    }

    private Dictionary<string, (DataSourceSpec Spec, string Id, Type Type)> BuildDataSources()
    {
        var result = new Dictionary<string, (DataSourceSpec, string, Type)>();
        if (spec.DataSources.Count == 0) return result;
        var group = references.TestDataSources.FirstOrDefault(item => item.GroupName == "Generated");
        if (group == null)
        {
            group = new KeyCollectionPair<string>("Generated");
            references.TestDataSources.Add(group);
        }
        foreach (var source in spec.DataSources)
        {
            Unique(source.Key);
            var type = compiler.ResolveType(source.RowType);
            if (type.IsValueType)
                throw new AuthoringException("ROW_TYPE", "Pixel data source rows must be reference types.");
            if (source.Kind is not ("code" or "csv"))
                throw new AuthoringException("DATA_SOURCE_KIND", $"Unsupported data source: {source.Kind}");
            var sourceIdentity = "source/" + source.Key;
            if (identityScope != null)
            {
                var sourceHash = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(source, SpecJson.Options)));
                sourceIdentity = $"source/{identityScope}/{source.Key}/{sourceHash}";
            }
            var id = Id(sourceIdentity);
            var code = source.Code;
            var data = new TestDataSource
            {
                DataSourceId = id, Name = source.Name, ScriptFile = "TestData/" + id + ".csx",
                DataSource = source.Kind == "csv" ? DataSource.CsvFile : DataSource.Code,
                MetaData = new DataSourceConfiguration { TargetTypeName = type.FullName }
            };
            if (source.Kind == "csv")
            {
                if (source.Csv == null) throw new AuthoringException("CSV_REQUIRED", "CSV data must be supplied.");
                data.MetaData = new CsvDataSourceConfiguration
                {
                    TargetTypeName = type.FullName, TargetFile = id + ".csv",
                    HasHeader = source.HasHeader, Delimiter = ParseDelimiter(source.Delimiter)
                };
                Write("TestData/" + id + ".csv", source.Csv);
                if (string.IsNullOrWhiteSpace(code))
                    code = $"System.Collections.Generic.IEnumerable<{type.FullName}> GetDataRows(Pixel.Automation.Core.TestData.TestDataSource source, Pixel.Automation.Core.Interfaces.IDataReader reader) {{ reader.Initialize(source.MetaData); return reader.GetAllRowsAs<{type.FullName}>(); }}";
            }
            var script = compiler.Start(typeof(EmptyModel), code);
            compiler.CheckReturn(script, source.Kind == "code" ? "return GetDataRows();" :
                "return GetDataRows(default(Pixel.Automation.Core.TestData.TestDataSource), default(Pixel.Automation.Core.Interfaces.IDataReader));",
                typeof(IEnumerable<>).MakeGenericType(type));
            Write(data.ScriptFile, code);
            Save("TestData/" + id + ".dat", data);
            if (!group.Collection.Contains(id, StringComparer.Ordinal)) group.Collection.Add(id);
            result.Add(source.Key, (source, id, type));
        }
        return result;
    }

    private void BuildFixture(FixtureSpec fixture, int order,
        Dictionary<string, (DataSourceSpec Spec, string Id, Type Type)> sources)
    {
        Unique(fixture.Key);
        var id = Id("fixture/" + fixture.Key);
        var directory = "TestCases/" + id;
        EnsureNewAppendDirectory(directory);
        var metadata = new TestFixture { FixtureId = id, DisplayName = fixture.Name, Order = order,
            ScriptFile = directory + "/" + id + ".csx" };
        var entity = new TestFixtureEntity { Tag = id, Name = fixture.Name,
            EntityManager = manager };
        entity.ResolveDependencies();
        Write(metadata.ScriptFile, fixture.Initialization);
        var fixtureScript = compiler.Start(typeof(EmptyModel), fixture.Initialization);
        usedControls.Clear();
        BuildOwnedSteps(Slot(entity, "One Time SetUp"), fixture.OneTimeSetup, fixtureScript, "fixtureSetup", id);
        BuildOwnedSteps(Slot(entity, "One Time TearDown"), fixture.OneTimeTeardown, fixtureScript, "fixtureTeardown", id);
        // Setup/teardown execute on the fixture entity manager in the current runtime.
        BuildOwnedSteps(Slot(entity, "SetUp"), fixture.Setup, fixtureScript, "testSetup", id);
        BuildOwnedSteps(Slot(entity, "Tear Down"), fixture.Teardown, fixtureScript, "testTeardown", id);
        metadata.ControlsUsed.AddRange(Usage());
        references.Fixtures.Add(id);
        BuildTests(fixture.Tests, metadata, entity, fixture.Initialization, 0, sources);
        Save(directory + "/" + id + ".fixture", metadata);
        Save<Entity>(directory + "/" + id + ".proc", entity);
    }

    private void BuildTests(IEnumerable<TestSpec> tests, TestFixture metadata, Entity entity,
        string initialization, int testOrder, Dictionary<string, (DataSourceSpec Spec, string Id, Type Type)> sources)
    {
        var id = metadata.FixtureId;
        var directory = "TestCases/" + id;
        foreach (var test in tests)
        {
            Unique(test.Key);
            if (!sources.TryGetValue(test.DataSource, out var source))
                throw new AuthoringException("DATA_SOURCE_NOT_FOUND", $"Test {test.Key} references unknown data source {test.DataSource}.");
            var testId = Id("test/" + test.Key);
            var testDir = directory + "/" + testId;
            EnsureNewAppendDirectory(testDir);
            var testMetadata = new TestCase { TestCaseId = testId, FixtureId = id, DisplayName = test.Name,
                Order = ++testOrder, TestDataId = source.Id, ScriptFile = testDir + "/" + testId + ".csx" };
            var testEntity = new TestCaseEntity { Tag = testId,
                Name = test.Name, EntityManager = manager, Parent = entity };
            var script = compiler.Start(source.Type, initialization);
            script = compiler.Continue(script, test.Initialization);
            Write(testMetadata.ScriptFile, test.Initialization);
            usedControls.Clear();
            var priorIdentityScope = identityScope;
            identityScope = testId;
            try { BuildOwnedSteps(testEntity, test.Steps, script, "testExecution", metadata.FixtureId, testId); }
            finally { identityScope = priorIdentityScope; }
            testMetadata.ControlsUsed.AddRange(Usage());
            metadata.TestCases.Add(testId);
            Save(testDir + "/" + testId + ".test", testMetadata);
            Save<Entity>(testDir + "/" + testId + ".proc", testEntity);
        }
    }

    private void EnsureNewAppendDirectory(string relative)
    {
        if (appendProtectedFiles != null && Directory.Exists(Path.Combine(working, relative)))
            throw new AuthoringException("APPEND_COLLISION", $"Append would reuse an existing native directory: {relative}");
    }

    private IEnumerable<ControlUsage> Usage() => usedControls.GroupBy(c => c.Id)
        .Select(g => new ControlUsage { ControlId = g.Key, Count = g.Count() });

    private void BuildOwnedSteps(Entity parent, IEnumerable<StepSpec> steps, Script script,
        string scope, string? fixtureId = null, string? caseId = null)
    {
        (originScope, originFixture, originCase) = (scope, fixtureId, caseId);
        try { BuildSteps(parent, steps, script); }
        finally { (originScope, originFixture, originCase) = (null, null, null); }
    }

    private Script BuildSteps(Entity parent, IEnumerable<StepSpec> steps, Script script, string? applicationScope = null)
    {
        foreach (var step in steps)
        {
            try
            {
                if (identityScope != null && keys.Contains(step.Key))
                    throw new AuthoringException("DUPLICATE_KEY", $"Keys must be nonempty and globally unique: '{step.Key}'.", step.Key);
                Unique(ScopedKey(step.Key));
                Entity target = parent;
                var type = catalog.Resolve(step.Component);
                var scope = applicationScope;
                if (type == typeof(SequenceEntity))
                {
                    scope = step.Application ?? applicationScope;
                    if (scope == null)
                        throw new AuthoringException("SEQUENCE_APPLICATION_REQUIRED", "An application sequence requires an application alias or an enclosing application scope.");
                    if (!spec.Applications.Contains(scope))
                        throw new AuthoringException("APPLICATION_NOT_SELECTED", $"Select application {scope} at project level.");
                    if (step.Control != null || step.ControlPath.Count > 0)
                        throw new AuthoringException("SEQUENCE_CONTROL", "Put control actions inside the sequence's Children slot.");
                }
                else if (step.Application != null)
                    throw new AuthoringException("APPLICATION_SCOPE_REQUIRED", "Set application on a named SequenceEntity and put actions in its Children slot.");
                var isWindowsApplication = false;
                var isWindowsAction = type.Assembly == typeof(WinApplicationEntity).Assembly;
                var isWebAction = type.Assembly == typeof(WebApplicationEntity).Assembly;
                if (scope != null && (isWindowsAction || isWebAction || step.Control != null || step.ControlPath.Count > 0))
                {
                    isWindowsApplication = serializer.Deserialize<ApplicationDescription>(context.Application(scope).File)
                        .ApplicationDetails is WinApplication;
                    if (isWindowsApplication && isWebAction)
                        throw new AuthoringException("PLAYWRIGHT_APPLICATION_REQUIRED",
                            $"{type.Name} requires a Playwright application; '{scope}' is a Windows UIA application.", step.Key);
                    if (!isWindowsApplication && isWindowsAction)
                        throw new AuthoringException("UIA_APPLICATION_REQUIRED",
                            $"{type.Name} requires a Windows UIA application; '{scope}' is not one.", step.Key);
                }
                if (step.Control != null && step.ControlPath.Count > 0)
                    throw new AuthoringException("CONTROL_PATH_CONFLICT", "Use either control or controlPath, not both.");

                var builderAttribute = type.GetCustomAttribute<BuilderAttribute>();
                Component component;
                Component configuredComponent;
                Entity? builderEntity = null;
                if (builderAttribute != null)
                {
                    if (Activator.CreateInstance(builderAttribute.Builder) is not IComponentBuillder builder ||
                        builder.CreateComponent() is not Entity builtEntity)
                        throw new AuthoringException("BUILDER_MAPPING", $"Builder for {type.Name} must create an Entity.");
                    builderEntity = builtEntity;
                    component = builtEntity;
                    configuredComponent = builtEntity is GroupEntity group ? group.GroupActor :
                        throw new AuthoringException("BUILDER_MAPPING", $"Builder for {type.Name} must create a GroupEntity.");
                    SetId(component, "step/" + ScopedKey(step.Key));
                    SetId(configuredComponent, "step-actor/" + ScopedKey(step.Key));
                    if (step.Name != null) component.Name = step.Name;
                    target = (Entity)Add(target, component);
                }
                else
                {
                    configuredComponent = component = (Component)Activator.CreateInstance(type)!;
                    SetId(component, "step/" + ScopedKey(step.Key));
                    if (step.Name != null) component.Name = step.Name;
                    if (component is SequenceEntity sequence)
                    {
                        sequence.TargetAppId = context.Application(scope!).Id;
                        target = Add(target, sequence);
                    }
                }

                if (scope == null && (typeof(LaunchApplicationActorComponent).IsAssignableFrom(type) ||
                    typeof(CloseApplicationActorComponent).IsAssignableFrom(type) || isWebAction || isWindowsAction))
                    throw new AuthoringException("APPLICATION_SCOPE_REQUIRED", "Application actions require an enclosing application sequence.");

                var controlParent = builderEntity is GroupEntity builderGroup
                    ? builderGroup.GroupPlaceHolder
                    : target;
                if (step.ControlPath.Count > 0)
                {
                    if (scope == null)
                        throw new AuthoringException("APPLICATION_SCOPE_REQUIRED", "Control paths require an enclosing application sequence.");
                    for (var controlIndex = 0; controlIndex < step.ControlPath.Count; controlIndex++)
                    {
                        var controlSpec = step.ControlPath[controlIndex];
                        var control = context.Control(controlSpec.Resource);
                        if (context.Application(scope).Id != control.ApplicationId)
                            throw new AuthoringException("CONTROL_APPLICATION", "Every control in a controlPath must belong to the enclosing application sequence.");
                        if (!File.Exists(control.File))
                            throw new AuthoringException("CONTROL_FILE", $"Captured control missing: {control.File}");
                        var controlEntity = CreateControlEntity(control, controlSpec.Name ?? control.Name, isWindowsApplication);
                        SetId(controlEntity, "control/" + ScopedKey(step.Key) + "/" + controlIndex);
                        target = Add(controlParent, controlEntity);
                        controlParent = controlEntity;
                        ConfigureControl(controlEntity, controlSpec, step.Key, script);
                        usedControls.Add(control);
                        var reference = new ControlReference(control.ApplicationId, control.Id, Version.Parse(control.Version));
                        AddAppendControlReference(reference);
                    }
                    if (builderEntity == null)
                        target = (Entity)controlParent;
                }
                else if (step.Control != null)
                {
                    if (scope == null)
                        throw new AuthoringException("APPLICATION_SCOPE_REQUIRED", "Control actions require an enclosing application sequence.");
                    var control = context.Control(step.Control);
                    if (context.Application(scope).Id != control.ApplicationId)
                        throw new AuthoringException("CONTROL_APPLICATION", "Control must belong to the enclosing application sequence. Use a new sequence to switch application.");
                    if (!File.Exists(control.File)) throw new AuthoringException("CONTROL_FILE", $"Captured control missing: {control.File}");
                    var controlEntity = CreateControlEntity(control, control.Name, isWindowsApplication);
                    SetId(controlEntity, "control/" + ScopedKey(step.Key));
                    target = Add(target, controlEntity);
                    usedControls.Add(control);
                    var reference = new ControlReference(control.ApplicationId, control.Id, Version.Parse(control.Version));
                    AddAppendControlReference(reference);
                }

                if (builderEntity == null && component is not SequenceEntity)
                    Add(target, component);

                report.Provenance.Add(ScopedKey(step.Key), new(configuredComponent.Id, step.InstructionIds,
                    step.ScenarioStepKey, step.ScenarioCheckKeys, Path.GetFileName(working), originScope, originFixture, originCase));
                foreach (var pair in step.Properties)
                {
                    var property = ConfigProperty(configuredComponent.GetType(), pair.Key);
                    if (typeof(Argument).IsAssignableFrom(property.PropertyType) || pair.Key.EndsWith("ScriptFile"))
                        throw new AuthoringException("PROPERTY_KIND", "Use arguments or scripts for this property.");
                    property.SetValue(configuredComponent, JsonSerializer.Deserialize(pair.Value.GetRawText(), property.PropertyType,
                        new JsonSerializerOptions { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } }));
                }
                foreach (var pair in step.Arguments) ConfigureArgument(configuredComponent, pair.Key, pair.Value, step.Key, script);
                foreach (var pair in step.Scripts)
                {
                    var property = ConfigProperty(configuredComponent.GetType(), pair.Key);
                    if (property.PropertyType != typeof(string) ||
                        !(configuredComponent.GetType().GetCustomAttribute<ScriptableAttribute>()?.ScriptFiles.Contains(pair.Key) ?? false))
                        throw new AuthoringException("SCRIPT_PROPERTY", $"Not a script property: {pair.Key}");
                    var file = OwnedScriptPath(step.Key + "/" + pair.Key, pair.Value);
                    property.SetValue(configuredComponent, file);
                    Write(file, pair.Value);
                    if (configuredComponent is IfEntity || configuredComponent is WhileLoopEntity || configuredComponent is DoWhileLoopEntity)
                        compiler.CheckReturn(script, pair.Value, typeof(bool));
                    else if (configuredComponent is ForLoopEntity)
                        throw new AuthoringException("FOR_LOOP_NOT_SUPPORTED", "Use While or ForEach in the initial exporter; For uses a distinct three-part script contract.");
                    else script = compiler.Continue(script, pair.Value);
                }
                ValidateConfigured(configuredComponent);
                foreach (var scriptName in configuredComponent.GetType().GetCustomAttribute<ScriptableAttribute>()?.ScriptFiles ?? [])
                    if (!step.Scripts.ContainsKey(scriptName))
                        throw new AuthoringException("SCRIPT_REQUIRED", $"Supply component script {scriptName}.");
                foreach (var slot in step.Slots)
                {
                    if (component is not Entity entity)
                        throw new AuthoringException("CHILDREN_NOT_SUPPORTED", "An actor cannot have child steps.");
                    var destination = slot.Key == "Children" && entity is SequenceEntity ? entity : Slot(entity, slot.Key);
                    var next = BuildSteps(destination, slot.Value, script, scope);
                    if (component is SequenceEntity) script = next;
                }
            }
            catch (AuthoringException ex)
            {
                throw new AuthoringException(ex.Diagnostic.Code, ex.Message,
                    string.IsNullOrWhiteSpace(ex.Diagnostic.StepKey) ? step.Key : ex.Diagnostic.StepKey,
                    ex.Diagnostic.Property);
            }
        }
        return script;
    }

    private static ControlEntity CreateControlEntity(ControlResource control, string name, bool isWindowsApplication)
    {
        using var capture = JsonDocument.Parse(File.ReadAllText(control.File));
        var isWindowsControl = capture.RootElement.TryGetProperty("ControlDetails", out var details) &&
            details.ValueKind == JsonValueKind.Object && details.TryGetProperty("$type", out var type) &&
            type.GetString()?.StartsWith(typeof(WinControlIdentity).FullName + ",", StringComparison.Ordinal) == true;
        if (isWindowsControl != isWindowsApplication)
            throw new AuthoringException("CAPTURE_PLUGIN_MISMATCH", $"Capture '{control.Alias}' does not match its native application plugin.");
        ControlEntity entity = isWindowsApplication
            ? new WinControlEntity()
            : new WebControlEntity();
        entity.ApplicationId = control.ApplicationId;
        entity.ControlId = control.Id;
        entity.Name = name;
        return entity;
    }

    private void ConfigureControl(ControlEntity control, ControlSpec spec, string stepKey, Script script)
    {
        foreach (var pair in spec.Properties)
        {
            var property = ConfigProperty(control.GetType(), pair.Key);
            if (typeof(Argument).IsAssignableFrom(property.PropertyType) || pair.Key.EndsWith("ScriptFile"))
                throw new AuthoringException("PROPERTY_KIND", "Use arguments to configure control arguments.", stepKey, pair.Key);
            property.SetValue(control, JsonSerializer.Deserialize(pair.Value.GetRawText(), property.PropertyType,
                new JsonSerializerOptions { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } }));
        }
        if (spec.Arguments.ContainsKey(nameof(control.Filter)))
            _ = control.FilterMode; // Custom filters are initialized lazily when FilterMode is read.
        foreach (var pair in spec.Arguments)
            ConfigureArgument(control, pair.Key, pair.Value, stepKey + "/control/" + spec.Resource, script);
    }

    private void ConfigureArgument(Component owner, string name, ArgumentSpec input, string key, Script script)
    {
        var property = ConfigProperty(owner.GetType(), name);
        if (property.GetValue(owner) is not Argument original)
            throw new AuthoringException("NOT_ARGUMENT", $"{name} is not an argument.", key, name);
        var argument = ArgumentScripts.SelectType(original, property,
            input.Type == null ? original.GetArgumentType() : compiler.ResolveType(input.Type));
        var mode = input.Mode switch { "literal" => ArgumentMode.Default, "binding" => ArgumentMode.DataBound,
            "script" => ArgumentMode.Scripted, _ => throw new AuthoringException("ARGUMENT_MODE", $"Unknown mode {input.Mode}.") };
        if (!argument.AllowedModes.HasFlag(mode))
            throw new AuthoringException("ARGUMENT_MODE_NOT_ALLOWED", $"{mode} is not allowed for {name}.", key, name);
        argument.Mode = mode;
        property.SetValue(owner, argument);
        if (mode == ArgumentMode.Default)
        {
            var value = argument.GetType().GetProperty("DefaultValue")
                ?? throw new AuthoringException("OUTPUT_LITERAL", "Output arguments cannot use literal values.");
            if (input.Value.ValueKind == JsonValueKind.Undefined)
                throw new AuthoringException("LITERAL_REQUIRED", "A literal value is required.");
            value.SetValue(argument, JsonSerializer.Deserialize(input.Value.GetRawText(), argument.GetArgumentType(),
                new JsonSerializerOptions { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } }));
        }
        else if (mode == ArgumentMode.DataBound)
        {
            argument.PropertyPath = input.Binding;
            ValidateBinding(argument, input, script);
        }
        else
        {
            if (input.TemplateBody == null)
                throw new AuthoringException("SCRIPT_BODY_REQUIRED", "Supply templateBody for scripted arguments.");
            var code = ArgumentScripts.Generate(argument, input.TemplateBody, input.Imports);
            compiler.CheckReturn(script, code, ArgumentScripts.ReturnType(argument));
            argument.ScriptFile = OwnedScriptPath(key + "/argument/" + name, code);
            Write(argument.ScriptFile, code);
        }
    }

    private void ValidateBinding(Argument argument, ArgumentSpec spec, Script script)
    {
        if (string.IsNullOrWhiteSpace(spec.Binding) ||
            !System.Text.RegularExpressions.Regex.IsMatch(spec.Binding, @"^@?[A-Za-z_][A-Za-z0-9_]*(\.@?[A-Za-z_][A-Za-z0-9_]*)*$"))
            throw new AuthoringException("BINDING_PATH", "Bindings must be dot-separated property/variable paths.");
        compiler.ValidateBinding(script, argument.GetArgumentType(),
            argument.GetType().GetGenericTypeDefinition() == typeof(OutArgument<>), spec.Binding, spec.Scope);
    }

    private void AddAppendControlReference(ControlReference reference)
    {
        var current = references.ControlReferences.FirstOrDefault(item =>
            item.ApplicationId == reference.ApplicationId && item.ControlId == reference.ControlId);
        if (current != null)
        {
            if (appendProtectedFiles != null && current.Version != reference.Version)
                throw new AuthoringException("CONTROL_VERSION_CONFLICT",
                    $"Control '{reference.ControlId}' for application '{reference.ApplicationId}' is already pinned to version '{current.Version}', but the selected capture requires '{reference.Version}'.");
            return;
        }
        references.ControlReferences.Add(reference);
    }

    public static void ValidateConfigured(Component component)
    {
        foreach (var property in ComponentCatalog.Properties(component.GetType()))
        {
            if (property.GetValue(component) is not Argument argument) continue;
            var display = property.GetCustomAttribute<System.ComponentModel.DataAnnotations.DisplayAttribute>();
            var description = display?.Description ?? property.GetCustomAttribute<System.ComponentModel.DescriptionAttribute>()?.Description ?? "";
            var optional = description.Contains("[Optional]", StringComparison.OrdinalIgnoreCase);
            if (!optional && !argument.IsConfigured())
                throw new AuthoringException("ARGUMENT_REQUIRED", $"Configure argument '{property.Name}' on {component.GetType().Name}.", property: property.Name);
        }
    }

    private static PropertyInfo ConfigProperty(Type type, string name)
    {
        if (name is "Id" or "Tag" or "ProcessOrder" or "Components" or "ApplicationId" or "ControlId" or "EntityManager" or "Parent" or "TargetAppId")
            throw new AuthoringException("RESERVED_PROPERTY", $"Exporter manages {name}.");
        return ComponentCatalog.Properties(type).SingleOrDefault(p => p.Name == name)
            ?? throw new AuthoringException("UNKNOWN_PROPERTY", $"No writable serialized property {name} on {type.Name}.");
    }

    private static Entity Slot(Entity entity, string name) =>
        entity.Components.OfType<Entity>().SingleOrDefault(c => c.Name == name)
        ?? throw new AuthoringException("UNKNOWN_SLOT", $"No slot {name} on {entity.GetType().Name}; available: {string.Join(", ", entity.Components.Select(c => c.Name))}");

    private T Add<T>(Entity parent, T component) where T : Component
    {
        parent.AddComponent(component);
        if (!parent.Components.Contains(component))
            throw new AuthoringException("CHILD_REJECTED", $"{parent.GetType().Name} rejected {component.GetType().Name}.");
        return component;
    }

    private void SetId(Component component, string key) => typeof(Component).GetProperty(nameof(Component.Id))!.SetValue(component, Id(key));
    private string ScopedKey(string key) => identityScope == null ? key : identityScope + "/" + key;

    private void PersistScenarioProvenance(string versionDirectory, string? replaceCaseId = null)
    {
        if (report.Provenance.Count == 0 && replaceCaseId == null) return;
        var path = Path.Combine(versionDirectory, "Temp", "provenance.json");
        var existingPath = File.Exists(path) ? path : Path.Combine(versionDirectory, "provenance.json");
        var origins = File.Exists(existingPath)
            ? SpecJson.Read<Dictionary<string, StepOrigin>>(existingPath)
            : new Dictionary<string, StepOrigin>(StringComparer.Ordinal);
        if (replaceCaseId != null)
            foreach (var key in origins.Keys.Where(key => key.StartsWith(replaceCaseId + "/", StringComparison.Ordinal)).ToArray())
                origins.Remove(key);
        foreach (var origin in report.Provenance)
            origins[origin.Key] = origin.Value;
        SpecJson.Write(path, origins);
    }
    private string OwnedScriptPath(string key, string code)
    {
        var directory = originFixture == null ? "Scripts" : $"TestCases/{originFixture}";
        if (originCase != null)
            directory += $"/{originCase}";
        return $"{directory}/{Id(ContentKey(ScopedKey(key), code))}.csx";
    }

    private string ContentKey(string key, string code) => updateWritableFiles == null
        ? key : key + "/" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(code)));
    private string Id(string key) => new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(spec.Namespace + "/" + spec.Name + "/" + key))[..16]).ToString();

    internal static string StableId(string projectNamespace, string projectName, string key) =>
        new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(projectNamespace + "/" + projectName + "/" + key))[..16]).ToString();
    private void Unique(string key)
    {
        if (string.IsNullOrWhiteSpace(key) || !keys.Add(key))
            throw new AuthoringException("DUPLICATE_KEY", $"Keys must be nonempty and globally unique: '{key}'.");
    }
    private void Write(string relative, string content)
    {
        var path = Path.Combine(working, relative);
        if (appendProtectedFiles?.Contains(Path.GetFullPath(path)) == true && updateWritableFiles?.Contains(Path.GetFullPath(path)) != true)
        {
            if (updateWritableFiles != null && File.ReadAllText(path) == content) return;
            throw new AuthoringException("APPEND_COLLISION", $"Append would overwrite an existing native file: {relative}");
        }
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    private static char ParseDelimiter(string delimiter)
    {
        if (delimiter.Length != 1)
            throw new AuthoringException("CSV_DELIMITER", "CSV delimiter must be exactly one character.");
        return delimiter[0];
    }
    private void Save<T>(string relative, T value)
    {
        var path = Path.Combine(working, relative);
        if (appendProtectedFiles?.Contains(Path.GetFullPath(path)) == true && updateWritableFiles?.Contains(Path.GetFullPath(path)) != true)
        {
            if (updateWritableFiles != null && File.ReadAllText(path) == serializer.Serialize(value)) return;
            throw new AuthoringException("APPEND_COLLISION", $"Append would overwrite an existing native file: {relative}");
        }
        serializer.Serialize(path, value);
    }

    public static void VerifyNative(string projectDirectory, AuthoringContext? runtimeContext = null) => NativeProjectVerifier.Verify(projectDirectory, runtimeContext);

    private sealed class ExportServices(ISerializer serializer) : IServiceResolver
    {
        public T Get<T>(string? key = null) => typeof(T) == typeof(ISerializer) ? (T)serializer :
            throw new InvalidOperationException($"Runtime service {typeof(T).Name} is unavailable during static export.");
        public IEnumerable<T> GetAll<T>() => [];
        public void RegisterDefault<T>(T instance) where T : class => throw new NotSupportedException();
        public void Dispose() { }
    }
}







