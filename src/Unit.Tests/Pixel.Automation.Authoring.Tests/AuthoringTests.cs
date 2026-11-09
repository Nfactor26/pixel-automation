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
        var report = new ProjectExporter().Export(Example(), new(), scratch);
        Assert.That(report.Diagnostics, Is.Empty, string.Join("\n", report.Diagnostics));
        ProjectExporter.VerifyNative(Path.GetDirectoryName(report.ProjectFile!)!);
        var roots = Directory.GetFiles(scratch, "*.proc", SearchOption.AllDirectories);
        Assert.That(roots, Has.Length.EqualTo(3));
        Assert.That(File.ReadAllText(roots.Single(p => Path.GetFileName(p) == "Automation.proc")), Does.Not.Contain("TestFixtureEntity"));
        Assert.That(report.Provenance, Has.Count.EqualTo(3));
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



