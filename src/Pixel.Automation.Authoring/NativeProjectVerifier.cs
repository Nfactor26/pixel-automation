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
using NativeSerializer = Pixel.Automation.RunTime.Serialization.JsonSerializer;

namespace Pixel.Automation.Authoring;

/// <summary>Checks the files actually exported, including C# and cross-file references; never executes scripts.</summary>
public static class NativeProjectVerifier
{
    public static void Verify(string projectDirectory)
    {
        var serializer = new NativeSerializer();
        var project = serializer.Deserialize<AutomationProject>(Directory.GetFiles(projectDirectory, "*.atm").Single());
        foreach (var version in project.AvailableVersions)
        {
            var root = Path.Combine(projectDirectory, version.ToString());
            var modelSpec = new AutomationSpec
            {
                Namespace = project.Namespace,
                DataModels = Directory.GetFiles(Path.Combine(root, "DataModel"), "*.cs")
                    .ToDictionary(p => Path.GetFileName(p), File.ReadAllText)
            };
            using var compiler = new CompilationSession(modelSpec);
            T Load<T>(string relative) where T : new()
            {
                var content = File.ReadAllText(SafePath(root, relative));
                content = Regex.Replace(content, Regex.Escape(project.Namespace) + @"_\d+",
                    compiler.ModelAssembly.GetName().Name!);
                return serializer.DeserializeContent<T>(content);
            }
            string ReadScript(string relative) => File.ReadAllText(SafePath(root, relative));
            var refs = Load<ProjectReferences>("References.ref");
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
                    _ = ReadScript("TestData/" + csv.TargetFile);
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
                    if (test.FixtureId != fixtureId || test.TestCaseId != testId || tree.Tag != testId)
                        throw new AuthoringException("TEST_ID", "Test metadata/root IDs do not match its path.");
                    if (!sources.TryGetValue(test.TestDataId, out var source))
                        throw new AuthoringException("SOURCE_NOT_IN_MANIFEST", "Test references an unlisted data source.");
                    var script = compiler.Start(source.Type, initialization);
                    script = compiler.Continue(script, ReadScript(test.ScriptFile));
                    CheckGraph(tree, script);
                }
            }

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

    private static string SafePath(string root, string relative)
    {
        var path = Path.GetFullPath(Path.Combine(root, relative));
        if (!path.StartsWith(Path.GetFullPath(root) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new AuthoringException("ARTIFACT_PATH", "Artifact reference leaves the project version directory.");
        if (!File.Exists(path)) throw new AuthoringException("ARTIFACT_MISSING", $"Missing artifact: {relative}");
        return path;
    }
}


