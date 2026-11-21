using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis.Scripting;
using Pixel.Automation.Core;
using Pixel.Automation.Core.Arguments;
using Pixel.Automation.Core.Attributes;
using Pixel.Automation.Core.Components;
using Pixel.Automation.Core.Components.Decisions;
using Pixel.Automation.Core.Components.Loops;
using Pixel.Automation.Core.Components.Sequences;
using Pixel.Automation.Core.Interfaces;
using Pixel.Automation.Core.Components.TestCase;
using Pixel.Automation.Core.Models;
using Pixel.Automation.Core.TestData;
using NativeSerializer = Pixel.Automation.Authoring.InstallationAwareNativeSerializer;

namespace Pixel.Automation.Authoring;

/// <summary>Checks the files actually exported, including C# and cross-file references; never executes scripts.</summary>
public static class NativeProjectVerifier
{
    public static void Verify(string projectDirectory, AuthoringContext? runtimeContext = null) =>
        VerifyCore(projectDirectory, runtimeContext, null);

    internal static void VerifyVersion(string projectDirectory, string version, AuthoringContext runtimeContext) =>
        VerifyCore(projectDirectory, runtimeContext, version);

    private static void VerifyCore(string projectDirectory, AuthoringContext? runtimeContext, string? selectedVersion)
    {
        var serializer = new NativeSerializer();
        var project = serializer.Deserialize<AutomationProject>(Directory.GetFiles(projectDirectory, "*.atm").Single());
        foreach (var version in project.AvailableVersions.Where(item =>
            selectedVersion == null || item.ToString() == selectedVersion))
        {
            var root = Path.Combine(projectDirectory, version.ToString());
            var modelSpec = new AutomationSpec
            {
                Namespace = project.Namespace,
                DataModels = Directory.GetFiles(Path.Combine(root, "DataModel"), "*.cs")
                    .ToDictionary(p => Path.GetFileName(p), File.ReadAllText)
            };
            using var compiler = new CompilationSession(modelSpec);
            var verifiedScriptSources = new List<string>();
            T Load<T>(string relative) where T : new()
            {
                var content = File.ReadAllText(SafePath(root, relative));
                content = Regex.Replace(content, Regex.Escape(project.Namespace) + @"_\d+",
                    compiler.ModelAssembly.GetName().Name!);
                return serializer.DeserializeContent<T>(content);
            }
            string ReadScript(string relative)
            {
                var source = File.ReadAllText(SafePath(root, relative));
                verifiedScriptSources.Add(source);
                return source;
            }
            var refs = Load<ProjectReferences>("References.ref");
            if (refs.TestDataSources == null || refs.TestDataSources.Count == 0)
                throw new AuthoringException("TEST_DATA_GROUP_REQUIRED", "References.ref must contain at least one test-data group; Pixel's native default is 'Group-1'.");
            if (runtimeContext != null) ValidateRuntimeReferences(refs.EditorReferences, runtimeContext.PixelHome);
            var ids = new HashSet<string>();
            var processScript = compiler.Start(compiler.ResolveType(project.Namespace + ".ProcessDataModel"),
                ReadScript("Scripts/InitializeEnvironment.csx"));
            compiler.Continue(processScript, "InitializeDefault();");
            var process = Load<Entity>("Automation.proc");
            var applicationIds = process.GetComponentsOfType<IApplicationEntity>(Pixel.Automation.Core.Enums.SearchScope.Descendants)
                .Select(a => a.ApplicationId).ToHashSet();
            CheckGraph(process, processScript);
            var sources = new Dictionary<string, (TestDataSource Data, Type Type)>();
            foreach (var sourceId in refs.TestDataSources.SelectMany(g => g.Collection))
            {
                if (sources.ContainsKey(sourceId)) throw new AuthoringException("DUPLICATE_SOURCE", "Duplicate data source in manifest.");
                var data = Load<TestDataSource>("TestData/" + sourceId + ".dat");
                if (data.DataSourceId != sourceId) throw new AuthoringException("SOURCE_ID", "Data source ID does not match manifest.");
                var type = compiler.ResolveType(data.MetaData.TargetTypeName);
                var sourceScript = compiler.Start(typeof(EmptyModel), ReadScript(data.ScriptFile));
                compiler.CheckReturn(sourceScript, data.DataSource == DataSource.Code ? "return GetDataRows();" :
                    "return GetDataRows(default(Pixel.Automation.Core.TestData.TestDataSource), default(Pixel.Automation.Core.Interfaces.IDataReader));",
                    typeof(IEnumerable<>).MakeGenericType(type));
                if (data.MetaData is CsvDataSourceConfiguration csv)
                    _ = File.ReadAllText(SafePath(root, "TestData/" + csv.TargetFile));
                sources.Add(sourceId, (data, type));
            }
            foreach (var fixtureId in refs.Fixtures)
            {
                var path = "TestCases/" + fixtureId + "/" + fixtureId;
                var fixture = Load<TestFixture>(path + ".fixture");
                var fixtureRoot = Load<Entity>(path + ".proc");
                if (fixture.FixtureId != fixtureId || fixtureRoot.Tag != fixtureId)
                    throw new AuthoringException("FIXTURE_ID", "Fixture metadata/root IDs do not match manifest.");
                if (fixtureRoot.Components.OfType<TestCaseEntity>().Any())
                    throw new AuthoringException("EMBEDDED_TEST", "Fixture process must not embed test roots.");
                var initialization = ReadScript(fixture.ScriptFile);
                CheckGraph(fixtureRoot, compiler.Start(typeof(EmptyModel), initialization));
                foreach (var testId in fixture.TestCases)
                {
                    var testPath = "TestCases/" + fixtureId + "/" + testId + "/" + testId;
                    var test = Load<TestCase>(testPath + ".test");
                    var tree = Load<Entity>(testPath + ".proc");
                    // Designer creates a new, empty TestCaseEntity with its component
                    // type tag. Opening it for editing later replaces the tag with the
                    // native case ID. Both are valid representations of the same case;
                    // the directory and metadata IDs remain the authoritative identity.
                    if (test.FixtureId != fixtureId || test.TestCaseId != testId ||
                        (tree.Tag != testId && tree.Tag != "TestCase"))
                        throw new AuthoringException("TEST_ID", "Test metadata/root IDs do not match its path.");
                    var unassigned = test.TestDataId is null or "";
                    if (!unassigned && !sources.TryGetValue(test.TestDataId!, out _))
                        throw new AuthoringException("SOURCE_NOT_IN_MANIFEST",
                            $"Test case '{testId}' in fixture '{fixtureId}' references unregistered data source '{test.TestDataId}'.");
                    var modelType = unassigned ? typeof(EmptyModel) : sources[test.TestDataId!].Type;
                    try
                    {
                        var script = compiler.Start(modelType, initialization);
                        script = compiler.Continue(script, ReadScript(test.ScriptFile));
                        CheckGraph(tree, script);
                    }
                    catch (AuthoringException ex) when (unassigned && ex.Diagnostic.Code == "SCRIPT_COMPILATION")
                    {
                        throw new AuthoringException("SCRIPT_COMPILATION",
                            $"Test case '{testId}' in fixture '{fixtureId}' was compiled against EmptyModel because it has no TestDataId. If the script uses row data, select a compatible registered source. Compiler error: {ex.Message}",
                            file: ex.Diagnostic.File, line: ex.Diagnostic.Line);
                    }
                }
            }

            if (runtimeContext != null)
                PluginScriptDependencies.ValidateNativeProject(refs, runtimeContext.PixelHome,
                    modelSpec.DataModels.Values, verifiedScriptSources);

            Script CheckGraph(Component component, Script script, string? applicationId = null)
            {
                if (component is SequenceEntity sequence)
                {
                    applicationId = sequence.TargetAppId;
                    if (string.IsNullOrWhiteSpace(applicationId) || !applicationIds.Contains(applicationId))
                        throw new AuthoringException("SEQUENCE_APPLICATION", "Sequence must reference an application in the project application pool.");
                }
                if (component is ControlEntity scopedControl && scopedControl.ApplicationId != applicationId)
                    throw new AuthoringException("CONTROL_APPLICATION", "Control does not match its enclosing application sequence.");
                if (!ids.Add(component.Id)) throw new AuthoringException("DUPLICATE_COMPONENT_ID", $"Duplicate component ID: {component.Id}");
                if (component is ControlEntity control &&
                    !refs.ControlReferences.Any(r => r.ControlId == control.ControlId && r.ApplicationId == control.ApplicationId))
                    throw new AuthoringException("CONTROL_NOT_IN_MANIFEST", "Control reference is missing from References.ref.");
                foreach (var property in ComponentCatalog.Properties(component.GetType()))
                {
                    if (property.GetValue(component) is not Argument argument || !argument.IsConfigured()) continue;
                    if (!argument.AllowedModes.HasFlag(argument.Mode))
                        throw new AuthoringException("ARGUMENT_MODE_NOT_ALLOWED", "Serialized argument mode is not permitted.");
                    if (argument.Mode == ArgumentMode.Scripted)
                        compiler.CheckReturn(script, ReadScript(argument.ScriptFile), ArgumentScripts.ReturnType(argument));
                    else if (argument.Mode == ArgumentMode.DataBound)
                        compiler.ValidateBinding(script, argument.GetArgumentType(),
                            argument.GetType().GetGenericTypeDefinition() == typeof(OutArgument<>), argument.PropertyPath, "auto");
                }
                foreach (var propertyName in component.GetType().GetCustomAttribute<ScriptableAttribute>()?.ScriptFiles ?? [])
                {
                    var file = (string?)component.GetType().GetProperty(propertyName)!.GetValue(component);
                    if (file == null) throw new AuthoringException("SCRIPT_MISSING", "Component script reference is missing.");
                    var code = ReadScript(file);
                    if (component is IfEntity or WhileLoopEntity or DoWhileLoopEntity)
                        compiler.CheckReturn(script, code, typeof(bool));
                    else if (component is ForLoopEntity)
                        throw new AuthoringException("FOR_LOOP_NOT_SUPPORTED", "For-loop verification is not supported.");
                    else script = compiler.Continue(script, code);
                }
                if (component is Entity entity)
                {
                    foreach (var child in entity.Components.Cast<Component>())
                    {
                        var next = CheckGraph(child, script, applicationId);
                        // Branch declarations are not unconditionally available after the conditional/loop.
                        if (component is not (IfEntity or LoopEntity or TestFixtureEntity or Pixel.Automation.Core.Components.Entities.ProcessRootEntity))
                            script = next;
                    }
                }
                if (component is GroupEntity group && group.GroupActor != null)
                    CheckGraph(group.GroupActor, script, applicationId);
                return script;
            }
        }
    }

