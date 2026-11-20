using NUnit.Framework;
using Pixel.Automation.Authoring;
using System.Diagnostics;
using System.Text.Json;

namespace Pixel.Automation.Authoring.Tests;

[TestFixture]
public sealed class ControlCandidateResolverTests
{
    private static StepRequest Request(string app = "app-one", string text = "click Save button") => new()
    {
        ApplicationHint = app,
        Steps = [new InstructionStep { InstructionId = "save-step", Order = 1, Text = text, ControlIntent = "required" }]
    };

    private static AuthoringContext Context()
    {
        var app = new ApplicationResource("app-one", "app-one", "Application One", "app-one.app")
            { Screens = [new ScreenResource("Home", "screen-home")] };
        return new AuthoringContext { Applications = [app] };
    }

    [Test]
    public void MissingCaptureCanBeAddedAndSameRequestResolvesAfterRefresh()
    {
        var context = Context();
        var request = Request();
        var blocked = new ControlCandidateResolver(context).Resolve(request);
        Assert.That(blocked.Steps[0].Status, Is.EqualTo("capture-required"));
        Assert.That(blocked.Steps[0].CaptureRequest!.Application, Is.EqualTo("app-one"));
        Assert.That(blocked.Steps[0].CaptureRequest!.Screen, Is.EqualTo("Home"));
        Assert.That(blocked.Steps[0].CaptureRequest!.BlockedStepKey, Is.EqualTo("save-step"));
        context.Controls.Add(new ControlResource("save", "app-one", "control-save", "Save button", "v1", "capture.dat")
            { ScreenId = "screen-home", Type = "Button" });
        var resumed = new ControlCandidateResolver(context).Resolve(request);
        Assert.That(resumed.Steps[0].Status, Is.EqualTo("matched"));
        Assert.That(resumed.Steps[0].Candidates[0].Version, Is.EqualTo("v1"));
        Assert.That(resumed.Steps[0].Candidates[0].ScreenName, Is.EqualTo("Home"));
        Assert.That(resumed.Steps[0].Candidates[0].ControlType, Is.EqualTo("Button"));
    }

    [Test]
    public void AmbiguousControlsRequireSelection()
    {
        var context = Context();
        context.Controls.Add(new("save-a", "app-one", "a", "Save button", "v1", "a.dat"));
        context.Controls.Add(new("save-b", "app-one", "b", "Save button", "v1", "b.dat"));
        var result = new ControlCandidateResolver(context).Resolve(Request());
        Assert.That(result.Steps[0].Status, Is.EqualTo("ambiguous"));
        Assert.That(result.Steps[0].Candidates, Has.Count.EqualTo(2));
        var limited = new ControlCandidateResolver(context, topK: 1).Resolve(Request());
        Assert.That(limited.Steps[0].Status, Is.EqualTo("ambiguous"));
        Assert.That(limited.Steps[0].Candidates, Has.Count.EqualTo(1));
    }

    [Test]
    public void WrongApplicationAndVersionPinsAreExplicit()
    {
        var context = Context();
        context.Applications.Add(new ApplicationResource("app-two", "app-two", "Application Two", "app-two.app"));
        context.Controls.Add(new("save", "app-two", "control-save", "Save button", "v2", "capture.dat"));
        var wrongApp = new ControlCandidateResolver(context).Resolve(Request());
        Assert.That(wrongApp.Steps[0].Status, Is.EqualTo("wrong-application"));
        Assert.That(wrongApp.ClarificationRequired, Is.True);
        Assert.That(wrongApp.Steps[0].DiagnosticCode, Is.EqualTo("CONTROL_WRONG_APPLICATION"));
        var chatTurn = new ChatRequestCoordinator(context, new ControlCandidateResolver(context))
            .Prepare(Request(), new AuthoringAliasRegistry());
        Assert.That(chatTurn.Status, Is.EqualTo("clarify"));
        Assert.That(chatTurn.ClarificationRequired, Is.True);
        Assert.That(chatTurn.Resolution.Steps[0].DiagnosticCode, Is.EqualTo("CONTROL_WRONG_APPLICATION"));
        Assert.That(chatTurn.ModelInput, Is.Null);
        context.Applications.RemoveAll(a => a.Id == "app-two");
        context.Controls[0] = context.Controls[0] with { ApplicationId = "app-one" };
        var request = Request();
        request.ControlVersionPins["save-step"] = "v1";
        var conflict = new ControlCandidateResolver(context).Resolve(request).Steps[0];
        Assert.That(conflict.Status, Is.EqualTo("version-conflict"));
        Assert.That(conflict.Clarification, Does.Contain("v1").And.Contain("v2"));
    }

