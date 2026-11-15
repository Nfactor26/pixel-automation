using NUnit.Framework;
using Pixel.Automation.Authoring;
using Pixel.Automation.Core;
using Pixel.Automation.Core.Arguments;
using Pixel.Automation.Core.Components.Decisions;
using Pixel.Automation.Web.Playwright.Components;
using Pixel.Automation.Scripting.Components;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Pixel.Automation.Authoring.Tests;
public class AuthoringTests
{
    private string scratch = "";
    [SetUp] public void Setup() => scratch = Path.Combine(Path.GetTempPath(), "pixel-authoring-tests-" + Guid.NewGuid());
    [TearDown] public void Cleanup() { if (Directory.Exists(scratch)) Directory.Delete(scratch, true); }
    internal static AutomationSpec Example() => new()
    {
        Name = "Authoring Smoke", Namespace = "Pixel.Generated.Smoke",
        DataModels = new()
        {
            ["ProcessDataModel.cs"] = """
namespace Pixel.Generated.Smoke;
public class ProcessDataModel { }
""",
            ["Row.cs"] = """
namespace Pixel.Generated.Smoke;
public class Row { public bool DeleteFile { get; set; } public string FilePath { get; set; } = ""; }
"""
        },
        DataSources = [new() { Key = "rows", Name = "Rows", RowType = "Pixel.Generated.Smoke.Row",
            Code = "System.Collections.Generic.IEnumerable<Row> GetDataRows() { yield return new Row { DeleteFile = true }; yield return new Row { DeleteFile = false }; }" }],
        Fixtures = [new() { Key = "fixture", Name = "Fixture", Tests = [new() {
            Key = "test", Name = "Conditional flow", DataSource = "rows", Initialization = "bool observed = false;",
            Steps = [
                new() { Key = "assign", Component = typeof(ExecuteInlineScriptActorComponent).FullName!,
                    ScenarioStepKey = "edit-record",
                    ScenarioCheckKeys = ["saved-status"],
                    Scripts = new() { ["ScriptFile"] = "observed = DeleteFile;" } },
                new() { Key = "if", Component = typeof(IfEntity).FullName!,
                    Scripts = new() { ["ScriptFile"] = "return observed;" },
                    Slots = new() { ["Then"] = [new() { Key = "then", Component = typeof(ExecuteInlineScriptActorComponent).FullName!,
                        Scripts = new() { ["ScriptFile"] = "observed = false;" } }] } }
            ]
        }] }]
    };
    [Test] public void NativeProjectSeparatesTreesAndReloads()
    {
        var spec = Example();
        spec.Fixtures[0].Initialization = "int fixtureValue = 0;";
        spec.Fixtures[0].Setup = [new() { Key = "fixture-assign", Component = typeof(ExecuteInlineScriptActorComponent).FullName!,
            Scripts = new() { ["ScriptFile"] = "fixtureValue++;" } }];
        spec.Fixtures[0].Tests[0].Steps.Add(new() { Key = "print-observed",
            Component = typeof(Pixel.Automation.Core.Components.Helpers.ConsoleOutputActorComponent).FullName!,
            Arguments = new() { ["Message"] = new() { Mode = "script", TemplateBody = "return observed.ToString();" } } });
        var report = new ProjectExporter().Export(spec, new(), scratch);
        Assert.That(report.Diagnostics, Is.Empty, string.Join("\n", report.Diagnostics));
        ProjectExporter.VerifyNative(Path.GetDirectoryName(report.ProjectFile!)!);
        var roots = Directory.GetFiles(scratch, "*.proc", SearchOption.AllDirectories);
        Assert.That(roots, Has.Length.EqualTo(3));
        Assert.That(File.ReadAllText(roots.Single(p => Path.GetFileName(p) == "Automation.proc")), Does.Not.Contain("TestFixtureEntity"));
        var version = Path.Combine(Path.GetDirectoryName(report.ProjectFile!)!, spec.Version);
        foreach (var process in roots.Where(path => Path.GetFileName(path) != "Automation.proc"))
        {
            var ownerDirectory = Path.GetRelativePath(version, Path.GetDirectoryName(process)!).Replace('\\', '/');
            var scriptReferences = Regex.Matches(File.ReadAllText(process), "\"ScriptFile\":\\s*\"([^\"]+)\"");
            Assert.That(scriptReferences, Has.Count.EqualTo(ownerDirectory.Count(c => c == '/') == 1 ? 1 : 4));
            foreach (Match reference in scriptReferences)
            {
                var scriptPath = reference.Groups[1].Value;
                Assert.That(Path.GetDirectoryName(scriptPath)!.Replace('\\', '/'), Is.EqualTo(ownerDirectory));
                Assert.That(File.Exists(Path.Combine(version, scriptPath)), Is.True, scriptPath);
            }
        }
        Assert.That(report.Provenance, Has.Count.EqualTo(5));
        var mapped = report.Provenance.Values.Single(origin => origin.ScenarioStepKey == "edit-record");
        Assert.That(mapped.ScenarioCheckKeys, Is.EqualTo(new[] { "saved-status" }));
        var nativeProvenance = SpecJson.Read<Dictionary<string, StepOrigin>>(Path.Combine(Path.GetDirectoryName(report.ProjectFile!)!, Example().Version, "Temp", "provenance.json"));
        Assert.That(nativeProvenance.Values.Single(origin => origin.ScenarioStepKey == "edit-record").ComponentId, Is.EqualTo(mapped.ComponentId));
    }
    [Test] public void WorkflowPlanCarriesScenarioStepAndCheckKeysIntoNativeProvenance()
    {
        var plan = new WorkflowPlan
        {
            Name = "Scenario provenance",
            Namespace = "Pixel.Generated.Provenance",
            Fixtures = [new WorkflowFixturePlan
            {
                Key = "fixture",
                Name = "Fixture",
                Tests = [new WorkflowTestPlan
                {
                    Key = "case",
                    Name = "Case",
                    DataSource = "empty",
                    Sequences = [new SequencePlan
                    {
                        Key = "sequence",
                        Name = "Actions",
                        Application = "app",
                        Actions = [new WorkflowActionPlan
                        {
                            Key = "implementation-write",
                            ScenarioStepKey = "edit-record",
                            ScenarioCheckKeys = ["saved-status"],
                            Component = typeof(ExecuteInlineScriptActorComponent).FullName!,
                            Scripts = new() { ["ScriptFile"] = "return;" }
                        }]
                    }]
                }]
            }]
        };
        var spec = WorkflowPlanCompiler.Compile(plan);
        var step = spec.Fixtures[0].Tests[0].Steps[0].Slots["Children"][0];
        Assert.That(step.ScenarioStepKey, Is.EqualTo("edit-record"));
        Assert.That(step.ScenarioCheckKeys, Is.EqualTo(new[] { "saved-status" }));
    }
    [Test] public void InvalidScriptDoesNotPublishPartialProject()
    {
        var spec = Example();
        spec.Fixtures[0].Tests[0].Steps[0].Scripts["ScriptFile"] = "observed = MissingValue;";
        var report = new ProjectExporter().Export(spec, new(), scratch);
        Assert.That(report.Diagnostics[0].Code, Is.EqualTo("SCRIPT_COMPILATION"));
        Assert.That(Directory.Exists(scratch), Is.False);
    }
    [Test] public void ExistingOutputIsPreserved()
    {
        Directory.CreateDirectory(scratch);
        File.WriteAllText(Path.Combine(scratch, "keep.txt"), "preserve");
        var report = new ProjectExporter().Export(Example(), new(), scratch);
        Assert.That(report.Diagnostics[0].Code, Is.EqualTo("OUTPUT_EXISTS"));
        Assert.That(File.ReadAllText(Path.Combine(scratch, "keep.txt")), Is.EqualTo("preserve"));
    }
    [Test] public void RegexTypePrecedesNativeTemplateGeneration()
    {
        var c = new ExpectToHaveTextActorComponent();
        var argument = ArgumentScripts.SelectType(c.Text, c.GetType().GetProperty("Text")!, typeof(Regex));
        Assert.That(argument, Is.TypeOf<InArgument<Regex>>());
        var code = ArgumentScripts.Generate(argument, "return new Regex(@\"^Order [0-9]+$\");");
        using var compiler = new CompilationSession(Example());
        compiler.CheckReturn(compiler.Start(typeof(Pixel.Automation.Core.TestData.EmptyModel), ""), code, typeof(Func<Regex>));
        Assert.That(code, Does.Contain("Func<Regex>"));
    }
    [Test] public void AllowedTypesRejectUnsupportedType()
    {
        var c = new ExpectToHaveTextActorComponent();
        Assert.Throws<AuthoringException>(() => ArgumentScripts.SelectType(c.Text, c.GetType().GetProperty("Text")!, typeof(int)));
    }
    [Test] public void FixedTypeRejectsRetyping()
    {
        var c = new ClickActorComponent();
        Assert.Throws<AuthoringException>(() => ArgumentScripts.SelectType(c.ClickOptions, c.GetType().GetProperty("ClickOptions")!, typeof(string)));
    }
    [Test] public void OutputTemplateCompilesAgainstDeclaredVariable()
    {
        using var compiler = new CompilationSession(Example());
        var script = compiler.Start(typeof(Pixel.Automation.Core.TestData.EmptyModel), "bool visible = false;");
        compiler.CheckReturn(script, ArgumentScripts.Generate(new OutArgument<bool>(), "visible = argumentValue;"), typeof(Action<bool>));
    }
    [Test] public void ValidationDoesNotExecuteInitialization()
    {
        var spec = Example();
        Directory.CreateDirectory(scratch);
        var sentinel = Path.Combine(scratch, "must-not-exist");
        spec.Fixtures[0].Tests[0].Initialization += "System.IO.File.WriteAllText(" + JsonSerializer.Serialize(sentinel) + ", \"bad\");";
        var result = new ProjectExporter().Validate(spec, new());
        Assert.That(result.Diagnostics, Is.Empty, string.Join("\n", result.Diagnostics));
        Assert.That(File.Exists(sentinel), Is.False);
    }
    [Test] public void UnknownSourceIsRejected()
    {
        var spec = Example(); spec.Fixtures[0].Tests[0].DataSource = "missing";
        Assert.That(new ProjectExporter().Validate(spec, new()).Diagnostics[0].Code, Is.EqualTo("DATA_SOURCE_NOT_FOUND"));
    }
    [Test] public void DuplicateKeysAreRejected()
    {
        var spec = Example(); spec.Fixtures[0].Tests[0].Steps[0].Key = "rows";
        Assert.That(new ProjectExporter().Validate(spec, new()).Diagnostics[0].Code, Is.EqualTo("DUPLICATE_KEY"));
    }
    [Test] public void TypedScriptMustReturnAValue()
    {
        using var compiler = new CompilationSession(Example());
        var script = compiler.Start(typeof(Pixel.Automation.Core.TestData.EmptyModel), "");
        var error = Assert.Throws<AuthoringException>(() => compiler.CheckReturn(script, "bool value = true;", typeof(bool)));
        Assert.That(error!.Diagnostic.Code, Is.EqualTo("SCRIPT_RESULT_REQUIRED"));
    }