    public static string ClassifyProject(string projectDirectory)
    {
        var serializer = new NativeSerializer();
        var project = serializer.Deserialize<AutomationProject>(Directory.GetFiles(projectDirectory, "*.atm").Single());
        var runnable = false;
        foreach (var version in project.AvailableVersions)
        {
            var root = Path.Combine(projectDirectory, version.ToString());
            var refs = serializer.Deserialize<ProjectReferences>(Path.Combine(root, "References.ref"));
            var sourceIds = refs.TestDataSources.SelectMany(group => group.Collection).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var fixtureId in refs.Fixtures)
            {
                var fixturePath = Path.Combine(root, "TestCases", fixtureId, fixtureId);
                var fixture = serializer.Deserialize<TestFixture>(fixturePath + ".fixture");
                if (fixture.IsMuted || fixture.IsDeleted) continue;
                foreach (var testId in fixture.TestCases)
                {
                    var test = serializer.Deserialize<TestCase>(Path.Combine(root, "TestCases", fixtureId, testId, testId + ".test"));
                    if (!test.IsMuted && !test.IsDeleted && !string.IsNullOrWhiteSpace(test.TestDataId) && sourceIds.Contains(test.TestDataId))
                        runnable = true;
                }
            }
        }
        if (runnable) return "runnable";
        var hasFixtures = project.AvailableVersions.Any(version =>
        {
            var refs = serializer.Deserialize<ProjectReferences>(Path.Combine(projectDirectory, version.ToString(), "References.ref"));
            return refs.Fixtures.Count > 0;
        });
        return hasFixtures ? "not-runnable" : "scaffold";
    }

    public static void ValidateRuntimeReferences(EditorReferences references, string pixelHome)
    {
        var groups = new (string Name, IEnumerable<string> Paths)[]
        {
            ("common", references.CommonEditorReferences), ("code", references.CodeEditorReferences),
            ("script-editor", references.ScriptEditorReferences), ("script-engine", references.ScriptEngineReferences)
        };
        foreach (var (name, paths) in groups)
        foreach (var reference in paths)
        {
            var full = Path.GetFullPath(Path.Combine(pixelHome, reference));
            var relative = Path.GetRelativePath(Path.GetFullPath(pixelHome), full);
            if (Path.IsPathRooted(relative) || relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) || !File.Exists(full) || HasLinkedPath(pixelHome, full))
                throw new AuthoringException("DESIGNER_REFERENCE_MISSING", $"The {name} reference '{reference}' does not resolve to an assembly in selected runtime '{pixelHome}'. Expected: '{full}'.", property: reference);
            try
            {
                _ = AssemblyName.GetAssemblyName(full);
            }
            catch (Exception ex) when (ex is BadImageFormatException or FileLoadException or FileNotFoundException or IOException or UnauthorizedAccessException)
            {
                throw new AuthoringException("DESIGNER_REFERENCE_INVALID", $"The {name} reference '{reference}' is not a readable managed assembly in selected runtime '{pixelHome}': {ex.GetBaseException().Message}", property: reference);
            }
        }
    }

    private static bool HasLinkedPath(string root, string fullPath)
    {
        var rootPath = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var relative = Path.GetRelativePath(rootPath, Path.GetFullPath(fullPath));
        var current = Path.GetFullPath(root);
        if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) return true;
        foreach (var part in relative.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, part);
            if ((File.Exists(current) || Directory.Exists(current)) && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                return true;
        }
        return false;
    }

    private static string SafePath(string root, string relative)
    {
        var path = Path.GetFullPath(Path.Combine(root, relative));
        if (!path.StartsWith(Path.GetFullPath(root) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new AuthoringException("ARTIFACT_PATH", "Artifact reference leaves the project version directory.");
        if (!File.Exists(path)) throw new AuthoringException("ARTIFACT_MISSING", $"Missing artifact: {relative}");
        return path;
    }
}


