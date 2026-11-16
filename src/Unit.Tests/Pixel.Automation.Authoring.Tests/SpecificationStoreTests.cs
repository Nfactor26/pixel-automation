using NUnit.Framework;
using Pixel.Automation.Authoring;
using Pixel.Automation.Core;
using Pixel.Automation.Core.Models;
using Pixel.Automation.Core.TestData;
using NativeSerializer = Pixel.Automation.RunTime.Serialization.JsonSerializer;

namespace Pixel.Automation.Authoring.Tests;

[TestFixture]
public sealed class SpecificationStoreTests
{
    [Test]
    public void ReadsEditableAndAppliedDocumentsByNativeIdsAndChecksFixtureOwnership()
    {
        var checkout = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", ".."));
        var scratch = Path.Combine(checkout, ".builds", "m2-b1-spec-store-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratch);
        try
        {
            var projectDirectory = SeedNativeProject(scratch, out var fixtureId, out var otherFixtureId, out var caseId);
            var versionDirectory = Path.Combine(projectDirectory, "1.0.0.0");
            var fixtureDirectory = Path.Combine(versionDirectory, "Specifications", "Fixtures", fixtureId);
            var caseDirectory = Path.Combine(fixtureDirectory, "Cases", caseId);
            Directory.CreateDirectory(caseDirectory);

            var fixtureEditable = Path.Combine(fixtureDirectory, "editable.md");
            var fixtureApplied = Path.Combine(fixtureDirectory, "applied.md");
            var caseEditable = Path.Combine(caseDirectory, "editable.md");
            var caseApplied = Path.Combine(caseDirectory, "applied.md");
            var fixtureText = File.ReadAllText(Path.Combine(checkout, "examples", "authoring", "specifications", "stock-search-fixture.enriched.md"));
            var caseText = File.ReadAllText(Path.Combine(checkout, "examples", "authoring", "specifications", "stock-search-case.enriched.md"))
                .Replace("Fixture: Stock Search (`stock-search`, illustrative native ID: `11111111-1111-4111-8111-111111111111`)",
                    $"Fixture: Stock Search (`stock-search`, native ID: `{fixtureId}`)", StringComparison.Ordinal);
            File.WriteAllText(fixtureEditable, fixtureText);
            File.WriteAllText(fixtureApplied, fixtureText.Replace("# Stock Search", "# Applied Stock Search", StringComparison.Ordinal));
            File.WriteAllText(caseEditable, caseText);
            File.WriteAllText(caseApplied, caseText.Replace("# Verify stock search", "# Applied stock search", StringComparison.Ordinal));

            var beforeCli = Snapshot(projectDirectory);
            var fixtureOutput = Path.Combine(scratch, "fixture-read.json");
            var fixtureCli = RunCli("spec-read", ["--project", projectDirectory, "--version", "1.0.0.0", "--fixture-id", fixtureId, "--out", fixtureOutput]);
            Assert.That(fixtureCli.ExitCode, Is.Zero, fixtureCli.Output);
            using (var fixtureJson = System.Text.Json.JsonDocument.Parse(File.ReadAllText(fixtureOutput)))
            {
                Assert.That(fixtureJson.RootElement.GetProperty("editableDocument").GetProperty("sourceText").GetString(), Is.EqualTo(fixtureText));
                Assert.That(fixtureJson.RootElement.GetProperty("appliedSnapshot").GetProperty("sourceText").GetString(),
                    Is.EqualTo(fixtureText.Replace("# Stock Search", "# Applied Stock Search", StringComparison.Ordinal)));
                Assert.That(fixtureJson.RootElement.GetProperty("snapshotStatus").GetInt32(), Is.EqualTo((int)AppliedSpecificationSnapshotStatus.Available));
            }
            var caseOutput = Path.Combine(scratch, "case-read.json");
            var caseCli = RunCli("spec-read", ["--project", projectDirectory, "--version", "1.0.0.0", "--fixture-id", fixtureId,
                "--case-id", caseId, "--out", caseOutput]);
            Assert.That(caseCli.ExitCode, Is.Zero, caseCli.Output);
            using (var caseJson = System.Text.Json.JsonDocument.Parse(File.ReadAllText(caseOutput)))
            {
                Assert.That(caseJson.RootElement.GetProperty("editableDocument").GetProperty("sourceText").GetString(), Is.EqualTo(caseText));
                Assert.That(caseJson.RootElement.GetProperty("appliedSnapshot").GetProperty("sourceText").GetString(),
                    Is.EqualTo(caseText.Replace("# Verify stock search", "# Applied stock search", StringComparison.Ordinal)));
                Assert.That(caseJson.RootElement.GetProperty("snapshotStatus").GetInt32(), Is.EqualTo((int)AppliedSpecificationSnapshotStatus.Available));
            }
            var missingSnapshotOutput = Path.Combine(scratch, "missing-snapshot.json");
            File.Delete(caseApplied);
            var missingSnapshotCli = RunCli("spec-read", ["--project", projectDirectory, "--version", "1.0.0.0", "--fixture-id", fixtureId,
                "--case-id", caseId, "--out", missingSnapshotOutput]);
            Assert.That(missingSnapshotCli.ExitCode, Is.Zero, missingSnapshotCli.Output);
            using (var missingJson = System.Text.Json.JsonDocument.Parse(File.ReadAllText(missingSnapshotOutput)))
            {
                Assert.That(missingJson.RootElement.GetProperty("appliedSnapshot").ValueKind, Is.EqualTo(System.Text.Json.JsonValueKind.Null));
                Assert.That(missingJson.RootElement.GetProperty("snapshotStatus").GetInt32(), Is.EqualTo((int)AppliedSpecificationSnapshotStatus.Missing));
            }
            File.WriteAllText(caseApplied, caseText.Replace("# Verify stock search", "# Applied stock search", StringComparison.Ordinal));
            var wrongFixtureOutput = Path.Combine(scratch, "wrong-fixture.json");
            var wrongFixtureCli = RunCli("spec-read", ["--project", projectDirectory, "--version", "1.0.0.0", "--fixture-id", otherFixtureId,
                "--case-id", caseId, "--out", wrongFixtureOutput]);
            Assert.That(wrongFixtureCli.ExitCode, Is.EqualTo(2), wrongFixtureCli.Output);
            using (var diagnostic = System.Text.Json.JsonDocument.Parse(wrongFixtureCli.Output))
                Assert.That(diagnostic.RootElement.GetProperty("code").GetString(), Is.EqualTo("SPEC_CASE_FIXTURE_MISMATCH"));
            Assert.That(File.Exists(wrongFixtureOutput), Is.False);
            var insideOutput = Path.Combine(projectDirectory, "spec-read.json");
            var insideCli = RunCli("spec-read", ["--project", projectDirectory, "--version", "1.0.0.0", "--fixture-id", fixtureId, "--out", insideOutput]);
            Assert.That(insideCli.ExitCode, Is.EqualTo(2), insideCli.Output);
            using (var diagnostic = System.Text.Json.JsonDocument.Parse(insideCli.Output))
                Assert.That(diagnostic.RootElement.GetProperty("code").GetString(), Is.EqualTo("REPORT_DESTINATION_INVALID"));
            Assert.That(File.Exists(insideOutput), Is.False);
            Assert.That(Snapshot(projectDirectory), Is.EqualTo(beforeCli));

            File.WriteAllText(caseApplied, "# malformed applied document\n\nnot an enriched specification");
            var malformedOutput = Path.Combine(scratch, "malformed-read.json");
            var malformedCli = RunCli("spec-read", ["--project", projectDirectory, "--version", "1.0.0.0", "--fixture-id", fixtureId,
                "--case-id", caseId, "--out", malformedOutput]);
            Assert.That(malformedCli.ExitCode, Is.EqualTo(2), malformedCli.Output);
            using (var diagnostic = System.Text.Json.JsonDocument.Parse(malformedCli.Output))
            {
                Assert.That(diagnostic.RootElement.GetProperty("code").GetString(), Is.EqualTo("SPECIFICATION_INVALID"));
                Assert.That(diagnostic.RootElement.GetProperty("file").GetString(), Is.EqualTo(caseApplied));
                Assert.That(diagnostic.RootElement.GetProperty("line").GetInt32(), Is.EqualTo(1));
            }
            Assert.That(File.Exists(malformedOutput), Is.False);
            File.WriteAllText(caseApplied, caseText.Replace("# Verify stock search", "# Applied stock search", StringComparison.Ordinal));

            // A new instance models a later authoring session that has no in-memory cache.
            var reader = new SpecificationStore();
            var fixtureRead = reader.ReadFixture(projectDirectory, "1.0.0.0", fixtureId);
            Assert.That(fixtureRead.EditableDocument!.Draft.Kind, Is.EqualTo(DraftKind.Fixture));
            Assert.That(fixtureRead.AppliedSnapshot!.Draft.Title, Is.EqualTo("Applied Stock Search"));
            Assert.That(fixtureRead.SnapshotStatus, Is.EqualTo(AppliedSpecificationSnapshotStatus.Available));

            var caseRead = reader.ReadCase(projectDirectory, "1.0.0.0", fixtureId, caseId);
            Assert.That(caseRead.EditableDocument!.Draft.Kind, Is.EqualTo(DraftKind.Case));
            Assert.That(caseRead.EditableDocument.Draft.FixtureNativeId, Is.EqualTo(fixtureId));
            Assert.That(caseRead.AppliedSnapshot!.Draft.Title, Is.EqualTo("Applied stock search"));
            Assert.That(caseRead.SnapshotStatus, Is.EqualTo(AppliedSpecificationSnapshotStatus.Available));

            // Editing the QA-facing file must not mutate or replace the applied baseline.
            var appliedBeforeEdit = File.ReadAllText(caseApplied);
            var editedText = caseText.Replace("Open the first result.", "Open the second result.", StringComparison.Ordinal);
            File.WriteAllText(caseEditable, editedText);
            var afterEdit = new SpecificationStore().ReadCase(projectDirectory, "1.0.0.0", fixtureId, caseId);
            Assert.That(afterEdit.EditableDocument!.SourceText, Is.EqualTo(editedText));
            Assert.That(afterEdit.EditableDocument.EnrichmentDiagnostic, Does.Contain("Stale step association"));
            Assert.That(afterEdit.AppliedSnapshot!.SourceText, Is.EqualTo(appliedBeforeEdit));
            Assert.That(File.ReadAllText(caseApplied), Is.EqualTo(appliedBeforeEdit));

            // Native renames retain the ID-derived paths for both fixture and case documents.
            var serializer = new NativeSerializer();
            var nativeFixturePath = Path.Combine(versionDirectory, "TestCases", fixtureId, fixtureId + ".fixture");
            var nativeFixture = serializer.Deserialize<TestFixture>(nativeFixturePath);
            nativeFixture.DisplayName = "Renamed fixture";
            serializer.Serialize(nativeFixturePath, nativeFixture);
            var nativeCasePath = Path.Combine(versionDirectory, "TestCases", fixtureId, caseId, caseId + ".test");
            var nativeCase = serializer.Deserialize<TestCase>(nativeCasePath);
            nativeCase.DisplayName = "Renamed case";
            serializer.Serialize(nativeCasePath, nativeCase);

            // The case remains registered and stored under fixture A, but its native metadata
            // claims fixture B. Readback must verify the relationship from the .test file.
            nativeCase.FixtureId = otherFixtureId;
            serializer.Serialize(nativeCasePath, nativeCase);
            var wrongNativeOwner = Assert.Throws<AuthoringException>(() =>
                new SpecificationStore().ReadCase(projectDirectory, "1.0.0.0", fixtureId, caseId));
            Assert.That(wrongNativeOwner!.Diagnostic.Code, Is.EqualTo("SPEC_CASE_FIXTURE_MISMATCH"));
            nativeCase.FixtureId = fixtureId;
            serializer.Serialize(nativeCasePath, nativeCase);

            Assert.That(new SpecificationStore().ReadFixture(projectDirectory, "1.0.0.0", fixtureId).EditableDocument!.Path,
                Is.EqualTo(fixtureEditable));
            Assert.That(new SpecificationStore().ReadCase(projectDirectory, "1.0.0.0", fixtureId, caseId).EditableDocument!.Path,
                Is.EqualTo(caseEditable));

            var wrongOwner = Assert.Throws<AuthoringException>(() =>
                new SpecificationStore().ReadCase(projectDirectory, "1.0.0.0", otherFixtureId, caseId));
            Assert.That(wrongOwner!.Diagnostic.Code, Is.EqualTo("SPEC_CASE_FIXTURE_MISMATCH"));

            // The fixture native ID is optional in an applied case document.
            var withFixtureId = File.ReadAllText(caseApplied);
            File.WriteAllText(caseApplied, withFixtureId.Replace(
                $"Fixture: Stock Search (`stock-search`, native ID: `{fixtureId}`)",
                "Fixture: Stock Search (`stock-search`)", StringComparison.Ordinal));
            Assert.That(new SpecificationStore().ReadCase(projectDirectory, "1.0.0.0", fixtureId, caseId).AppliedSnapshot, Is.Not.Null);
            File.WriteAllText(caseApplied, withFixtureId);

            // An explicit conflicting fixture ID in an otherwise valid applied snapshot is rejected.
            File.WriteAllText(caseApplied, withFixtureId.Replace(
                $"Fixture: Stock Search (`stock-search`, native ID: `{fixtureId}`)",
                $"Fixture: Stock Search (`stock-search`, native ID: `{otherFixtureId}`)", StringComparison.Ordinal));
            var wrongSnapshotOwner = Assert.Throws<AuthoringException>(() =>
                new SpecificationStore().ReadCase(projectDirectory, "1.0.0.0", fixtureId, caseId));
            Assert.That(wrongSnapshotOwner!.Diagnostic.Code, Is.EqualTo("SPEC_CASE_FIXTURE_MISMATCH"));
            File.WriteAllText(caseApplied, withFixtureId);

            File.Delete(caseApplied);
            var missingSnapshot = new SpecificationStore().ReadCase(projectDirectory, "1.0.0.0", fixtureId, caseId);
            Assert.That(missingSnapshot.EditableDocument, Is.Not.Null);
            Assert.That(missingSnapshot.AppliedSnapshot, Is.Null);
            Assert.That(missingSnapshot.SnapshotStatus, Is.EqualTo(AppliedSpecificationSnapshotStatus.Missing));
        }
        finally
        {
            if (Directory.Exists(scratch)) Directory.Delete(scratch, recursive: true);
        }
        Assert.That(Directory.Exists(scratch), Is.False, "The invocation-owned E: scratch directory must be removed.");
    }

    private static string SeedNativeProject(string scratch, out string fixtureId, out string otherFixtureId, out string caseId)
    {
        var serializer = new NativeSerializer();
        var projectDirectory = Path.Combine(scratch, "NativeProject");
        var versionDirectory = Path.Combine(projectDirectory, "1.0.0.0");
        var project = new AutomationProject { Name = "Specification Store Test", Namespace = "Pixel.Tests.Specifications" };
        project.AvailableVersions.Add(new VersionInfo("1.0.0.0"));
        Directory.CreateDirectory(versionDirectory);
        serializer.Serialize(Path.Combine(projectDirectory, "SpecificationStore.atm"), project);

        fixtureId = Guid.NewGuid().ToString();
        otherFixtureId = Guid.NewGuid().ToString();
        caseId = Guid.NewGuid().ToString();
        serializer.Serialize(Path.Combine(versionDirectory, "References.ref"), new ProjectReferences { Fixtures = [fixtureId, otherFixtureId] });

        var fixtureFolder = Path.Combine(versionDirectory, "TestCases", fixtureId);
        Directory.CreateDirectory(fixtureFolder);
        var fixture = new TestFixture { FixtureId = fixtureId, DisplayName = "Fixture", ScriptFile = "Scripts/Fixture.csx" };
        fixture.TestCases.Add(caseId);
        serializer.Serialize(Path.Combine(fixtureFolder, fixtureId + ".fixture"), fixture);
        serializer.Serialize(Path.Combine(fixtureFolder, fixtureId + ".proc"), new Entity(fixtureId, fixtureId));

        var testFolder = Path.Combine(fixtureFolder, caseId);
        Directory.CreateDirectory(testFolder);
        serializer.Serialize(Path.Combine(testFolder, caseId + ".test"), new TestCase
        {
            FixtureId = fixtureId, TestCaseId = caseId, DisplayName = "Case", ScriptFile = "Scripts/Case.csx"
        });
        serializer.Serialize(Path.Combine(testFolder, caseId + ".proc"), new Entity(caseId, caseId));

        var otherFixtureFolder = Path.Combine(versionDirectory, "TestCases", otherFixtureId);
        Directory.CreateDirectory(otherFixtureFolder);
        serializer.Serialize(Path.Combine(otherFixtureFolder, otherFixtureId + ".fixture"), new TestFixture
        {
            FixtureId = otherFixtureId, DisplayName = "Other Fixture", ScriptFile = "Scripts/OtherFixture.csx"
        });
        serializer.Serialize(Path.Combine(otherFixtureFolder, otherFixtureId + ".proc"), new Entity(otherFixtureId, otherFixtureId));
        return projectDirectory;
    }

    private static SortedDictionary<string, string> Snapshot(string directory) => new(
        Directory.GetFiles(directory, "*", SearchOption.AllDirectories).ToDictionary(
            file => Path.GetRelativePath(directory, file),
            file => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(file))),
            StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase);

    private static (int ExitCode, string Output) RunCli(string command, IEnumerable<string> options)
    {
        var start = new System.Diagnostics.ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "Pixel.Automation.Authoring.Cli.dll"));
        start.ArgumentList.Add(command);
        foreach (var option in options) start.ArgumentList.Add(option);
        using var process = System.Diagnostics.Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(30_000))
        {
            process.Kill(entireProcessTree: true);
            Assert.Fail("The authoring CLI did not exit within 30 seconds.");
        }
        Task.WaitAll(stdout, stderr);
        return (process.ExitCode, stdout.Result + stderr.Result);
    }
}