    [Test] public void OutputBindingDoesNotRequireNamespaceImports()
    {
        using var compiler = new CompilationSession(Example());
        var script = compiler.Start(typeof(Pixel.Automation.Core.TestData.EmptyModel),
            "System.IO.DirectoryInfo directory = null;");
        Assert.DoesNotThrow(() => compiler.ValidateBinding(script, typeof(System.IO.DirectoryInfo), true, "directory", "script"));
    }

    [Test] public void BindingRejectsImplicitNumericConversion()
    {
        using var compiler = new CompilationSession(Example());
        var script = compiler.Start(typeof(Pixel.Automation.Core.TestData.EmptyModel), "int count = 1;");
        var error = Assert.Throws<AuthoringException>(() => compiler.ValidateBinding(script, typeof(long), false, "count", "script"));
        Assert.That(error!.Diagnostic.Code, Is.EqualTo("BINDING_TYPE"));
    }

    [Test] public void BindingRejectsShadowedModelProperty()
    {
        using var compiler = new CompilationSession(Example());
        var script = compiler.Start(compiler.ResolveType("Row"), "bool DeleteFile = false;");
        var error = Assert.Throws<AuthoringException>(() => compiler.ValidateBinding(script, typeof(bool), false, "DeleteFile", "model"));
        Assert.That(error!.Diagnostic.Code, Is.EqualTo("BINDING_SHADOWED"));
    }

