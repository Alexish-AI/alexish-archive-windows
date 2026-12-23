using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json.Serialization;

namespace Alexish.Archive;

internal sealed record OperationCancel(
    [property: JsonPropertyName("method")] string Method,
    [property: JsonPropertyName("path")] string Path,
    [property: JsonPropertyName("body")] object? Body = null);

// One wire shape for in-process operations and adapters over persistent jobs
// (imports, folder scans, model queue and storage hand-off).
internal sealed record OperationView(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("title")] string Title,
    [property: JsonPropertyName("subject")] string? Subject,
    [property: JsonPropertyName("stage")] string Stage,
    [property: JsonPropertyName("state")] string State,
    [property: JsonPropertyName("done")] long Done,
    [property: JsonPropertyName("total")] long Total,
    [property: JsonPropertyName("unit")] string Unit,
    [property: JsonPropertyName("percent")] double? Percent,
    [property: JsonPropertyName("perSecond")] double? PerSecond,
    [property: JsonPropertyName("elapsedSeconds")] double? ElapsedSeconds,
    [property: JsonPropertyName("secondsRemaining")] double? SecondsRemaining,
    [property: JsonPropertyName("estimatedCompletion")] DateTimeOffset? EstimatedCompletion,
    [property: JsonPropertyName("startedAt")] DateTimeOffset? StartedAt,
    [property: JsonPropertyName("finishedAt")] DateTimeOffset? FinishedAt,
    [property: JsonPropertyName("canCancel")] bool CanCancel,
    [property: JsonPropertyName("cancel")] OperationCancel? Cancel,
    [property: JsonPropertyName("error")] string? Error);

// The single registry and display contract for long-running operations.
// Components report facts only; polling and UI rendering read this shape.
public sealed class WorkspaceOperations
{
    private readonly ConcurrentDictionary<Guid, Operation> active = new();
    private readonly Dictionary<Guid, Operation> recent = new();
    private readonly object recentGate = new();

    internal Operation Track(Guid? requestedId, string kind, string? title = null, bool cancellable = true,
        CancellationToken parent = default, string? subject = null)
    {
        var id = requestedId is { } supplied && supplied != Guid.Empty ? supplied : Guid.NewGuid();
        var operation = new Operation(kind, id, cancellable, parent, title, subject);
        if (!active.TryAdd(id, operation))
        {
            operation.Dispose();
            throw new ArgumentException("Неверный идентификатор операции.");
        }
        return operation;
    }

    // Begin/Succeed/Error/Abort are the manual lifecycle used when a result is
    // determined after the HTTP request has already returned (restore).
    internal Operation Begin(Guid? requestedId, string kind, CancellationToken parent = default, string? title = null,
        bool cancellable = true, string? subject = null)
        => Track(requestedId, kind, title, cancellable, parent, subject);

    internal void Succeed(Operation operation)
    {
        operation.Complete();
        Finish(operation);
    }

    internal void Error(Operation operation)
    {
        operation.Fail();
        Finish(operation);
    }

    internal void Abort(Operation operation)
    {
        operation.Cancel();
        Finish(operation);
    }

    // Observe the real outcome of work that outlives its HTTP request. The
    // operation stays active until this resolves; the caller never completes it
    // just because a request timed out or its connection was aborted.
    internal static Task TrackCompletion(WorkspaceOperations operations, Operation operation, Func<Task<bool>> resolved)
        => Task.Run(async () =>
        {
            try
            {
                if (await resolved()) operations.Succeed(operation);
                else operations.Error(operation);
            }
            catch
            {
                operations.Error(operation);
            }
        });

    internal async Task<T> Run<T>(Guid? id, string kind, Func<Operation?, Task<T>> action, bool cancellable = true,
        CancellationToken parent = default, string? title = null, string? subject = null)
    {
        var operation = Track(id, kind, title, cancellable, parent, subject);
        try
        {
            var value = await action(operation);
            Succeed(operation);
            return value;
        }
        catch (OperationCanceledException)
        {
            Abort(operation);
            throw;
        }
        catch
        {
            Error(operation);
            throw;
        }
    }

