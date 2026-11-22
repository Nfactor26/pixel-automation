#nullable enable
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Pixel.Persistence.Services.Client;

/// <summary>Coordinates read-modify-write operations for one saved application within this host.</summary>
public interface IApplicationWriteCoordinator
{
    Task<T> ExecuteAsync<T>(string applicationId, Func<Task<T>> operation);
    Task ExecuteAsync(string applicationId, Func<Task> operation);
    T Execute<T>(string applicationId, Func<T> operation);
}

/// <summary>Provides reentrant per-application serialization for persistence operations.</summary>
public sealed class ApplicationWriteCoordinator : IApplicationWriteCoordinator
{
    private readonly ConcurrentDictionary<string, SemaphoreSlim> gates = new(StringComparer.Ordinal);
    private readonly AsyncLocal<HashSet<string>?> heldApplicationIds = new();

    public async Task<T> ExecuteAsync<T>(string applicationId, Func<Task<T>> operation)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(applicationId);
        ArgumentNullException.ThrowIfNull(operation);
        var held = heldApplicationIds.Value;
        if (held?.Contains(applicationId) == true)
            return await operation().ConfigureAwait(false);

        var gate = gates.GetOrAdd(applicationId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync().ConfigureAwait(false);
        var previous = held;
        var current = previous == null ? new HashSet<string>(StringComparer.Ordinal) : new HashSet<string>(previous, StringComparer.Ordinal);
        current.Add(applicationId);
        heldApplicationIds.Value = current;
        try
        {
            return await operation().ConfigureAwait(false);
        }
        finally
        {
            heldApplicationIds.Value = previous;
            gate.Release();
        }
    }

    public Task ExecuteAsync(string applicationId, Func<Task> operation) =>
        ExecuteAsync(applicationId, async () => { await operation().ConfigureAwait(false); return true; });

    public T Execute<T>(string applicationId, Func<T> operation)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(applicationId);
        ArgumentNullException.ThrowIfNull(operation);
        var held = heldApplicationIds.Value;
        if (held?.Contains(applicationId) == true)
            return operation();

        var gate = gates.GetOrAdd(applicationId, _ => new SemaphoreSlim(1, 1));
        gate.Wait();
        var previous = held;
        var current = previous == null ? new HashSet<string>(StringComparer.Ordinal) : new HashSet<string>(previous, StringComparer.Ordinal);
        current.Add(applicationId);
        heldApplicationIds.Value = current;
        try { return operation(); }
        finally { heldApplicationIds.Value = previous; gate.Release(); }
    }
}