    [Test] public void BindingRespectsDeclaredScope()
    {
        using var compiler = new CompilationSession(Example());
        var script = compiler.Start(compiler.ResolveType("Row"), "");
        compiler.ValidateBinding(script, typeof(string), true, "FilePath", "model");
        var error = Assert.Throws<AuthoringException>(() => compiler.ValidateBinding(script, typeof(string), true, "FilePath", "script"));
        Assert.That(error!.Diagnostic.Code, Is.EqualTo("BINDING_SCOPE"));
    }

    [Test] public void CustomClosedGenericArgumentUsesNativeTemplate()
    {
        using var compiler = new CompilationSession(Example());
        var type = compiler.ResolveType("System.Collections.Generic.List<Pixel.Generated.Smoke.Row>");
        var argument = (Argument)Activator.CreateInstance(typeof(InArgument<>).MakeGenericType(type))!;
        compiler.CheckReturn(compiler.Start(typeof(Pixel.Automation.Core.TestData.EmptyModel), ""),
            ArgumentScripts.Generate(argument, "return new System.Collections.Generic.List<Row>();"),
            typeof(Func<>).MakeGenericType(type));
    }

    [Test] public void AsyncDelegateUsesNativeTemplate()
    {
        using var compiler = new CompilationSession(Example());
        var argument = new FuncArgument<Func<string, Task>>();
        compiler.CheckReturn(compiler.Start(typeof(Pixel.Automation.Core.TestData.EmptyModel), ""),
            ArgumentScripts.Generate(argument, "await Task.CompletedTask;"), typeof(Func<string, Task>));
    }

