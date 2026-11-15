using NUnit.Framework;
using Pixel.Automation.Core;

namespace Pixel.Automation.Authoring.Tests;

[TestFixture]
public sealed class RunExecutionStatusTests
{
    [SetUp]
    public void ResetStatus() => RunExecutionStatus.Reset();

    [Test]
    public void CapturesLifecycleFailureAndOriginalExceptionEvenWhenNoLogIsAvailable()
    {
        RunExecutionStatus.SetActiveCase("case-that-aborted");
        var original = new InvalidOperationException("initializer marker");

        RunExecutionStatus.RecordFailure("environmentInitialization", original);

        var failure = RunExecutionStatus.GetFailures().Single();
        Assert.Multiple(() =>
        {
            Assert.That(failure.Phase, Is.EqualTo("environmentInitialization"));
            Assert.That(failure.Exception, Is.EqualTo(typeof(InvalidOperationException).FullName));
            Assert.That(failure.Message, Is.EqualTo("initializer marker"));
            Assert.That(failure.StackTrace, Does.Contain("initializer marker"));
            Assert.That(failure.CaseId, Is.EqualTo("case-that-aborted"));
            Assert.That(failure.AbortsRun, Is.False);
        });
    }

    [Test]
    public void KeepsAbortedCaseDistinctFromCasesSkippedBySelection()
    {
        RunExecutionStatus.SetActiveCase("case-that-aborted");
        RunExecutionStatus.RecordFailure("runner", new FormatException("bad native case"), abortsRun: true);
        RunExecutionStatus.MarkSkippedCase("case-skipped-by-selection");

        var failure = RunExecutionStatus.GetFailures().Single();
        Assert.Multiple(() =>
        {
            Assert.That(failure.AbortsRun, Is.True);
            Assert.That(failure.CaseId, Is.EqualTo("case-that-aborted"));
            Assert.That(failure.Message, Is.EqualTo("bad native case"));
            Assert.That(RunExecutionStatus.GetSkippedCases(), Is.EqualTo(new[] { "case-skipped-by-selection" }));
        });
    }

    [Test]
    public void DeduplicatesTheSamePropagatedExceptionButKeepsIndependentFailuresWithSameMessage()
    {
        var propagated = new FormatException("same parse message");
        RunExecutionStatus.SetActiveCase("case-a");
        RunExecutionStatus.RecordFailure("runner", propagated, abortsRun: true);
        RunExecutionStatus.SetActiveCase(null);
        RunExecutionStatus.RecordFailure("runner", propagated, abortsRun: true);
        RunExecutionStatus.SetActiveCase("case-b");
        RunExecutionStatus.RecordFailure("runner", new FormatException("same parse message"), abortsRun: true);

        var failures = RunExecutionStatus.GetFailures();
        Assert.That(failures, Has.Length.EqualTo(2));
        Assert.That(failures.Select(failure => failure.CaseId), Is.EqualTo(new[] { "case-a", "case-b" }));
    }
    [Test]
    public void LifecycleBoundaryRefinesComponentFailureWithoutLosingIdentityOrStack()
    {
        var propagated = new InvalidOperationException("nested failure");
        using (RunExecutionStatus.EnterFixture("fixture-1"))
        {
            RunExecutionStatus.SetActiveCase("case-1");
            using (RunExecutionStatus.EnterComponent("nested-processor"))
            {
                using (RunExecutionStatus.EnterComponent("failing-actor"))
                    RunExecutionStatus.RecordFailure("componentExecution", propagated);
            }
        }
        Assert.That(RunExecutionStatus.GetFailures(), Is.Empty,
            "A component failure remains a candidate until a runner boundary confirms it escaped.");
        using var fixtureScope = RunExecutionStatus.EnterFixture("fixture-1");
        RunExecutionStatus.RecordFailure("fixtureTeardown", propagated, abortsRun: true,
            caseId: "case-1", componentId: "wrong-parent");
        var failure = RunExecutionStatus.GetFailures().Single();
        Assert.Multiple(() =>
        {
            Assert.That(failure.Phase, Is.EqualTo("fixtureTeardown"));
            Assert.That(failure.ComponentId, Is.EqualTo("failing-actor"));
            Assert.That(failure.FixtureId, Is.EqualTo("fixture-1"));
            Assert.That(failure.CaseId, Is.EqualTo("case-1"));
            Assert.That(failure.AbortsRun, Is.True);
            Assert.That(failure.StackTrace, Does.Contain("nested failure"));
        });
        RunExecutionStatus.RecordFailure("fixtureTeardown", propagated, abortsRun: true);
        RunExecutionStatus.RecordFailure("fixtureTeardown", new InvalidOperationException("nested failure"), abortsRun: true);
        Assert.That(RunExecutionStatus.GetFailures(), Has.Length.EqualTo(2), "Independent exceptions with matching messages remain separate.");
    }

    [Test]
    public void ComponentScopeRestoresTheParentAfterNestedExecution()
    {
        var childFailure = new Exception("child failure");
        var parentFailure = new Exception("parent failure");
        using (RunExecutionStatus.EnterComponent("parent"))
        {
            using (RunExecutionStatus.EnterComponent("child"))
                RunExecutionStatus.RecordFailure("componentExecution", childFailure);
            RunExecutionStatus.RecordFailure("componentExecution", parentFailure);
        }
        Assert.That(RunExecutionStatus.GetFailures(), Is.Empty);
        RunExecutionStatus.RecordFailure("testExecution", childFailure);
        RunExecutionStatus.RecordFailure("testExecution", parentFailure);
        Assert.That(RunExecutionStatus.GetFailures().Select(failure => failure.ComponentId), Is.EqualTo(new[] { "child", "parent" }));
    }

}
