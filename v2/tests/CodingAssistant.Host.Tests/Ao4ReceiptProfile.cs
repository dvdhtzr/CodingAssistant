using System.Collections.Concurrent;
using System.Data.Common;
using System.Diagnostics;
using CodingAssistant.Application.Agents;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Host.Tests;

/// <summary>Installed only for a single profiled workload, after host startup and before the timed
/// workflow. EF diagnostics are read-only: never enumerate tracked entries, query the database,
/// record SQL, parameter values, entity contents or exception messages.</summary>
internal sealed class Ao4ReceiptProfile : IDisposable, IObserver<DiagnosticListener>,
    IObserver<KeyValuePair<string, object?>>
{
    private const string Prefix = "Microsoft.EntityFrameworkCore.";
    private static readonly HashSet<string> Events = new(StringComparer.Ordinal)
    {
        Prefix + "Infrastructure.ContextInitialized",
        Prefix + "Infrastructure.ContextDisposed",
        Prefix + "Update.SaveChangesStarting",
        Prefix + "Update.SaveChangesCompleted",
        Prefix + "Update.SaveChangesFailed",
        Prefix + "Update.SaveChangesCanceled",
        Prefix + "Database.Command.CommandExecuted",
        Prefix + "Database.Command.CommandError",
        Prefix + "Database.Transaction.TransactionStarted",
        Prefix + "Database.Transaction.TransactionCommitted",
        Prefix + "Database.Transaction.TransactionRolledBack",
        Prefix + "Database.Transaction.TransactionDisposed",
        Prefix + "Database.Transaction.CreatedTransactionSavepoint",
        Prefix + "Database.Transaction.RolledBackToTransactionSavepoint",
        Prefix + "Database.Transaction.ReleasedTransactionSavepoint",
    };

    private readonly Action<string, int, double> _record;
    private readonly ActivityListener _phases;
    private readonly IDisposable _all;
    private readonly ConcurrentBag<IDisposable> _subscriptions = new();
    private readonly ConcurrentDictionary<DbContext, long> _contexts = new();
    private readonly ConcurrentDictionary<DbContext, long> _saves = new();
    private int _disposed;

    internal Ao4ReceiptProfile(Action<string, int, double> record)
    {
        _record = record;
        _phases = new ActivityListener
        {
            ShouldListenTo = source => source.Name == Ao4PerformanceDiagnostics.SourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            SampleUsingParentId = (ref ActivityCreationOptions<string> _) => ActivitySamplingResult.AllData,
            ActivityStopped = activity => _record(activity.OperationName, 0, activity.Duration.TotalMilliseconds),
        };
        ActivitySource.AddActivityListener(_phases);
        _all = DiagnosticListener.AllListeners.Subscribe(this);
    }

    public void OnNext(DiagnosticListener listener)
    {
        if (listener.Name == "Microsoft.EntityFrameworkCore")
        {
            _subscriptions.Add(listener.Subscribe(this, Events.Contains));
        }
    }

    public void OnNext(KeyValuePair<string, object?> notification)
    {
        try
        {
            if (notification.Value is not { } data || !Events.Contains(notification.Key))
            {
                return;
            }

            // Only read explicitly allowed metadata properties. Never serialize EF event objects.
            var type = data.GetType();
            var context = type.GetProperty("Context")?.GetValue(data) as DbContext;
            var name = notification.Key[(notification.Key.LastIndexOf('.') + 1)..];
            var now = Stopwatch.GetTimestamp();
            var scope = Scope();
            var duration = type.GetProperty("Duration")?.GetValue(data) is TimeSpan elapsed
                ? elapsed.TotalMilliseconds : 0;
            _record("ef.event." + name, 0, duration);
            if (context is not null)
            {
                switch (name)
                {
                    case "ContextInitialized":
                        _contexts[context] = now;
                        break;
                    case "ContextDisposed":
                        if (_contexts.TryRemove(context, out var opened))
                        {
                            _record("ef.context-lifetime", 0, Stopwatch.GetElapsedTime(opened, now).TotalMilliseconds);
                        }
                        else
                        {
                            _record("ef.context-disposed-before-window", 0, 0);
                        }

                        break;
                    case "SaveChangesStarting":
                        _saves[context] = now;
                        break;
                    case "SaveChangesCompleted":
                    case "SaveChangesFailed":
                    case "SaveChangesCanceled":
                        if (_saves.TryRemove(context, out var started))
                        {
                            _record("ef.save." + name + "." + scope, 0,
                                Stopwatch.GetElapsedTime(started, now).TotalMilliseconds);
                        }

                        break;
                }
            }

            if (name == "CommandExecuted" && type.GetProperty("Command")?.GetValue(data) is DbCommand command)
            {
                // Classify only the fixed activity table name and INSERT keyword; never retain SQL.
                var sql = command.CommandText;
                var activity = sql.Contains("INSERT", StringComparison.OrdinalIgnoreCase) &&
                    (sql.Contains("\"activity_events\"", StringComparison.OrdinalIgnoreCase) ||
                     sql.Contains("\"ActivityEvents\"", StringComparison.OrdinalIgnoreCase));
                _record("ef.command." + (activity ? "activity-write." : "other.") + scope, 0, duration);
            }
        }
        catch (Exception)
        {
            _record("ef.diagnostic-error", 0, 0);
        }
    }

    private static string Scope()
    {
        for (var activity = System.Diagnostics.Activity.Current; activity is not null; activity = activity.Parent)
        {
            if (activity.Source.Name == Ao4PerformanceDiagnostics.SourceName)
            {
                return activity.OperationName;
            }
        }

        return "unscoped";
    }

    public void OnError(Exception error) => _record("ef.diagnostic-error", 0, 0);
    public void OnCompleted() { }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _all.Dispose();
        foreach (var subscription in _subscriptions)
        {
            subscription.Dispose();
        }

        _phases.Dispose();
        _record("ef.context-open-at-boundary", _contexts.Count, 0);
        _record("ef.save-open-at-boundary", _saves.Count, 0);
        _contexts.Clear();
        _saves.Clear();
    }
}
