#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace Pixel.Automation.Core;

/// <summary>Captures lifecycle errors that a runner implementation may otherwise log and swallow.</summary>
public static class RunExecutionStatus
{
    private static readonly object Sync = new();
    private static readonly List<RunExecutionFailure> Failures = [];
    private static readonly Dictionary<Exception, int> RecordedExceptions = new(ReferenceEqualityComparer.Instance);
    private static readonly Dictionary<Exception, string?> PendingComponentFailures = new(ReferenceEqualityComparer.Instance);
    private static readonly List<string> SkippedCaseIds = [];
    private static string? ActiveCaseId;
    private static string? ActiveFixtureId;
    private static string? ActiveComponentId;

    public static void Reset()
    {
        lock (Sync)
        {
            Failures.Clear();
            RecordedExceptions.Clear();
            PendingComponentFailures.Clear();
            SkippedCaseIds.Clear();
            ActiveCaseId = null;
            ActiveFixtureId = null;
            ActiveComponentId = null;
        }
    }

    public static void SetActiveCase(string? caseId)
    {
        lock (Sync) ActiveCaseId = caseId;
    }

    public static void SetActiveFixture(string? fixtureId)
    {
        lock (Sync) ActiveFixtureId = fixtureId;
    }

    public static IDisposable EnterFixture(string? fixtureId)
    {
        string? previous;
        lock (Sync)
        {
            previous = ActiveFixtureId;
            ActiveFixtureId = fixtureId;
        }
        return new FixtureScope(previous);
    }

    public static void SetActiveComponent(string? componentId)
    {
        lock (Sync) ActiveComponentId = componentId;
    }

    public static IDisposable EnterComponent(string? componentId)
    {
        string? previous;
        lock (Sync)
        {
            previous = ActiveComponentId;
            ActiveComponentId = componentId;
        }
        return new ComponentScope(previous);
    }

    public static void MarkSkippedCase(string caseId)
    {
        lock (Sync) SkippedCaseIds.Add(caseId);
    }

    /// <summary>Discards component attribution when an automation-level handler consumes the exception.</summary>
    public static void ClearHandledComponentFailure(Exception exception)
    {
        lock (Sync) PendingComponentFailures.Remove(exception);
    }

    public static IReadOnlyList<string> GetSkippedCases()
    {
        lock (Sync) return SkippedCaseIds.ToArray();
    }

    public static void RecordFailure(string phase, Exception exception, bool abortsRun = false, string? caseId = null, string? componentId = null)
    {
        lock (Sync)
        {
            var resolvedCaseId = caseId ?? ActiveCaseId;
            var resolvedFixtureId = ActiveFixtureId;
            var resolvedComponentId = componentId ?? ActiveComponentId;
            if (phase == "componentExecution")
            {
                // A nested component can fail inside a construct such as TryCatchSequence
                // that handles the exception. Keep the attribution candidate local to the
                // exception until an enclosing runner lifecycle confirms it escaped.
                if (!PendingComponentFailures.ContainsKey(exception) || PendingComponentFailures[exception] == null)
                    PendingComponentFailures[exception] = resolvedComponentId;
                return;
            }
            if (PendingComponentFailures.Remove(exception, out var pendingComponentId))
                resolvedComponentId = pendingComponentId ?? resolvedComponentId;
            // The same exception instance can be recorded at its source and again by
            // an outer async-enumeration catch. Distinct exceptions with identical
            // text remain separate failures.
            var exceptionType = exception.GetType().FullName ?? exception.GetType().Name;
            if (RecordedExceptions.TryGetValue(exception, out var existingIndex))
            {
                // A component boundary records identity first; the enclosing runner
                // then supplies the real lifecycle phase and abort classification.
                var existing = Failures[existingIndex];
                Failures[existingIndex] = existing with
                {
                    Phase = phase == "componentExecution" ? existing.Phase : phase,
                    AbortsRun = existing.AbortsRun || abortsRun,
                    FixtureId = existing.FixtureId ?? resolvedFixtureId,
                    CaseId = existing.CaseId ?? resolvedCaseId,
                    ComponentId = existing.ComponentId ?? resolvedComponentId
                };
                return;
            }
            RecordedExceptions.Add(exception, Failures.Count);
            Failures.Add(new RunExecutionFailure(phase, exceptionType, exception.Message, exception.ToString(), abortsRun, resolvedFixtureId, resolvedCaseId, resolvedComponentId));
        }
    }

    public static IReadOnlyList<RunExecutionFailure> GetFailures()
    {
        lock (Sync) return Failures.ToArray();
    }

    public static bool HasAbortedFailureForCase(string caseId)
    {
        lock (Sync) return Failures.Any(failure => failure.AbortsRun && failure.CaseId == caseId);
    }

    public static bool HasAnyAbortedFailure()
    {
        lock (Sync) return Failures.Any(failure => failure.AbortsRun);
    }

    private sealed class ComponentScope(string? previous) : IDisposable
    {
        private bool disposed;
        public void Dispose()
        {
            if (disposed) return;
            lock (Sync) ActiveComponentId = previous;
            disposed = true;
        }
    }

    private sealed class FixtureScope(string? previous) : IDisposable
    {
        private bool disposed;
        public void Dispose()
        {
            if (disposed) return;
            lock (Sync) ActiveFixtureId = previous;
            disposed = true;
        }
    }
}

public sealed record RunExecutionFailure(string Phase, string Exception, string Message, string StackTrace, bool AbortsRun, string? FixtureId, string? CaseId, string? ComponentId);