    [Test] public void CatalogueIncludesPlaywrightOptionFields()
    {
        var json = JsonSerializer.Serialize(new ComponentCatalog().Describe(), SpecJson.Options);
        Assert.That(json, Does.Contain("\"Timeout\""));
        Assert.That(json, Does.Contain("unsupported-for-loop"));
    }

    [Test] public void CatalogueIncludesWindowsUiaAndCoreWorkflowComponents()
    {
        var catalog = new ComponentCatalog();

        Assert.DoesNotThrow(() => catalog.Resolve(typeof(Pixel.Automation.UIA.Components.InvokeActorComponent).FullName!));
        Assert.DoesNotThrow(() => catalog.Resolve(typeof(Pixel.Automation.Core.Components.Loops.ForLoopEntity).FullName!));
        Assert.DoesNotThrow(() => catalog.Resolve(typeof(Pixel.Automation.Core.Components.Loops.ForEachLoopEntity).FullName!));
        Assert.DoesNotThrow(() => catalog.Resolve(typeof(Pixel.Automation.Core.Components.Decisions.IfEntity).FullName!));
        Assert.DoesNotThrow(() => catalog.Resolve(typeof(Pixel.Automation.Scripting.Components.ExecuteInlineScriptActorComponent).FullName!));
        Assert.DoesNotThrow(() => catalog.Resolve(typeof(Pixel.Automation.Core.Components.LaunchApplicationActorComponent).FullName!));
        Assert.DoesNotThrow(() => catalog.Resolve(typeof(Pixel.Automation.Web.Playwright.Components.GotoActorComponent).FullName!));
    }
}



