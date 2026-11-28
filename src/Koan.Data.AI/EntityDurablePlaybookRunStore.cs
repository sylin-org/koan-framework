using Koan.Core.Observability;
using Koan.Data.Core;

namespace Koan.AI;

/// <summary>
/// Persists crash-resumable <see cref="AiPlaybook.RunDurable{TOut}"/> checkpoints and final outputs
/// in <see cref="PlaybookRunRecord"/> entities via the active Koan data store.
/// </summary>
public sealed class EntityDurablePlaybookRunStore : IDurablePlaybookRunStore
{
    public async Task<IDurablePlaybookRunSession> OpenSessionAsync(string runId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(runId);

        var record = await PlaybookRunRecord.Get(runId, ct).ConfigureAwait(false);
        if (record is null)
        {
            record = new PlaybookRunRecord
            {
                Id = runId,
                Status = PlaybookRunStatus.Running,
                StepCheckpoints = new Dictionary<string, PlaybookStepCheckpoint>(StringComparer.Ordinal),
                UpdatedAt = DateTimeOffset.UtcNow,
            };
            await record.Save(ct).ConfigureAwait(false);
        }
        else if (record.Status != PlaybookRunStatus.Completed)
        {
            record.Status = PlaybookRunStatus.Running;
            record.LastError = null;
            record.StepCheckpoints ??= new Dictionary<string, PlaybookStepCheckpoint>(StringComparer.Ordinal);
            record.UpdatedAt = DateTimeOffset.UtcNow;
            await record.Save(ct).ConfigureAwait(false);
        }

        return new Session(record);
    }

    private sealed class Session(PlaybookRunRecord record) : IDurablePlaybookRunSession
    {
        private readonly object _sync = new();
        private readonly SemaphoreSlim _persistLock = new(1, 1);

        public bool IsCompleted
        {
            get
            {
                lock (_sync)
                {
                    return record.Status == PlaybookRunStatus.Completed;
                }
            }
        }

        public bool TryGetOutput(out string? outputJson)
        {
            lock (_sync)
            {
                if (record.Status == PlaybookRunStatus.Completed)
                {
                    outputJson = record.OutputJson;
                    return true;
                }

                outputJson = null;
                return false;
            }
        }

        public bool TryGetCheckpoint(string name, out string? valueJson, out bool isVoid)
        {
            lock (_sync)
            {
                if (record.StepCheckpoints is not null && record.StepCheckpoints.TryGetValue(name, out var cp))
                {
                    valueJson = cp.ValueJson;
                    isVoid = cp.IsVoid;
                    return true;
                }
            }

            valueJson = null;
            isVoid = false;
            return false;
        }

        public async Task SaveCheckpointAsync(string name, string? valueJson, bool isVoid, TimeSpan elapsed, CancellationToken ct)
        {
            await _persistLock.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                lock (_sync)
                {
                    record.StepCheckpoints ??= new Dictionary<string, PlaybookStepCheckpoint>(StringComparer.Ordinal);
                    record.StepCheckpoints[name] = new PlaybookStepCheckpoint
                    {
                        ValueJson = valueJson,
                        IsVoid = isVoid,
                        CompletedAt = DateTimeOffset.UtcNow,
                        ElapsedTicks = elapsed.Ticks,
                    };
                    record.UpdatedAt = DateTimeOffset.UtcNow;
                }

                await record.Save(ct).ConfigureAwait(false);
            }
            finally
            {
                _persistLock.Release();
            }
        }

        public async Task CompleteAsync(string? outputJson, CancellationToken ct)
        {
            await _persistLock.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                lock (_sync)
                {
                    record.OutputJson = outputJson;
                    record.Status = PlaybookRunStatus.Completed;
                    record.LastError = null;
                    record.UpdatedAt = DateTimeOffset.UtcNow;
                }

                await record.Save(ct).ConfigureAwait(false);
            }
            finally
            {
                _persistLock.Release();
            }
        }

        public async Task FailAsync(string? error, CancellationToken ct)
        {
            await _persistLock.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                lock (_sync)
                {
                    record.Status = PlaybookRunStatus.Failed;
                    record.LastError = error;
                    record.UpdatedAt = DateTimeOffset.UtcNow;
                }

                await record.Save(ct).ConfigureAwait(false);
            }
            finally
            {
                _persistLock.Release();
            }
        }

        public ValueTask DisposeAsync()
        {
            _persistLock.Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