    private void Finish(Operation operation)
    {
        // The first terminal transition wins. A completion observed by a
        // background tracker must not be counted twice by a late request path.
        if (!active.TryRemove(operation.Id, out var removed) || !ReferenceEquals(removed, operation)) return;
        var keep = operation.TotalElapsed >= TimeSpan.FromSeconds(1) || operation.State is "failed" or "cancelled" ||
            operation.WasCancellationRequested || operation.WasDetached;
        operation.Dispose();
        // Sub-second searches and reads should not turn the manager into a log.
        // Failures, cancellations and operations whose result changed after a
        // cancel request (or after HTTP hand-off) remain visible for review.
        if (keep)
        {
            lock (recentGate)
            {
                recent[operation.Id] = operation;
                var cutoff = DateTimeOffset.UtcNow.AddMinutes(-5);
                foreach (var stale in recent.Where(item => item.Value.FinishedAt < cutoff)
                             .Select(item => item.Key).ToArray())
                    recent.Remove(stale);
                while (recent.Count > 30)
                {
                    var oldest = recent.MinBy(item => item.Value.FinishedAt ?? item.Value.StartedAt);
                    if (oldest.Key == default) break;
                    recent.Remove(oldest.Key);
                }
            }
        }
    }

    internal OperationView? Get(Guid id) =>
        active.TryGetValue(id, out var operation) ? operation.Snapshot() : null;

    internal bool? Cancel(Guid id)
    {
        if (!active.TryGetValue(id, out var operation)) return null;
        return operation.RequestCancel();
    }

    internal sealed record CancelState(bool Accepted, string State);

    // A cancel request is only an accepted request. The state returned here is
    // the current factual state ("cancelling", or already completed/failed if a
    // race resolved it), never a promise that the operation was cancelled.
    internal CancelState? CancelWithState(Guid id)
    {
        if (!active.TryGetValue(id, out var operation)) return null;
        var accepted = operation.RequestCancel();
        return new CancelState(accepted, operation.State);
    }

    internal (IReadOnlyList<OperationView> Active, IReadOnlyList<OperationView> Recent) Snapshot()
    {
        var running = active.Values.OrderBy(item => item.StartedAt).ThenBy(item => item.Id).Select(item => item.Snapshot()).ToArray();
        OperationView[] finished;
        lock (recentGate)
        {
            var cutoff = DateTimeOffset.UtcNow.AddMinutes(-5);
            foreach (var stale in recent.Where(item => item.Value.FinishedAt < cutoff).Select(item => item.Key).ToArray())
                recent.Remove(stale);
            finished = recent.Values.OrderByDescending(item => item.FinishedAt).Select(item => item.Snapshot(false)).ToArray();
        }
        return (running, finished);
    }

    internal sealed class Operation : IDisposable
    {
        // Throughput is a measurement, not a promise. Without a real progress
        // update for longer than this window the last speed/ETA is stale and
        // must be omitted until the next advance.
        internal static TimeSpan MetricFreshness { get; set; } = TimeSpan.FromSeconds(1);
        private readonly object gate = new();
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private long stageStarted = Stopwatch.GetTimestamp();
        private long lastProgressAt = Stopwatch.GetTimestamp();
        private DateTimeOffset lastProgressWall = DateTimeOffset.UtcNow;
        private readonly CancellationTokenSource cancellation;
        private CancellationTokenRegistration parentRegistration;
        private readonly bool standalone;
        private bool detached;
        private bool cancelRequested;
        private string? title;
        private string stage = "preparing";
        private string state = "running";
        private string? subject;
        private bool canCancel;
        private long done, total;
        private string unit = "items";
        private double? rate, remaining;
        private DateTimeOffset? finishedAt;
        private string? error;

