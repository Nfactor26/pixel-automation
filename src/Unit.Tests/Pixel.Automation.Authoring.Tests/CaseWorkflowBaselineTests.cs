using System.Security.Cryptography;
using System.Text.Json;
using NUnit.Framework;
using Pixel.Automation.Authoring;
using Pixel.Automation.Core;
using Pixel.Automation.Core.Arguments;
using Pixel.Automation.Core.Models;
using Pixel.Automation.Core.TestData;
using Pixel.Automation.Scripting.Components;
using Pixel.Automation.Web.Playwright.Components;
using NativeSerializer = Pixel.Automation.RunTime.Serialization.JsonSerializer;

namespace Pixel.Automation.Authoring.Tests;

[TestFixture]
public sealed class CaseWorkflowBaselineTests
{
    private const string Version = "1.0.0.0";

    [Test]
    public void ReadsSavedCaseWorkflowBaselineByNativeIdsAndValidatesItsOwnersSchemaAndAppliedDigest()
    {
        var checkout = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", ".."));
        var scratch = Path.Combine(checkout, ".builds", "m3-a1-case-baseline-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratch);
        try
        {
            var project = SpecificationStoreTestsSeed(scratch, out var fixtureId, out var otherFixtureId, out var caseId);
            var versionDirectory = Path.Combine(project, Version);
            var caseDirectory = Path.Combine(versionDirectory, "Specifications", "Fixtures", fixtureId, "Cases", caseId);
            Directory.CreateDirectory(caseDirectory);
            var appliedPath = Path.Combine(caseDirectory, "applied.md");
            var appliedText = File.ReadAllText(Path.Combine(checkout, "examples", "authoring", "specifications", "stock-search-case.enriched.md"))
                .Replace("Fixture: Stock Search (`stock-search`, illustrative native ID: `11111111-1111-4111-8111-111111111111`)",
                    $"Fixture: Stock Search (`stock-search`, native ID: `{fixtureId}`)", StringComparison.Ordinal);
            File.WriteAllText(appliedPath, appliedText);

            const string specStepKey = "check-ticker";
            var firstComponentId = Guid.NewGuid().ToString("D");
            var secondComponentId = Guid.NewGuid().ToString("D");
            var firstProvenanceKey = $"{caseId}/implementation-check";
            var secondProvenanceKey = $"{caseId}/implementation-verify";
            var native = new NativeSerializer();
            var caseProcPath = Path.Combine(versionDirectory, "TestCases", fixtureId, caseId, caseId + ".proc");
            var caseRoot = new Entity("Case", caseId);
            var nativeStep = new ExecuteAsyncScriptActorComponent { ScriptFile = $"TestCases/{fixtureId}/{caseId}/Actor.csx" };
            nativeStep.Name = "Saved Search Action";
            SetId(nativeStep, firstComponentId);
            nativeStep.ProcessOrder = 2;
            var secondNativeStep = new CheckActorComponent();
            secondNativeStep.Name = "Saved Assertion Action";
            secondNativeStep.CheckOptions.Mode = ArgumentMode.Scripted;
            secondNativeStep.CheckOptions.ScriptFile = $"TestCases/{fixtureId}/{caseId}/Arguments/Expected.csx";
            SetId(secondNativeStep, secondComponentId);
            secondNativeStep.ProcessOrder = 3;
            caseRoot.Components.Add(nativeStep);
            caseRoot.Components.Add(secondNativeStep);
            native.Serialize(caseProcPath, caseRoot);

            var metadataPath = Path.Combine(versionDirectory, "TestCases", fixtureId, caseId, caseId + ".test");
            var metadata = native.Deserialize<TestCase>(metadataPath);
            metadata.DisplayName = "Renamed case after apply";
            native.Serialize(metadataPath, metadata);

            var actorScriptRelativePath = $"TestCases/{fixtureId}/{caseId}/Actor.csx";
            var argumentScriptRelativePath = $"TestCases/{fixtureId}/{caseId}/Arguments/Expected.csx";
            var actorScriptPath = Path.Combine(versionDirectory, actorScriptRelativePath.Replace('/', Path.DirectorySeparatorChar));
            var argumentScriptPath = Path.Combine(versionDirectory, argumentScriptRelativePath.Replace('/', Path.DirectorySeparatorChar));
            const string originalActorScript = "// saved actor script\nreturn true;";
            const string originalArgumentScript = "// saved scripted argument\nreturn 7;";
            Directory.CreateDirectory(Path.GetDirectoryName(argumentScriptPath)!);
            File.WriteAllText(actorScriptPath, originalActorScript);
            File.WriteAllText(argumentScriptPath, originalArgumentScript);

            var provenancePath = Path.Combine(versionDirectory, "Temp", "provenance.json");
            Directory.CreateDirectory(Path.GetDirectoryName(provenancePath)!);
            SpecJson.Write(provenancePath, new Dictionary<string, StepOrigin>(StringComparer.Ordinal)
            {
                [firstProvenanceKey] = new(firstComponentId, [], specStepKey, [], Version, "testExecution", fixtureId, caseId),
                [secondProvenanceKey] = new(secondComponentId, [], specStepKey, [], Version, "testExecution", fixtureId, caseId)
            });

            var savedNativeContent = ReadNativeComponentJson(caseProcPath, firstComponentId, secondComponentId);
            var baseline = new CaseWorkflowBaseline
            {
                ProjectVersion = Version,
                FixtureId = fixtureId,
                CaseId = caseId,
                AppliedMarkdownSha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(appliedPath))),
                Steps =
                [
                    new CaseWorkflowBaselineStep
                    {
                        SpecStepKey = specStepKey,
                        ProvenanceKey = firstProvenanceKey,
                        ProvenanceScenarioStepKey = specStepKey,
                        NativeComponentId = firstComponentId,
                        ComponentOrder = 0,
                        OwnerScope = "testExecution",
                        OwnerFixtureId = fixtureId,
                        OwnerCaseId = caseId,
                        NativeComponentType = typeof(ExecuteAsyncScriptActorComponent).FullName!,
                        ParentComponentId = caseId,
                        ParentSlotName = "Children",
                        Order = 2,
                        NativeContentJson = savedNativeContent[firstComponentId],
                        ReferencedScripts =
                        [
                            new CaseWorkflowBaselineScript
                            {
                                Reference = "actor:ScriptFile",
                                VersionRelativePath = actorScriptRelativePath,
                                Sha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(actorScriptPath)))
                            }
                        ]
                    },
                    new CaseWorkflowBaselineStep
                    {
                        SpecStepKey = specStepKey,
                        ProvenanceKey = secondProvenanceKey,
                        ProvenanceScenarioStepKey = specStepKey,
                        NativeComponentId = secondComponentId,
                        ComponentOrder = 1,
                        OwnerScope = "testExecution",
                        OwnerFixtureId = fixtureId,
                        OwnerCaseId = caseId,
                        NativeComponentType = typeof(CheckActorComponent).FullName!,
                        ParentComponentId = caseId,
                        ParentSlotName = "Children",
                        Order = 3,
                        NativeContentJson = savedNativeContent[secondComponentId],
                        ReferencedScripts =
                        [
                            new CaseWorkflowBaselineScript
                            {
                                Reference = "argument:Expected.ScriptFile",
                                VersionRelativePath = argumentScriptRelativePath,
                                Sha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(argumentScriptPath)))
                            }
                        ]
                    }
                ]
            };
            var baselinePath = Path.Combine(caseDirectory, "workflow-baseline.json");
            SpecJson.Write(baselinePath, baseline);

            // Simulate a later Designer edit. The baseline reader returns the saved snapshot,
            // not content reconstructed from this live process tree.
            nativeStep.Name = "Live Search Action Edit";
            nativeStep.ProcessOrder = 9;
            native.Serialize(caseProcPath, caseRoot);
            var liveProcessBytesBeforeScriptEdits = File.ReadAllBytes(caseProcPath);
            File.WriteAllText(actorScriptPath, "// live actor edit\nreturn false;");
            File.WriteAllText(argumentScriptPath, "// live scripted argument edit\nreturn 8;");
            Assert.That(File.ReadAllBytes(caseProcPath), Is.EqualTo(liveProcessBytesBeforeScriptEdits),
                "Editing referenced scripts must leave the saved component JSON unchanged in this regression.");

            var componentIds = new HashSet<string>([firstComponentId, secondComponentId], StringComparer.Ordinal);
            var liveProvenance = ProvenanceMetadata.Read(project, Version, componentIds);
            Assert.That(liveProvenance.Keys, Is.EquivalentTo(new[] { firstProvenanceKey, secondProvenanceKey }),
                "Existing provenance readers must still resolve Temp entries and filter by native component IDs.");
            Directory.Delete(Path.Combine(versionDirectory, "Temp"), recursive: true);
            Assert.That(ProvenanceMetadata.Read(project, Version, componentIds), Is.Empty,
                "The existing provenance lookup keeps its Temp-source behavior after Temp is removed.");

            var beforeRead = Snapshot(project);
            var reader = new SpecificationStore(); // fresh reader instance, resolved by native IDs
            var read = reader.ReadCaseWorkflowBaseline(project, Version, fixtureId, caseId);
            Assert.That(read.Status, Is.EqualTo(CaseWorkflowBaselineStatus.Available));
            Assert.That(read.Baseline!.CaseId, Is.EqualTo(caseId));
            Assert.That(read.Baseline.FixtureId, Is.EqualTo(fixtureId));
            Assert.That(MarkdownDraftReader.ReadEnriched(appliedText).Associations!.Select(item => item.Key), Does.Contain(specStepKey));
            Assert.That(read.Baseline.Steps, Has.Count.EqualTo(2));
            Assert.That(read.Baseline.Steps.Select(step => step.SpecStepKey), Is.All.EqualTo(specStepKey));
            Assert.That(read.Baseline.Steps.OrderBy(step => step.ComponentOrder).Select(step => step.NativeComponentId),
                Is.EqualTo(new[] { firstComponentId, secondComponentId }));
            Assert.That(read.Baseline.Steps.Single(step => step.ComponentOrder == 0).Order, Is.EqualTo(2));
            Assert.That(read.Baseline.Steps.Single(step => step.ComponentOrder == 0).NativeContentJson, Is.EqualTo(savedNativeContent[firstComponentId]));
            Assert.That(read.Baseline.Steps.Single(step => step.ComponentOrder == 0).NativeContentJson, Does.Not.Contain("Live Search Action Edit"));
            Assert.That(read.Baseline.Steps.Single(step => step.ComponentOrder == 0).ReferencedScripts.Single().VersionRelativePath,
                Is.EqualTo(actorScriptRelativePath));
            Assert.That(read.Baseline.Steps.Single(step => step.ComponentOrder == 0).ReferencedScripts.Single().Sha256,
                Is.EqualTo(Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(originalActorScript)))));
            Assert.That(read.Baseline.Steps.Single(step => step.ComponentOrder == 1).ReferencedScripts.Single().VersionRelativePath,
                Is.EqualTo(argumentScriptRelativePath));
            Assert.That(read.Baseline.Steps.Single(step => step.ComponentOrder == 1).ReferencedScripts.Single().Sha256,
                Is.EqualTo(Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(originalArgumentScript)))));
            Assert.That(Snapshot(project), Is.EqualTo(beforeRead), "A successful baseline read must not modify the project.");

            AssertDiagnostic("CASE_BASELINE_STEP_OWNER_MISMATCH", "owner", baseline with
            {
                Steps = [baseline.Steps[0] with { OwnerCaseId = otherFixtureId }]
            });
            AssertDiagnostic("CASE_BASELINE_OWNER_MISMATCH", "belongs to fixture", baseline with
            {
                FixtureId = otherFixtureId
            });
            AssertDiagnostic("CASE_BASELINE_INVALID", "duplicate", baseline with
            {
                Steps = [baseline.Steps[0], baseline.Steps[1] with { NativeComponentId = firstComponentId }]
            });
            AssertDiagnostic("CASE_BASELINE_INVALID", "duplicate", baseline with
            {
                Steps = [baseline.Steps[0], baseline.Steps[1] with { ProvenanceKey = firstProvenanceKey }]
            });
            AssertDiagnostic("CASE_BASELINE_STEP_ASSOCIATION_MISMATCH", "maps to stable step key", baseline with
            {
                Steps = [baseline.Steps[0] with { ProvenanceScenarioStepKey = "submit-search" }, baseline.Steps[1]]
            });
            AssertDiagnostic("CASE_BASELINE_SCHEMA_UNSUPPORTED", "schema version", baseline with
            {
                SchemaVersion = CaseWorkflowBaseline.CurrentSchemaVersion + 1
            });
            AssertDiagnostic("CASE_BASELINE_APPLIED_DIGEST_MISMATCH", "applied.md", baseline with
            {
                AppliedMarkdownSha256 = new string('0', 64)
            });

            void AssertDiagnostic(string code, string messageFragment, CaseWorkflowBaseline altered)
            {
                SpecJson.Write(baselinePath, altered);
                var beforeRejectedRead = Snapshot(project);
                var error = Assert.Throws<AuthoringException>(() =>
                    new SpecificationStore().ReadCaseWorkflowBaseline(project, Version, fixtureId, caseId));
                Assert.That(error!.Diagnostic.Code, Is.EqualTo(code));
                Assert.That(error.Message, Does.Contain(messageFragment));
                Assert.That(Snapshot(project), Is.EqualTo(beforeRejectedRead), "A rejected baseline read must not modify the project.");
            }

            // An existing M2 case with applied Markdown but no A1 baseline remains explicitly missing.
            File.Delete(baselinePath);
            var beforeMissingRead = Snapshot(project);
            var missing = new SpecificationStore().ReadCaseWorkflowBaseline(project, Version, fixtureId, caseId);
            Assert.That(missing.Status, Is.EqualTo(CaseWorkflowBaselineStatus.Missing));
            Assert.That(missing.Baseline, Is.Null);
            Assert.That(Snapshot(project), Is.EqualTo(beforeMissingRead), "Missing-baseline readback must not modify the project.");
        }
        finally
        {
            if (Directory.Exists(scratch)) Directory.Delete(scratch, recursive: true);
        }

        string SpecificationStoreTestsSeed(string root, out string fixtureId, out string otherFixtureId, out string caseId)
        {
            var project = Path.Combine(root, "NativeProject");
            var version = Path.Combine(project, Version);
            Directory.CreateDirectory(version);
            var projectMetadata = new AutomationProject { Name = "M3 A1 Baseline", Namespace = "Pixel.Tests.M3A1" };
            projectMetadata.AvailableVersions.Add(new VersionInfo(Version));
            var native = new NativeSerializer();
            native.Serialize(Path.Combine(project, "M3A1.atm"), projectMetadata);

            fixtureId = Guid.NewGuid().ToString("D");
            otherFixtureId = Guid.NewGuid().ToString("D");
            caseId = Guid.NewGuid().ToString("D");
            native.Serialize(Path.Combine(version, "References.ref"), new ProjectReferences { Fixtures = [fixtureId, otherFixtureId] });

            var fixtureDirectory = Path.Combine(version, "TestCases", fixtureId);
            Directory.CreateDirectory(fixtureDirectory);
            var fixture = new TestFixture { FixtureId = fixtureId, DisplayName = "Search fixture", ScriptFile = "Scripts/Fixture.csx" };
            fixture.TestCases.Add(caseId);
            native.Serialize(Path.Combine(fixtureDirectory, fixtureId + ".fixture"), fixture);
            native.Serialize(Path.Combine(fixtureDirectory, fixtureId + ".proc"), new Entity(fixtureId, fixtureId));

            var caseDirectory = Path.Combine(fixtureDirectory, caseId);
            Directory.CreateDirectory(caseDirectory);
            native.Serialize(Path.Combine(caseDirectory, caseId + ".test"), new TestCase
            {
                FixtureId = fixtureId,
                TestCaseId = caseId,
                DisplayName = "Search case",
                ScriptFile = $"TestCases/{fixtureId}/{caseId}/{caseId}.csx"
            });
            native.Serialize(Path.Combine(caseDirectory, caseId + ".proc"), new Entity(caseId, caseId));

            var otherFixtureDirectory = Path.Combine(version, "TestCases", otherFixtureId);
            Directory.CreateDirectory(otherFixtureDirectory);
            native.Serialize(Path.Combine(otherFixtureDirectory, otherFixtureId + ".fixture"), new TestFixture
            {
                FixtureId = otherFixtureId, DisplayName = "Other fixture", ScriptFile = "Scripts/OtherFixture.csx"
            });
            native.Serialize(Path.Combine(otherFixtureDirectory, otherFixtureId + ".proc"), new Entity(otherFixtureId, otherFixtureId));
            return project;
        }
    }

    private static void SetId(Component component, string id) =>
        typeof(Component).GetProperty(nameof(Component.Id))!.SetValue(component, id);

    private static Dictionary<string, string> ReadNativeComponentJson(string processPath, params string[] ids)
    {
        using var process = JsonDocument.Parse(File.ReadAllText(processPath));
        var wanted = ids.ToHashSet(StringComparer.Ordinal);
        var found = new Dictionary<string, string>(StringComparer.Ordinal);
        void Visit(JsonElement node)
        {
            if (node.ValueKind == JsonValueKind.Object)
            {
                if (node.TryGetProperty("Id", out var idElement) && idElement.ValueKind == JsonValueKind.String &&
                    wanted.Contains(idElement.GetString()!))
                    found[idElement.GetString()!] = node.GetRawText();
                foreach (var property in node.EnumerateObject()) Visit(property.Value);
            }
            else if (node.ValueKind == JsonValueKind.Array)
                foreach (var item in node.EnumerateArray()) Visit(item);
        }
        Visit(process.RootElement);
        Assert.That(found.Keys, Is.EquivalentTo(ids), "The serialized native process should contain both mapped components.");
        return found;
    }

    private static SortedDictionary<string, string> Snapshot(string directory) => new(
        Directory.GetFiles(directory, "*", SearchOption.AllDirectories)
            .ToDictionary(path => Path.GetRelativePath(directory, path).Replace('\\', '/'),
                path => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))), StringComparer.Ordinal), StringComparer.Ordinal);
}
