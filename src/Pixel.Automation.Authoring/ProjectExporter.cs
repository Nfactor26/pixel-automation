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
using NativeSerializer = Pixel.Automation.RunTime.Serialization.JsonSerializer;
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

    public AuthoringReport Export(AutomationSpec specification, AuthoringContext resources, string destination)
    {
        return Process(specification, resources, destination, publish: true);
    }

    public AuthoringReport Validate(AutomationSpec specification, AuthoringContext resources)
    {
        var temp = Path.Combine(Path.GetTempPath(), "pixel-authoring-validation-" + Guid.NewGuid().ToString("N"));
        return Process(specification, resources, temp, publish: false);
    }

    private AuthoringReport Process(AutomationSpec specification, AuthoringContext resources, string destination, bool publish)
    {
        report = new(); spec = AutomationSpecDefaults.WithDefaults(specification); context = resources;
        keys.Clear(); usedControls.Clear();
        var target = Path.GetFullPath(destination);
        var stage = target + ".staging-" + Guid.NewGuid().ToString("N");
        try
        {
            if (File.Exists(target) || Directory.Exists(target))
                throw new AuthoringException("OUTPUT_EXISTS", "Choose a new output directory; existing projects are never overwritten.");
            ValidateHeader();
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
            references = new ProjectReferences { EditorReferences = (EditorReferences)context.References.Clone() };
            references.EditorReferences.ScriptImports = references.EditorReferences.ScriptImports.Append(spec.Namespace).Distinct().ToArray();
            references.EditorReferences.CodeEditorReferences = references.EditorReferences.CodeEditorReferences
                .Concat(references.EditorReferences.ScriptEditorReferences).Distinct().ToArray();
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
            BuildSteps(setup, spec.Setup, processScript);
            BuildSteps(teardown, spec.Teardown, processScript);
            var sources = BuildDataSources();
            var index = 0;
            foreach (var fixture in spec.Fixtures) BuildFixture(fixture, ++index, sources);
            serializer.Serialize(filesystem.ProjectFile, project);
            serializer.Serialize<Entity>(filesystem.ProcessFile, root);
            serializer.Serialize(filesystem.ReferencesFile, references);
            SpecJson.Write(Path.Combine(stage, "automation-spec.json"), spec);
            SpecJson.Write(Path.Combine(stage, "authoring-context.json"), context);
            SpecJson.Write(Path.Combine(stage, "provenance.json"), report.Provenance);
            VerifyNative(Path.GetDirectoryName(filesystem.ProjectFile)!);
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

    private void ValidateHeader()
    {
        context.ValidateWorkspaceBoundary();
        if (spec.SchemaVersion != 1) throw new AuthoringException("SCHEMA_VERSION", "Only schemaVersion 1 is supported.");
        if (string.IsNullOrWhiteSpace(spec.Name) || string.IsNullOrWhiteSpace(spec.Namespace) ||
            !Version.TryParse(spec.Version, out _))
            throw new AuthoringException("PROJECT_METADATA", "Name, namespace and a valid version are required.");
        if (spec.DataModels.Count == 0 || spec.Fixtures.Count == 0)
            throw new AuthoringException("EMPTY_PROJECT", "At least one data-model source and fixture are required.");
        foreach (var file in spec.DataModels.Keys)
            if (Path.GetFileName(file) != file || !file.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
                throw new AuthoringException("MODEL_PATH", "Data model keys must be simple .cs filenames.");
        if (spec.Applications.Distinct().Count() != spec.Applications.Count)
            throw new AuthoringException("DUPLICATE_APPLICATION", "Application aliases must be unique.");
        foreach (var alias in spec.Applications) context.Application(alias);
    }

    private void BuildApplications(Entity root)
    {
        var pool = Add(root, new ApplicationPoolEntity());
        foreach (var alias in spec.Applications)
        {
            var resource = context.Application(alias);
            var details = serializer.Deserialize<ApplicationDescription>(resource.File);
            if (details.ApplicationId != resource.Id || details.ApplicationDetails is not WebApplication)
                throw new AuthoringException("APPLICATION_MISMATCH", $"Application snapshot does not match {alias}.");
            var entity = new WebApplicationEntity
            {
                ApplicationId = resource.Id, Name = resource.Name,
                ApplicationFile = AuthoringContext.Relative(context.PixelHome, resource.File)
            };
            // Set details before AddComponent invokes locator dependency creation; no browser is launched.
            entity.SetTargetApplicationDetails(details.ApplicationDetails);
            entity.AutoInstallBrowser = new InArgument<bool> { DefaultValue = false };
            Add(pool, entity);
        }
    }

    private Dictionary<string, (DataSourceSpec Spec, string Id, Type Type)> BuildDataSources()
    {
        var result = new Dictionary<string, (DataSourceSpec, string, Type)>();
        var group = new KeyCollectionPair<string>("Generated");
        references.TestDataSources.Add(group);
        foreach (var source in spec.DataSources)
        {
            Unique(source.Key);
            var type = compiler.ResolveType(source.RowType);
            if (type.IsValueType)
                throw new AuthoringException("ROW_TYPE", "Pixel data source rows must be reference types.");
            if (source.Kind is not ("code" or "csv"))
                throw new AuthoringException("DATA_SOURCE_KIND", $"Unsupported data source: {source.Kind}");
            var id = Id("source/" + source.Key);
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
            group.Collection.Add(id);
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
        var metadata = new TestFixture { FixtureId = id, DisplayName = fixture.Name, Order = order,
            ScriptFile = directory + "/" + id + ".csx" };
        var entity = new TestFixtureEntity { Tag = id, Name = fixture.Name,
            EntityManager = manager };
        entity.ResolveDependencies();
        Write(metadata.ScriptFile, fixture.Initialization);
        var fixtureScript = compiler.Start(typeof(EmptyModel), fixture.Initialization);
        usedControls.Clear();
        BuildSteps(Slot(entity, "One Time SetUp"), fixture.OneTimeSetup, fixtureScript);
        BuildSteps(Slot(entity, "One Time TearDown"), fixture.OneTimeTeardown, fixtureScript);
        // Setup/teardown execute on the fixture entity manager in the current runtime.
        BuildSteps(Slot(entity, "SetUp"), fixture.Setup, fixtureScript);
        BuildSteps(Slot(entity, "Tear Down"), fixture.Teardown, fixtureScript);
        metadata.ControlsUsed.AddRange(Usage());
        references.Fixtures.Add(id);
        var testOrder = 0;
        foreach (var test in fixture.Tests)
        {
            Unique(test.Key);
            if (!sources.TryGetValue(test.DataSource, out var source))
                throw new AuthoringException("DATA_SOURCE_NOT_FOUND", $"Test {test.Key} references unknown data source {test.DataSource}.");
            var testId = Id("test/" + test.Key);
            var testDir = directory + "/" + testId;
            var testMetadata = new TestCase { TestCaseId = testId, FixtureId = id, DisplayName = test.Name,
                Order = ++testOrder, TestDataId = source.Id, ScriptFile = testDir + "/" + testId + ".csx" };
            var testEntity = new TestCaseEntity { Tag = testId,
                Name = test.Name, EntityManager = manager, Parent = entity };
            var script = compiler.Start(source.Type, fixture.Initialization);
            script = compiler.Continue(script, test.Initialization);
            Write(testMetadata.ScriptFile, test.Initialization);
            usedControls.Clear();
            BuildSteps(testEntity, test.Steps, script);
            testMetadata.ControlsUsed.AddRange(Usage());
            metadata.TestCases.Add(testId);
            Save(testDir + "/" + testId + ".test", testMetadata);
            Save<Entity>(testDir + "/" + testId + ".proc", testEntity);
        }
        Save(directory + "/" + id + ".fixture", metadata);
        Save<Entity>(directory + "/" + id + ".proc", entity);
    }

    private IEnumerable<ControlUsage> Usage() => usedControls.GroupBy(c => c.Id)
        .Select(g => new ControlUsage { ControlId = g.Key, Count = g.Count() });

    private Script BuildSteps(Entity parent, IEnumerable<StepSpec> steps, Script script, string? applicationScope = null)
    {
        foreach (var step in steps)
        {
            try
            {
                Unique(step.Key);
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
                if (scope != null && type.Assembly == typeof(Pixel.Automation.UIA.Components.WinApplicationEntity).Assembly &&
                    serializer.Deserialize<ApplicationDescription>(context.Application(scope).File).ApplicationDetails is not Pixel.Automation.UIA.Components.WinApplication)
                    throw new AuthoringException("UIA_APPLICATION_REQUIRED",
                        $"{type.Name} requires a Windows UIA application; '{scope}' is not one.", step.Key);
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
                    SetId(component, "step/" + step.Key);
                    SetId(configuredComponent, "step-actor/" + step.Key);
                    if (step.Name != null) component.Name = step.Name;
                    target = (Entity)Add(target, component);
                }
                else
                {
                    configuredComponent = component = (Component)Activator.CreateInstance(type)!;
                    SetId(component, "step/" + step.Key);
                    if (step.Name != null) component.Name = step.Name;
                    if (component is SequenceEntity sequence)
                    {
                        sequence.TargetAppId = context.Application(scope!).Id;
                        target = Add(target, sequence);
                    }
                }

                if (scope == null && (typeof(LaunchApplicationActorComponent).IsAssignableFrom(type) ||
                    typeof(CloseApplicationActorComponent).IsAssignableFrom(type) || type.Assembly == typeof(ClickActorComponent).Assembly))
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
                        var controlEntity = new WebControlEntity
                        {
                            ApplicationId = control.ApplicationId,
                            ControlId = control.Id,
                            Name = controlSpec.Name ?? control.Name
                        };
                        SetId(controlEntity, "control/" + step.Key + "/" + controlIndex);
                        target = Add(controlParent, controlEntity);
                        controlParent = controlEntity;
                        ConfigureControl(controlEntity, controlSpec, step.Key, script);
                        usedControls.Add(control);
                        var reference = new ControlReference(control.ApplicationId, control.Id, Version.Parse(control.Version));
                        if (!references.ControlReferences.Contains(reference)) references.ControlReferences.Add(reference);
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
                    var controlEntity = new WebControlEntity
                    {
                        ApplicationId = control.ApplicationId,
                        ControlId = control.Id,
                        Name = control.Name
                    };
                    SetId(controlEntity, "control/" + step.Key);
                    target = Add(target, controlEntity);
                    usedControls.Add(control);
                    var reference = new ControlReference(control.ApplicationId, control.Id, Version.Parse(control.Version));
                    if (!references.ControlReferences.Contains(reference)) references.ControlReferences.Add(reference);
                }

                if (builderEntity == null && component is not SequenceEntity)
                    Add(target, component);

                report.Provenance.Add(step.Key, new(configuredComponent.Id, step.InstructionIds));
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
                    var file = "Scripts/" + Id(step.Key + "/" + pair.Key) + ".csx";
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

    private void ConfigureControl(WebControlEntity control, ControlSpec spec, string stepKey, Script script)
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
            argument.ScriptFile = "Scripts/" + Id(key + "/argument/" + name) + ".csx";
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
    private string Id(string key) => new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(spec.Namespace + "/" + spec.Name + "/" + key))[..16]).ToString();
    private void Unique(string key)
    {
        if (string.IsNullOrWhiteSpace(key) || !keys.Add(key))
            throw new AuthoringException("DUPLICATE_KEY", $"Keys must be nonempty and globally unique: '{key}'.");
    }
    private void Write(string relative, string content)
    {
        var path = Path.Combine(working, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    private static char ParseDelimiter(string delimiter)
    {
        if (delimiter.Length != 1)
            throw new AuthoringException("CSV_DELIMITER", "CSV delimiter must be exactly one character.");
        return delimiter[0];
    }
    private void Save<T>(string relative, T value) => serializer.Serialize(Path.Combine(working, relative), value);

    public static void VerifyNative(string projectDirectory) => NativeProjectVerifier.Verify(projectDirectory);

    private sealed class ExportServices(ISerializer serializer) : IServiceResolver
    {
        public T Get<T>(string? key = null) => typeof(T) == typeof(ISerializer) ? (T)serializer :
            throw new InvalidOperationException($"Runtime service {typeof(T).Name} is unavailable during static export.");
        public IEnumerable<T> GetAll<T>() => [];
        public void RegisterDefault<T>(T instance) where T : class => throw new NotSupportedException();
        public void Dispose() { }
    }
}







