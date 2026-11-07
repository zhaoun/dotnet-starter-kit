using System.Linq.Expressions;
using FSH.Framework.Jobs.Services;
using Hangfire;
using Hangfire.Common;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace FSH.Starter.Private.Api;

/// <summary>
/// Recurring-job registration sink used ONLY by <c>--dump-endpoints</c>.
///
/// <para>
/// Printing the route table has to run each module's <c>MapEndpoints</c>, and Auditing schedules its
/// retention purge there — which with real Hangfire storage means opening a Postgres connection. The
/// inspection mode exists precisely so the private route surface can be asserted where there is no
/// database: an air-gapped pre-sales demo, a CI job with no service container. So the scheduler is
/// replaced by one that records nothing and touches nothing.
/// </para>
/// <para>
/// Everything else stays identical, and that is the value of doing it this way instead of turning jobs
/// off: <c>IJobService</c> and <c>IBackgroundJobClient</c> remain registered, so a handler whose
/// constructor cannot be satisfied still fails here exactly as it would on a real boot. This is the same
/// seam the SaaS DbMigrator uses with <c>NoOpJobService</c>, for the same reason.
/// </para>
/// </summary>
internal sealed class RecordingRecurringJobManager : IRecurringJobManager
{
    public void AddOrUpdate(string? recurringJobId, Expression<Action> methodCall, string? cronExpression)
    {
    }

    public void AddOrUpdate(
        string? recurringJobId,
        Expression<Action> methodCall,
        string? cronExpression,
        RecurringJobOptions options)
    {
    }

    public void AddOrUpdate<T>(
        string? recurringJobId,
        Expression<Action<T>> methodCall,
        string? cronExpression)
    {
    }

    public void AddOrUpdate<T>(
        string? recurringJobId,
        Expression<Action<T>> methodCall,
        string? cronExpression,
        RecurringJobOptions options)
    {
    }

    public void AddOrUpdate(string? recurringJobId, Job job, string? cronExpression, RecurringJobOptions options)
    {
    }

    public void Trigger(string recurringJobId)
    {
    }

    public void RemoveIfExists(string? recurringJobId)
    {
    }

    public void TriggerJob(params string[] recurringJobIds)
    {
    }
}

internal static class InspectionJobRegistration
{
    /// <summary>
    /// Replaces the Hangfire-backed scheduler and enqueue path after <c>AddHeroCore</c> registered them,
    /// and only for the inspection run. Files' module mapping enqueues an orphan-cleanup pass and Auditing
    /// registers a retention cron, so both sinks are needed to print the route table offline.
    /// </summary>
    internal static void Apply(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.Replace(ServiceDescriptor.Singleton<IRecurringJobManager, RecordingRecurringJobManager>());
        services.Replace(ServiceDescriptor.Singleton<IJobService, RecordingJobService>());
    }
}

/// <summary>
/// <see cref="IJobService"/> sink for the endpoint dump. Same reasoning as
/// <see cref="RecordingRecurringJobManager"/>, and the same seam the SaaS DbMigrator uses for its own
/// no-op — except this one accepts instead of throwing, because module mapping genuinely enqueues here.
/// </summary>
internal sealed class RecordingJobService : IJobService
{
    private const string Accepted = "inspection-only";

    public bool Delete(string jobId) => true;

    public bool Delete(string jobId, string fromState) => true;

    public string Enqueue(Expression<Action> methodCall) => Accepted;

    public string Enqueue(string queue, Expression<Func<Task>> methodCall) => Accepted;

    public string Enqueue(Expression<Func<Task>> methodCall) => Accepted;

    public string Enqueue<T>(Expression<Action<T>> methodCall) => Accepted;

    public string Enqueue<T>(Expression<Func<T, Task>> methodCall) => Accepted;

    public bool Requeue(string jobId) => true;

    public bool Requeue(string jobId, string fromState) => true;

    public string Schedule(Expression<Action> methodCall, TimeSpan delay) => Accepted;

    public string Schedule(Expression<Func<Task>> methodCall, TimeSpan delay) => Accepted;

    public string Schedule(Expression<Action> methodCall, DateTimeOffset enqueueAt) => Accepted;

    public string Schedule(Expression<Func<Task>> methodCall, DateTimeOffset enqueueAt) => Accepted;

    public string Schedule<T>(Expression<Action<T>> methodCall, TimeSpan delay) => Accepted;

    public string Schedule<T>(Expression<Func<T, Task>> methodCall, TimeSpan delay) => Accepted;

    public string Schedule<T>(Expression<Action<T>> methodCall, DateTimeOffset enqueueAt) => Accepted;

    public string Schedule<T>(Expression<Func<T, Task>> methodCall, DateTimeOffset enqueueAt) => Accepted;
}