        // Standalone operations are used before the web server exists (installer/setup)
        // and by the persisted storage hand-off. They share progress shape, not the registry.
        public Operation(string kind, string? title = null)
            : this(kind, Guid.NewGuid(), false, CancellationToken.None, title, null, standalone: true)
        {
        }

        internal Operation(string kind, Guid id, bool cancellable, CancellationToken parent, string? title = null,
            string? subject = null, bool standalone = false)
        {
            Kind = kind;
            Id = id;
            this.title = title;
            this.subject = subject;
            this.standalone = standalone;
            canCancel = cancellable;
            StartedAt = DateTimeOffset.UtcNow;
            lastProgressAt = stageStarted;
            lastProgressWall = StartedAt;
            // Link parent cancellation manually so MarkNonCancellable can detach
            // from an HTTP request that goes away after a child process started.
            cancellation = new CancellationTokenSource();
            if (parent.CanBeCanceled)
                parentRegistration = parent.Register(static value => ((Operation)value!).FromParent(), this);
        }

        public string Kind { get; }
        public Guid Id { get; }
        public string Title => title ?? DefaultTitle(Kind);
        public string? Subject => subject;
        public DateTimeOffset StartedAt { get; }
        public DateTimeOffset? FinishedAt => finishedAt;
        public string State { get { lock (gate) return state; } }
        public bool IsCancellationRequested => cancellation.IsCancellationRequested;
        public CancellationToken Token => cancellation.Token;
        public TimeSpan Elapsed => clock.Elapsed;
        internal TimeSpan TotalElapsed => clock.Elapsed;
        internal bool WasCancellationRequested { get { lock (gate) return cancelRequested; } }
        internal bool WasDetached { get { lock (gate) return detached; } }

        private void FromParent()
        {
            bool cancel = false;
            lock (gate)
            {
                if (detached || state != "running") return;
                state = "cancelling";
                canCancel = false;
                cancelRequested = true;
                cancel = true;
            }
            if (cancel)
            {
                try { cancellation.Cancel(); }
                catch (ObjectDisposedException) { }
                ClockChanged?.Invoke();
            }
        }

        public void Report(string phase, long completed = 0, long count = 0, string? unit = null)
        {
            lock (gate)
            {
                if (state != "running") return;
                var observed = Stopwatch.GetTimestamp();
                var nextDone = Math.Max(0, completed);
                var nextTotal = Math.Max(0, count);
                var stageChanged = stage != phase;
                var advanced = nextDone != done || nextTotal != total;
                if (stage != phase)
                {
                    stage = phase;
                    stageStarted = observed;
                    rate = null;
                    remaining = null;
                }
                if (stageChanged || advanced)
                {
                    lastProgressAt = observed;
                    lastProgressWall = DateTimeOffset.UtcNow;
                }
                done = nextDone;
                total = nextTotal;
                this.unit = unit ?? UnitFor(phase);
                if (stageChanged || advanced)
                {
                    var elapsed = Stopwatch.GetElapsedTime(stageStarted).TotalSeconds;
                    rate = done > 0 && elapsed >= 0.5 ? done / elapsed : null;
                    remaining = rate is > 0 && total > done ? (total - done) / rate.Value : null;
                }
            }
            ClockChanged?.Invoke();
        }

        public void Complete()
        {
            lock (gate)
            {
                if (finishedAt is not null) return;
                // A successful action is success, even if cancellation was
                // requested while it was finishing its last real change.
                state = "completed";
                finishedAt = DateTimeOffset.UtcNow;
                canCancel = false;
            }
            ClockChanged?.Invoke();
        }

        public void Cancel()
        {
            lock (gate)
            {
                if (finishedAt is not null) return;
                // Only reported when the action was actually interrupted
                // (OperationCanceledException while cancellation was requested).
                state = "cancelled";
                finishedAt = DateTimeOffset.UtcNow;
                canCancel = false;
            }
            ClockChanged?.Invoke();
        }

