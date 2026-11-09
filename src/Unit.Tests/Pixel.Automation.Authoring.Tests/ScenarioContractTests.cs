using System.Text.Json;
using NUnit.Framework;
using Pixel.Automation.Authoring;

namespace Pixel.Automation.Authoring.Tests;

public class ScenarioContractTests
{
    private const string ValidScenario = """
    {"schemaVersion":1,"key":"billing.approve","title":"Approve invoice","applications":["portal"],"data":{"source":"invoices","inputs":["invoiceNumber"]},"preconditions":[],"steps":[{"key":"open","instruction":"Open invoice"},{"key":"approve","instruction":"Approve","checks":[{"key":"status","observable":"Invoice status","comparison":"equals","expected":"Approved"}]}],"cleanup":[]}
    """;

    private const string ProfileTemplate = """
    {"schemaVersion":1,"key":"{0}","scenarioKey":"billing.approve","environment":"{1}","applications":[{"alias":"portal","workspaceAlias":"{2}","nativeApplicationId":"{3}","plugin":"{4}","launch":{},"screens":[{"name":"invoices","nativeId":"screen-1"}]}],"setupScope":"perDataRow","teardownScope":"perDataRow"}
    """;

    [Test] public void ParsesScenarioAndTwoDifferentProfilesWithoutChangingQAIntent()
    {
        var scenario = ScenarioContracts.ParseScenario(ValidScenario);
        var playwright = ScenarioContracts.ParseProfile(ProfileTemplate.Replace("{0}", "staging").Replace("{1}", "staging").Replace("{2}", "portal-staging").Replace("{3}", "app-1").Replace("{4}", "playwright"));
        var uia = ScenarioContracts.ParseProfile(ProfileTemplate.Replace("{0}", "desktop").Replace("{1}", "qa-windows").Replace("{2}", "portal-desktop").Replace("{3}", "app-2").Replace("{4}", "uia"));
        Assert.That(ScenarioContracts.ValidateBinding(scenario, playwright), Is.Empty);
        Assert.That(ScenarioContracts.ValidateBinding(scenario, uia), Is.Empty);
        Assert.That(scenario.Steps.Select(s => s.Key), Is.EqualTo(new[] { "open", "approve" }));
        Assert.That(scenario.Steps[1].Checks[0].Expected.GetString(), Is.EqualTo("Approved"));
    }

    [Test] public void MissingCheckReportsStepsPath()
    {
        var error = Assert.Throws<ScenarioContractException>(() => ScenarioContracts.ParseScenario(ValidScenario.Replace(",\"checks\":[{\"key\":\"status\",\"observable\":\"Invoice status\",\"comparison\":\"equals\",\"expected\":\"Approved\"}]", "")));
        Assert.That(error!.Diagnostics.Any(d => d.Code == "SCENARIO_CHECK_REQUIRED" && d.Path == "steps"), Is.True);
    }

    [Test] public void DuplicateScenarioKeysIdentifyTheLaterStep()
    {
        var duplicate = ValidScenario.Replace("\"key\":\"approve\"", "\"key\":\"open\"");
        var error = Assert.Throws<ScenarioContractException>(() => ScenarioContracts.ParseScenario(duplicate));
        Assert.That(error!.Diagnostics.Any(d => d.Code == "SCENARIO_DUPLICATE_KEY" && d.Path == "steps[1].key"), Is.True);
    }

    [Test] public void UnknownFieldsReportJsonPath()
    {
        var error = Assert.Throws<ScenarioContractException>(() => ScenarioContracts.ParseScenario(ValidScenario.Replace("\"title\":\"Approve invoice\"", "\"title\":\"Approve invoice\",\"selector\":\"#submit\"")));
        Assert.That(error!.Diagnostics[0].Code, Is.EqualTo("SCENARIO_JSON"));
        Assert.That(error.Diagnostics[0].Path, Does.Contain("selector"));
    }