    [Test]
    public void CaptureRequestUsesSelectedScreenNameOrIdAndRequiresAChoiceWhenMissing()
    {
        var context = Context();
        context.Applications[0].Screens.Add(new ScreenResource("Invoices", "screen-invoices"));
        var request = Request();
        request.ScreenHint = "Invoices";
        var result = new ControlCandidateResolver(context).Resolve(request).Steps[0];
        Assert.That(result.CaptureRequest!.Screen, Is.EqualTo("Invoices"));

        request.ScreenHint = "screen-invoices";
        result = new ControlCandidateResolver(context).Resolve(request).Steps[0];
        Assert.That(result.CaptureRequest!.Screen, Is.EqualTo("Invoices"));

        request.ScreenHint = null;
        result = new ControlCandidateResolver(context).Resolve(request).Steps[0];
        Assert.That(result.CaptureRequest!.Screen, Is.Null);
        Assert.That(result.Clarification, Does.Contain("Select the application screen"));
    }

    [Test]
    public void NativePinSelectsPinnedVersionAndRequestDisagreementBlocksChatInput()
    {
        var context = Context();
        context.Controls.Add(new("save-v1", "app-one", "control-save", "Save button", "1.0", "v1.dat"));
        context.Controls.Add(new("save-v2", "app-one", "control-save", "Save button", "2.0", "v2.dat"));
        var request = Request();
        request.NativeControlVersionPins["app-one/control-save"] = "2.0";
        Assert.That(new ControlCandidateResolver(context).Resolve(request).Steps[0].Candidates[0].Version, Is.EqualTo("2.0"));
        request.ControlVersionPins["save-step"] = "1.0";
        var turn = new ChatRequestCoordinator(context, new ControlCandidateResolver(context)).Prepare(request, new AuthoringAliasRegistry());
        Assert.That(turn.Resolution.Steps[0].DiagnosticCode, Is.EqualTo("CONTROL_VERSION_CONFLICT"));
        Assert.That(turn.ModelInput, Is.Null);
    }

    [Test]
    public void UnpinnedIdentityUsesHighestNumericVersionRatherThanTextOrderOrMatchScore()
    {
        var context = Context();
        context.Controls.Add(new("save-1-2", "app-one", "control-save", "Save button", "1.2.0.0", "v1.2.dat"));
        context.Controls.Add(new("save-1-10", "app-one", "control-save", "Save button", "1.10.0.0", "v1.10.dat"));
        var request = Request();
        var latest = new ControlCandidateResolver(context).Resolve(request).Steps.Single().Candidates.Single();
        Assert.That(latest.Version, Is.EqualTo("1.10.0.0"));

        request.NativeControlVersionPins["app-one/control-save"] = "1.2.0.0";
        var pinned = new ControlCandidateResolver(context).Resolve(request).Steps.Single().Candidates.Single();
        Assert.That(pinned.Version, Is.EqualTo("1.2.0.0"));
    }

    [Test]
    public void WeakMatchRequestsCaptureAndCaseAmbiguousScreenRequiresClarification()
    {
        var context = Context();
        context.Controls.Add(new("invoice", "app-one", "invoice", "Invoice number", "1.0", "invoice.dat"));
        var request = Request(text: "click Approve invoice button");
        var weak = new ControlCandidateResolver(context).Resolve(request).Steps[0];
        Assert.That(weak.DiagnosticCode, Is.EqualTo("CONTROL_CAPTURE_REQUIRED"));
        Assert.That(weak.CaptureRequest, Is.Not.Null);

        context.Applications[0].Screens.Add(new ScreenResource("Invoices", "screen-invoices"));
        context.Applications[0].Screens.Add(new ScreenResource("invoices", "screen-invoices-lower"));
        request.ScreenHint = "invoices";
        var selected = new ControlCandidateResolver(context).Resolve(request).Steps[0];
        Assert.That(selected.CaptureRequest!.Screen, Is.EqualTo("invoices"));
        request.ScreenHint = "INVOICES";
        var ambiguous = new ControlCandidateResolver(context).Resolve(request).Steps[0];
        Assert.That(ambiguous.DiagnosticCode, Is.EqualTo("SCREEN_AMBIGUOUS"));
    }