        public void Fail()
        {
            lock (gate)
            {
                if (finishedAt is not null) return;
                state = "failed";
                error = "Операция не завершена.";
                finishedAt = DateTimeOffset.UtcNow;
                canCancel = false;
            }
            ClockChanged?.Invoke();
        }

        public bool RequestCancel()
        {
            bool allowed;
            lock (gate)
            {
                allowed = state == "running" && canCancel;
                if (!allowed) return false;
                state = "cancelling";
                canCancel = false;
                cancelRequested = true;
            }
            try { cancellation.Cancel(); }
            catch (ObjectDisposedException) { }
            ClockChanged?.Invoke();
            return true;
        }

        public void MarkNonCancellable()
        {
            CancellationTokenRegistration registration;
            lock (gate)
            {
                detached = true;
                if (state == "running") canCancel = false;
                registration = parentRegistration;
                parentRegistration = default;
            }
            try { registration.Dispose(); }
            catch (ObjectDisposedException) { }
        }

        internal event Action? ClockChanged;

        public OperationView Snapshot(bool active = true)
        {
            lock (gate)
            {
                var elapsed = finishedAt is { } end ? (end - StartedAt).TotalSeconds : clock.Elapsed.TotalSeconds;
                var percent = total > 0 ? Math.Clamp(100d * done / total, 0, 100) : (double?)null;
                var activeState = state is "running" or "cancelling";
                var fresh = activeState && Stopwatch.GetElapsedTime(lastProgressAt) <= MetricFreshness;
                var shownRate = !activeState || fresh ? rate : null;
                var eta = fresh ? remaining : null;
                var canCancelNow = active && state == "running" && canCancel;
                return new OperationView(
                    Id.ToString(), Kind, Title, Subject, stage, state, done, total, unit, percent, shownRate, elapsed, eta,
                    eta is > 0 ? lastProgressWall.AddSeconds(eta.Value) : null, StartedAt, finishedAt, canCancelNow,
                    canCancelNow ? new OperationCancel("POST", "/workspace/operations/" + Id + "/cancel") : null, error);
            }
        }

        public void Dispose()
        {
            CancellationTokenRegistration registration;
            lock (gate)
            {
                registration = parentRegistration;
                parentRegistration = default;
            }
            try { registration.Dispose(); }
            catch (ObjectDisposedException) { }
            // A finished operation must not leave parent registrations alive.
            // The CTS itself is kept tiny and its cancellation is observable until collection.
            if (finishedAt is not null)
            {
                try { cancellation.Dispose(); }
                catch (ObjectDisposedException) { }
            }
        }

        private static string UnitFor(string phase) => phase is "copying" or "verifying" or "uploading" or "downloading" or
            "checksum" or "records" or "search" ? "bytes" : "items";

        private static string DefaultTitle(string kind) => kind switch
        {
            "backup" => "Резервное копирование",
            "restore" => "Восстановление из копии",
            "integrity" => "Проверка оригиналов",
            "storage-move" => "Перенос рабочего хранилища",
            "indexing" => "Обновление поискового индекса",
            "search" => "Поиск по архиву",
            "inventory" => "Обзор хранилища",
            "import-upload" => "Загрузка выгрузки",
            "import-json" => "Импорт JSON",
            "llm-search" => "Поиск с помощью LLM",
            "llm-image" => "Анализ изображения",
            "llm-test" => "Проверка подключения модели",
            "llm" => "Задача LLM",
            "scan" => "Проверка папок импорта",
            "import" => "Импорт выгрузки",
            "setup" => "Обновление архива",
            "backups-list" => "Список резервных копий",
            "sftp-check" => "Проверка SFTP",
            "sftp-list" => "Список копий SFTP",
            "duplicates" => "Поиск дубликатов",
            _ => kind
        };
    }
}
