using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OpenNexus.Modules.Integrations.Domain;
using OpenNexus.Modules.Integrations.Persistence;
using OpenNexus.Modules.Integrations.Services;
using OpenNexus.Platform.Core.Security;

namespace OpenNexusApi.Tests.Integration;

// Capture formatted and structured state, scopes and exceptions. Nothing is forwarded to a real sink.
internal sealed class ProbeLogs : ILoggerProvider, ISupportExternalScope
{
    private IExternalScopeProvider scopes = new LoggerExternalScopeProvider();
    private volatile Capture? active;
    public sealed class Capture : ConcurrentQueue<(string Category, string Text)>, IDisposable
    {
        private readonly ProbeLogs logs;
        public Capture(ProbeLogs logs) { this.logs = logs; logs.active = this; }
        public void Dispose() => logs.active = null;
    }
    public void SetScopeProvider(IExternalScopeProvider provider) => scopes = provider;
    public ILogger CreateLogger(string categoryName) => new Sink(this, categoryName);
    public void Dispose() { }

    private sealed class Sink(ProbeLogs logs, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => logs.scopes.Push(state);
        public bool IsEnabled(LogLevel level) => true;
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (logs.active is not { } entries) return;
            var parts = new List<string?> { formatter(state, exception), exception?.ToString(), Describe(state) };
            logs.scopes.ForEachScope((scope, list) => list.Add(Describe(scope)), parts);
            entries.Enqueue((category, string.Join("\n", parts)));
        }

        private static string? Describe(object? value) => value is IEnumerable<KeyValuePair<string, object?>> fields
            ? string.Join(" ", fields.Select(f => $"{f.Key}={f.Value}")) : value?.ToString();
    }
}

public sealed partial class IntegrationJobAccessTests
{
    [Theory]
    [InlineData("denied", JobFailure.Permanent)]
    [InlineData("timeout", JobFailure.Timeout)]
    [InlineData("transient", JobFailure.Transient)]
    [InlineData("permanent", JobFailure.Permanent)]
    public async Task AC07_attempt_logs_exclude_identity_payload_credentials_and_exception_details(
        string scenario, JobFailure expected)
    {
        using var client = fixture.Client(tenant, [UserProbeAccess.Permission]);
        using var scope = fixture.Factory.Services.CreateScope();
        var services = scope.ServiceProvider;
        var logger = services.GetRequiredService<ILoggerFactory>();
        var options = new DbContextOptionsBuilder<IntegrationsDbContext>(Options).UseLoggerFactory(logger).Options;
        var clock = new IntegrationJobTests.AttemptClock();
        var errorMarker = $"probe-error-{Guid.NewGuid():N}";
        using var logs = new ProbeLogs.Capture(fixture.Logs);
        var id = await Enqueue(client, command);
        Assert.Contains(logs, e => e.Category == "Microsoft.EntityFrameworkCore.Database.Command" &&
            e.Text.Contains("INSERT INTO integrations.jobs"));
        var lease = Assert.IsType<JobLease>(await new IntegrationJobClaimer(options, new Scope(tenant), clock).ClaimAsync());
        Assert.Equal(id, lease.JobId);
        await using var db = fixture.IntegrationsContext(tenant);
        await db.Database.ExecuteSqlRawAsync("CREATE TABLE IF NOT EXISTS user_probe_effects (tenant_id uuid NOT NULL)");
        var stored = await db.Jobs.AsNoTracking().SingleAsync();
        Assert.Equal(lease.Token, stored.LeaseToken);
        Assert.Equal(command.Reference.ToString("N"), stored.IdempotencyKey);
        Assert.False(string.IsNullOrEmpty(stored.ActorSubject));
        Assert.False(string.IsNullOrEmpty(stored.ActorIssuer));
        if (scenario == "denied") await Revoke("permission");

        var effect = new Effect(() =>
        {
            if (scenario == "timeout")
            {
                clock.Expire();
                throw new TimeoutException(errorMarker);
            }
            throw new ProbeEffectException(scenario == "transient");
        });
        var runner = new ProbeJobCompletion(options, new Scope(tenant), clock, effect,
            services.GetRequiredService<IMembershipAccessReader>());
        var outcome = await runner.RunAttemptAsync(id, lease.Token);
        Assert.Equal(expected == JobFailure.Permanent ? AttemptOutcome.Failed : AttemptOutcome.RetryScheduled, outcome);
        Assert.Equal(scenario != "denied", effect.Called);
        Assert.Equal(expected, (await db.Jobs.AsNoTracking().SingleAsync()).Failure);
        Assert.Empty(await db.JobReceipts.ToArrayAsync());

        // Actor attribution belongs to the restricted audit record. Only property names describe changed values.
        await using var ops = fixture.OperationsContext();
        var created = await ops.Audit.SingleAsync(a => a.TenantId == tenant && a.EntityId == id && a.Operation == "Created");
        Assert.Equal(stored.ActorIssuer, created.ActorIssuer);
        Assert.Equal(stored.ActorSubject, created.ActorSubject);
        Assert.Contains(nameof(IntegrationJob.Reference), created.ChangedProperties);

        // A technical producer has an independent opaque key, unlike the reference-derived user key.
        var key = $"probe-key-{Guid.NewGuid():N}";
        await using var technical = new IntegrationsDbContext(options, new Scope(tenant));
        var technicalId = await new IntegrationJobQueue(technical).EnqueueAsync(new(command.Reference), key, clock.GetUtcNow());
        Assert.Equal(JobState.Cancelled, await new IntegrationJobCancellation(options, new Scope(tenant), clock)
            .CancelAsync(technicalId));

        // Require both the execution transaction and the separate failure write in the captured logs.
        var entries = logs.ToArray();
        Assert.Contains(entries, e => e.Category == "Microsoft.EntityFrameworkCore.Database.Command" &&
            e.Text.Contains("pg_advisory_xact_lock") && e.Text.Contains("hashtextextended"));
        Assert.Contains(entries, e => e.Text.Contains("UPDATE integrations.jobs") && e.Text.Contains("\"Failure\" ="));
        var markers = new[] { key, technicalId.ToString(), technicalId.ToString("N"),
            id.ToString(), id.ToString("N"), command.Reference.ToString(), stored.IdempotencyKey,
            lease.Token.ToString(), lease.Token.ToString("N"), stored.ActorIssuer!, stored.ActorSubject!,
            client.DefaultRequestHeaders.Authorization!.Parameter!, errorMarker, "Local probe failed.",
            nameof(ProbeEffectException), nameof(TimeoutException) };
        foreach (var entry in entries)
            Assert.False(markers.Any(m => entry.Text.Contains(m, StringComparison.OrdinalIgnoreCase)),
                $"Unexpected probe data in {entry.Category}");
    }
}