    [Test]
    public void CliHonorsPinsCaptureThresholdAndResolvedScreens()
    {
        var root = Path.Combine(Path.GetTempPath(), "pixel-authoring-t05-" + Guid.NewGuid().ToString("N"));
        try
        {
            var contextDirectory = Path.Combine(root, "context");
            Directory.CreateDirectory(contextDirectory);
            var context = new AuthoringContext
            {
                PixelHome = root,
                ApplicationsDirectory = Path.Combine(root, "Applications"),
                Applications = [new("app-one", "app-one", "Application One", "app-one.app")
                    { Screens = [new("Invoices", "screen-upper"), new("invoices", "screen-lower")] }],
                Controls =
                [
                    new("invoice-v1", "app-one", "invoice", "Approve invoice button", "1.0", "v1.dat") { ScreenId = "screen-upper" },
                    new("invoice-v2", "app-one", "invoice", "Approve invoice button", "2.0", "v2.dat") { ScreenId = "screen-upper" },
                    new("weak", "app-one", "weak", "Invoice number", "1.0", "weak.dat") { ScreenId = "screen-lower" }
                ]
            };
            SpecJson.Write(Path.Combine(contextDirectory, "context.json"), context);
            var project = Path.Combine(root, "project");
            Directory.CreateDirectory(project);
            File.WriteAllText(Path.Combine(project, "References.ref"), """
                {"EditorReferences":{},"ControlReferences":[{"ApplicationId":"app-one","ControlId":"invoice","Version":"2.0"}],"PrefabReferences":[],"Fixtures":[],"TestDataSources":[]}
                """);
            var aliases = Path.Combine(root, "aliases.json");
            File.WriteAllText(aliases, "{\"schemaVersion\":1,\"applications\":{},\"controls\":{}}");
            var requestFile = Path.Combine(root, "request.json");
            var request = Request(text: "click Approve invoice button");
            request.ScreenHint = "Invoices";
            SpecJson.Write(requestFile, request);
            var output = Path.Combine(root, "pin-result");
            var result = RunCli("resolve-controls", ["--request", requestFile, "--context", contextDirectory, "--project", project, "--out", output]);
            var resolution = SpecJson.Read<ControlResolutionReport>(Path.Combine(output, "resolution.json"));
            Assert.That(result.ExitCode, Is.Zero);
            Assert.That(resolution.Steps[0].Candidates[0].Version, Is.EqualTo("2.0"));
            Assert.That(resolution.Steps[0].Candidates[0].ScreenName, Is.EqualTo("Invoices"));

            request.ControlAliases["confirm payment"] = ["invoice-v2"];
            request.Steps[0].Text = "click Confirm payment button";
            request.ControlVersionPins["invoice-v1"] = "1.0";
            SpecJson.Write(requestFile, request);
            output = Path.Combine(root, "old-alias-pin-result");
            result = RunCli("prepare-chat-turn", ["--request", requestFile, "--context", contextDirectory, "--project", project, "--aliases", aliases, "--out", output]);
            using (var turn = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "chat-turn.json"))))
            {
                Assert.That(turn.RootElement.GetProperty("resolution").GetProperty("steps")[0].GetProperty("diagnosticCode").GetString(), Is.EqualTo("CONTROL_VERSION_CONFLICT"));
                Assert.That(turn.RootElement.GetProperty("modelInput").ValueKind, Is.EqualTo(JsonValueKind.Null));
            }
            request.ControlVersionPins.Clear();
            request.ControlVersionPins[request.Steps[0].InstructionId] = "2.0";
            request.ControlVersionPins["app-one/invoice"] = "1.0";
            SpecJson.Write(requestFile, request);
            output = Path.Combine(root, "multiple-pin-conflict-result");
            result = RunCli("prepare-chat-turn", ["--request", requestFile, "--context", contextDirectory, "--project", project, "--aliases", aliases, "--out", output]);
            using (var turn = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "chat-turn.json"))))
            {
                Assert.That(turn.RootElement.GetProperty("resolution").GetProperty("steps")[0].GetProperty("diagnosticCode").GetString(), Is.EqualTo("CONTROL_VERSION_CONFLICT"));
                Assert.That(turn.RootElement.GetProperty("modelInput").ValueKind, Is.EqualTo(JsonValueKind.Null));
            }
            request.ControlVersionPins.Clear();
            request.ControlAliases["confirm payment"] = ["invoice-v1"];
            request.Steps[0].Text = "click Confirm payment button";
            SpecJson.Write(requestFile, request);
            output = Path.Combine(root, "alias-evidence-native-pin-selection");
            result = RunCli("resolve-controls", ["--request", requestFile, "--context", contextDirectory, "--project", project, "--out", output]);
            resolution = SpecJson.Read<ControlResolutionReport>(Path.Combine(output, "resolution.json"));
            Assert.That(result.ExitCode, Is.Zero);
            Assert.That(resolution.Steps[0].Status, Is.EqualTo("matched"));
            Assert.That(resolution.Steps[0].Candidates[0].Version, Is.EqualTo("2.0"));

            request.ControlAliases.Clear();
            request.Steps[0].Text = "click Approve invoice button";

            context.Controls.RemoveAll(control => control.Version == "2.0");
            SpecJson.Write(Path.Combine(contextDirectory, "context.json"), context);
            request.ControlVersionPins["save-step"] = "1.0";
            SpecJson.Write(requestFile, request);
            output = Path.Combine(root, "missing-project-pin-result");
            result = RunCli("resolve-controls", ["--request", requestFile, "--context", contextDirectory, "--project", project, "--out", output]);
            resolution = SpecJson.Read<ControlResolutionReport>(Path.Combine(output, "resolution.json"));
            Assert.That(result.ExitCode, Is.EqualTo(2));
            Assert.That(resolution.Steps[0].DiagnosticCode, Is.EqualTo("CONTROL_VERSION_CONFLICT"));
            output = Path.Combine(root, "missing-project-pin-chat-result");
            result = RunCli("prepare-chat-turn", ["--request", requestFile, "--context", contextDirectory, "--project", project, "--aliases", aliases, "--out", output]);
            using (var turn = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "chat-turn.json"))))
            {
                Assert.That(turn.RootElement.GetProperty("resolution").GetProperty("steps")[0].GetProperty("diagnosticCode").GetString(), Is.EqualTo("CONTROL_VERSION_CONFLICT"));
                Assert.That(turn.RootElement.GetProperty("modelInput").ValueKind, Is.EqualTo(JsonValueKind.Null));
            }
            context.Controls.Add(new("second-approve", "app-one", "second-control", "Approve invoice button", "1.0", "second.dat") { ScreenId = "screen-upper" });
            SpecJson.Write(Path.Combine(contextDirectory, "context.json"), context);
            output = Path.Combine(root, "pin-does-not-hide-ambiguity");
            result = RunCli("resolve-controls", ["--request", requestFile, "--context", contextDirectory, "--project", project, "--top-k", "1", "--out", output]);
            resolution = SpecJson.Read<ControlResolutionReport>(Path.Combine(output, "resolution.json"));
            Assert.That(resolution.Steps[0].Status, Is.EqualTo("ambiguous"));

            context.Controls.RemoveAll(control => control.Id == "second-control");
            context.Controls.Add(new("invoice-v2", "app-one", "invoice", "Approve invoice button", "2.0", "v2.dat") { ScreenId = "screen-upper" });
            SpecJson.Write(Path.Combine(contextDirectory, "context.json"), context);
            SpecJson.Write(requestFile, request);
            output = Path.Combine(root, "conflict-result");
            result = RunCli("prepare-chat-turn", ["--request", requestFile, "--context", contextDirectory, "--project", project, "--aliases", aliases, "--out", output]);
            using (var turn = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "chat-turn.json"))))
            {
                Assert.That(result.ExitCode, Is.Zero);
                Assert.That(turn.RootElement.GetProperty("resolution").GetProperty("steps")[0].GetProperty("diagnosticCode").GetString(), Is.EqualTo("CONTROL_VERSION_CONFLICT"));
                Assert.That(turn.RootElement.GetProperty("modelInput").ValueKind, Is.EqualTo(JsonValueKind.Null));
            }

            context.Controls.RemoveAll(control => control.Id == "invoice");
            SpecJson.Write(Path.Combine(contextDirectory, "context.json"), context);
            request.ControlVersionPins.Clear();
            request.ScreenHint = "invoices";
            SpecJson.Write(requestFile, request);
            output = Path.Combine(root, "capture-result");
            result = RunCli("resolve-controls", ["--request", requestFile, "--context", contextDirectory, "--out", output]);
            resolution = SpecJson.Read<ControlResolutionReport>(Path.Combine(output, "resolution.json"));
            Assert.That(result.ExitCode, Is.EqualTo(2));
            Assert.That(resolution.Steps[0].DiagnosticCode, Is.EqualTo("CONTROL_CAPTURE_REQUIRED"));
            Assert.That(resolution.Steps[0].CaptureRequest!.Screen, Is.EqualTo("invoices"));

            request.ScreenHint = "SCREEN-LOWER";
            SpecJson.Write(requestFile, request);
            output = Path.Combine(root, "ambiguous-screen-result");
            result = RunCli("resolve-controls", ["--request", requestFile, "--context", contextDirectory, "--out", output]);
            resolution = SpecJson.Read<ControlResolutionReport>(Path.Combine(output, "resolution.json"));
            Assert.That(result.ExitCode, Is.EqualTo(2));
            Assert.That(resolution.Steps[0].CaptureRequest!.Screen, Is.EqualTo("invoices"));

            context.Applications.Add(new("app-two", "app-two", "Application Two", "app-two.app"));
            context.Controls.RemoveAll(control => control.ApplicationId == "app-one");
            request.ApplicationHint = null;
            request.ScreenHint = "Invoices";
            request.ControlVersionPins.Clear();
            SpecJson.Write(requestFile, request);
            SpecJson.Write(Path.Combine(contextDirectory, "context.json"), context);
            output = Path.Combine(root, "inferred-app-screen-result");
            result = RunCli("resolve-controls", ["--request", requestFile, "--context", contextDirectory, "--out", output]);
            resolution = SpecJson.Read<ControlResolutionReport>(Path.Combine(output, "resolution.json"));
            Assert.That(resolution.Steps[0].CaptureRequest!.Application, Is.EqualTo("app-one"));
            Assert.That(resolution.Steps[0].CaptureRequest!.Screen, Is.EqualTo("Invoices"));
            request.ApplicationHint = null;
            request.ScreenHint = "invoices";
            request.Steps[0].Text = "click Approve invoice button";
            context.Controls.Add(new("wrong-app-control", "app-two", "wrong-control", "Approve invoice button", "1.0", "wrong.dat"));
            SpecJson.Write(Path.Combine(contextDirectory, "context.json"), context);
            request.ScreenHint = "invoices";
            SpecJson.Write(requestFile, request);
            output = Path.Combine(root, "wrong-app-result");
            result = RunCli("prepare-chat-turn", ["--request", requestFile, "--context", contextDirectory, "--aliases", aliases, "--out", output]);
            using (var turn = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "chat-turn.json"))))
            {
                Assert.That(turn.RootElement.GetProperty("resolution").GetProperty("steps")[0].GetProperty("diagnosticCode").GetString(), Is.EqualTo("CONTROL_WRONG_APPLICATION"));
                Assert.That(turn.RootElement.GetProperty("modelInput").ValueKind, Is.EqualTo(JsonValueKind.Null));
            }
            Assert.That(result.ExitCode, Is.Zero);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    private static (int ExitCode, string Output) RunCli(string command, IEnumerable<string> options)
    {
        var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "Pixel.Automation.Authoring.Cli.dll"));
        start.ArgumentList.Add(command);
        foreach (var option in options) start.ArgumentList.Add(option);
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output);
    }
}
