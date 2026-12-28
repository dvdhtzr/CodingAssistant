using CodingAssistant.Domain;

namespace CodingAssistant.Application.Inference;

public sealed record InferenceCapacity(int Capacity, int Active, int Waiting, int MaxWaiting);

public sealed class InferenceSchedulerOptions
{
    /// <summary>Concurrent local model requests (1–4). One protects constrained hardware.</summary>
    public int Capacity { get; set; } = 1;

    public int MaxWaiting { get; set; } = 32;

    /// <summary>Longer than one whole model request, so a slow call does not fail the next one in line.</summary>
    public TimeSpan WaitTimeout { get; set; } = TimeSpan.FromMinutes(35);
}

/// <summary>
/// Process-wide admission gate for local inference (ported from v1 <c>LocalInferenceScheduler</c>,
/// now a DI singleton configured by options instead of a static). A slot is a provider resource
/// only; it carries no source or execution authority. Waiters are served in order.
/// </summary>
public sealed class InferenceScheduler
{
    private readonly SemaphoreSlim _slots;
    private readonly Lock _sync = new();
    private readonly int _capacity;
    private readonly int _maxWaiting;
    private readonly TimeSpan _waitTimeout;
    private int _active;
    private int _waiting;

    public InferenceScheduler(InferenceSchedulerOptions options)
    {
        if (options.Capacity is < 1 or > 4 || options.MaxWaiting is < 1 or > 128 ||
            options.WaitTimeout <= TimeSpan.Zero || options.WaitTimeout > TimeSpan.FromHours(1))
        {
            throw new ArgumentOutOfRangeException(nameof(options));
        }

        _capacity = options.Capacity;
        _maxWaiting = options.MaxWaiting;
        _waitTimeout = options.WaitTimeout;
        _slots = new SemaphoreSlim(_capacity, _capacity);
    }

    public InferenceCapacity Snapshot()
    {
        lock (_sync)
        {
            return new(_capacity, _active, _waiting, _maxWaiting);
        }
    }

    /// <summary>
    /// Takes a slot. Calls <paramref name="onQueued"/> once if the caller has to wait.
    /// Throws <see cref="ErrorCode.InferenceQueueFull"/> or <see cref="ErrorCode.InferenceQueueTimeout"/>.
    /// </summary>
    public async Task<IDisposable> AcquireAsync(CancellationToken cancellation, Func<Task>? onQueued = null)
    {
        cancellation.ThrowIfCancellationRequested();
        lock (_sync)
        {
            // No queue jumping: take a free slot directly only when nobody is waiting.
            if (_waiting == 0 && _slots.Wait(0, cancellation))
            {
                _active++;
                return new Slot(this);
            }

            if (_waiting >= _maxWaiting)
            {
                throw new DomainException(ErrorCode.InferenceQueueFull);
            }

            _waiting++;
        }

        var acquired = false;
        try
        {
            if (onQueued is not null)
            {
                await onQueued();
            }

            acquired = await _slots.WaitAsync(_waitTimeout, cancellation);
            if (!acquired)
            {
                throw new DomainException(ErrorCode.InferenceQueueTimeout);
            }

            lock (_sync)
            {
                _waiting--;
                _active++;
            }

            return new Slot(this);
        }
        catch
        {
            lock (_sync)
            {
                _waiting--;
                if (acquired)
                {
                    _slots.Release();
                }
            }

            throw;
        }
    }

    private void Release()
    {
        lock (_sync)
        {
            _active--;
            _slots.Release();
        }
    }

    private sealed class Slot(InferenceScheduler owner) : IDisposable
    {
        private int _released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
            {
                owner.Release();
            }
        }
    }
}