    [Test] public void MultipleApplicationsRequireStepScope()
    {
        var ambiguous = ValidScenario.Replace("\"portal\"]", "\"portal\",\"admin\"]");
        var error = Assert.Throws<ScenarioContractException>(() => ScenarioContracts.ParseScenario(ambiguous));
        Assert.That(error!.Diagnostics.Any(d => d.Code == "SCENARIO_APPLICATION_AMBIGUOUS" && d.Path == "steps[0].application"), Is.True);
    }

    [Test] public void CheckedInScenarioBindsToBothCheckedInProfiles()
    {
        var root = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "examples/authoring/scenarios/billing-approve.json"))) root = root.Parent;
        Assert.That(root, Is.Not.Null);
        var scenario = ScenarioContracts.ParseScenario(File.ReadAllText(Path.Combine(root!.FullName, "examples/authoring/scenarios/billing-approve.json")));
        var bindings = new List<(string Alias, string Target, string CaseKey, string[] Steps, string[] Checks, string Expected)>();
        foreach (var file in Directory.GetFiles(Path.Combine(root.FullName, "examples/authoring/profiles"), "billing-*.json"))
        {
            var profile = ScenarioContracts.ParseProfile(File.ReadAllText(file));
            Assert.That(ScenarioContracts.ValidateBinding(scenario, profile), Is.Empty);
            bindings.Add((profile.Applications.Single().Alias, profile.Applications.Single().WorkspaceAlias ?? profile.Applications.Single().NativeApplicationId!,
                scenario.Key, scenario.Steps.Select(s => s.Key).ToArray(), scenario.Steps.SelectMany(s => s.Checks).Select(c => c.Key).ToArray(),
                scenario.Steps.SelectMany(s => s.Checks).Single().Expected.GetString()!));
        }
        Assert.That(bindings, Has.Count.EqualTo(2));
        Assert.That(bindings.Select(b => b.Alias), Is.All.EqualTo("billing-portal"));
        Assert.That(bindings.Select(b => b.Target).Distinct().Count(), Is.EqualTo(2));
        foreach (var binding in bindings)
        {
            Assert.That(binding.CaseKey, Is.EqualTo("billing.approve-pending-invoice"));
            Assert.That(binding.Steps, Is.EqualTo(new[] { "open-invoice", "approve" }));
            Assert.That(binding.Checks, Is.EqualTo(new[] { "approved-status" }));
            Assert.That(binding.Expected, Is.EqualTo("Approved"));
        }
    }

    [TestCase("scenario", "\"expected\": \"Approved\", \"expected\": \"Rejected\"")]
    [TestCase("profile", "\"key\": \"one\", \"key\": \"two\"")]
    public void DuplicateJsonPropertiesAreRejected(string kind, string repeated)
    {
        if (kind == "scenario")
        {
            var error = Assert.Throws<ScenarioContractException>(() => ScenarioContracts.ParseScenario(ValidScenario.Replace("\"expected\":\"Approved\"", repeated)));
            Assert.That(error!.Diagnostics[0].Path, Does.Contain("expected"));
        }
        else
        {
            var profile = ProfileTemplate.Replace("{0}", "one").Replace("{1}", "env").Replace("{2}", "alias").Replace("{3}", "id").Replace("{4}", "uia").Replace("\"key\":\"one\"", repeated);
            var error = Assert.Throws<ScenarioContractException>(() => ScenarioContracts.ParseProfile(profile));
            Assert.That(error!.Diagnostics[0].Path, Does.Contain("key"));
        }
    }

    [Test] public void NullStepHasExactPath()
    {
        var error = Assert.Throws<ScenarioContractException>(() => ScenarioContracts.ParseScenario(ValidScenario.Replace("{\"key\":\"open\",\"instruction\":\"Open invoice\"}", "null")));
        Assert.That(error!.Diagnostics.Any(d => d.Path.Contains("steps[0]", StringComparison.Ordinal)), Is.True);
    }

    [Test] public void TypedNullProfileApplicationHasPathAndBindingDoesNotThrow()
    {
        var profile = new TargetProfile { Key = "bad", ScenarioKey = "billing.approve", Environment = "qa", Applications = [null!] };
        var diagnostics = ScenarioContracts.Validate(profile);
        Assert.That(diagnostics.Any(d => d.Path == "applications[0]"), Is.True);
        Assert.That(ScenarioContracts.ValidateBinding(ScenarioContracts.ParseScenario(ValidScenario), profile), Is.Not.Empty);
    }

    [Test] public void TypedNullScenarioApplicationsHasPathAndBindingDoesNotThrow()
    {
        var scenario = ScenarioContracts.ParseScenario(ValidScenario);
        scenario.Applications = null!;
        var diagnostics = ScenarioContracts.Validate(scenario);
        Assert.That(diagnostics.Any(d => d.Path == "applications"), Is.True);
        var profile = JsonSerializer.Deserialize<TargetProfile>(ProfileTemplate.Replace("{0}", "one").Replace("{1}", "env").Replace("{2}", "alias").Replace("{3}", "id").Replace("{4}", "uia"), new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase })!;
        Assert.That(ScenarioContracts.ValidateBinding(scenario, profile).Any(d => d.Path == "applications"), Is.True);
    }

    [Test] public void TypedNullScenarioApplicationAliasHasIndexedPathInValidationAndBinding()
    {
        var scenario = ScenarioContracts.ParseScenario(ValidScenario);
        scenario.Applications = [null!];
        Assert.That(ScenarioContracts.Validate(scenario).Any(d => d.Path == "applications[0]"), Is.True);
        var profile = ScenarioContracts.ParseProfile(ProfileTemplate.Replace("{0}", "one").Replace("{1}", "env").Replace("{2}", "alias").Replace("{3}", "id").Replace("{4}", "uia"));
        Assert.That(ScenarioContracts.ValidateBinding(scenario, profile).Any(d => d.Path == "applications[0]"), Is.True);
    }

    [Test] public void WhitespaceScenarioApplicationAliasHasIndexedPath()
    {
        var error = Assert.Throws<ScenarioContractException>(() => ScenarioContracts.ParseScenario(ValidScenario.Replace("[\"portal\"]", "[\" \"]")));
        Assert.That(error!.Diagnostics.Any(d => d.Path == "applications[0]"), Is.True);
    }

    [TestCase("equlas", "\"Approved\"", "steps[1].checks[0].comparison")]
    [TestCase("count", "\"many\"", "steps[1].checks[0].expected")]
    public void InvalidComparisonOrExpectedShapeHasExactPath(string comparison, string expected, string expectedPath)
    {
        var json = ValidScenario.Replace("\"comparison\":\"equals\",\"expected\":\"Approved\"", $"\"comparison\":\"{comparison}\",\"expected\":{expected}");
        var error = Assert.Throws<ScenarioContractException>(() => ScenarioContracts.ParseScenario(json));
        Assert.That(error!.Diagnostics.Any(d => d.Path == expectedPath), Is.True);
    }

    [Test] public void MissingExpectedValueHasExactPath()
    {
        var json = ValidScenario.Replace(",\"expected\":\"Approved\"", "");
        var error = Assert.Throws<ScenarioContractException>(() => ScenarioContracts.ParseScenario(json));
        Assert.That(error!.Diagnostics.Any(d => d.Path == "steps[1].checks[0].expected"), Is.True);
    }

    [Test] public void LaunchMustBeObjectAndScreensMustHaveNames()
    {
        var profile = ProfileTemplate.Replace("{0}", "one").Replace("{1}", "env").Replace("{2}", "alias").Replace("{3}", "id").Replace("{4}", "uia")
            .Replace("\"launch\":{}", "\"launch\":42").Replace("\"name\":\"invoices\"", "\"name\":\" \"");
        var error = Assert.Throws<ScenarioContractException>(() => ScenarioContracts.ParseProfile(profile));
        Assert.That(error!.Diagnostics.Any(d => d.Path.EndsWith(".launch")), Is.True);
        Assert.That(error.Diagnostics.Any(d => d.Path.EndsWith(".name")), Is.True);
    }
}
