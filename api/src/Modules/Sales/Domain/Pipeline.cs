using OpenNexus.Platform.Domain;

namespace OpenNexus.Modules.Sales.Domain;

public sealed record StageDefinition(Guid? Id, string Name, int Probability, bool IsActive = true);

public sealed class Pipeline : TenantEntity, IAggregateRoot
{
    private readonly List<PipelineStage> _stages = [];
    public string Name { get; private set; } = "";
    public string NormalizedName { get; private set; } = "";
    public bool IsActive { get; private set; } = true;
    public long Version { get; private set; } = 1;
    public IReadOnlyList<PipelineStage> Stages => _stages.AsReadOnly();
    private Pipeline() { }
    private Pipeline(Guid tenantId) : base(tenantId) { }

    public static Pipeline Create(Guid tenantId, string name, bool isActive, IEnumerable<StageDefinition> stages)
    {
        var result = new Pipeline(tenantId);
        result.Configure(name, isActive, stages);
        return result;
    }
    public void Update(long expectedVersion, string name, bool isActive, IEnumerable<StageDefinition> stages)
    {
        SalesRules.Version(Version, expectedVersion);
        Configure(name, isActive, stages);
        Version++;
    }
    private void Configure(string name, bool isActive, IEnumerable<StageDefinition> stages)
    {
        var title = DomainRules.Text(name, 100, "pipeline_name");
        var definitions = stages?.ToArray();
        if (definitions is null || definitions.Length is < 1 or > 30 || definitions.Any(s => s is null))
            SalesRules.Invalid("stages", "A pipeline requires 1-30 stages.");
        var plans = definitions!.Select((s, position) => new
        {
            s.Id, Name = DomainRules.Text(s.Name, 100, "stage_name"), s.Probability, s.IsActive, Position = position
        }).ToArray();
        if (plans.Any(s => s.Probability is < 0 or > 100) || !plans.Any(s => s.IsActive) ||
            plans.Select(s => s.Name.ToUpperInvariant()).Distinct(StringComparer.Ordinal).Count() != plans.Length)
            SalesRules.Invalid("stages", "Stage names must be distinct, probability 0-100, and at least one stage active.");
        var ids = plans.Where(s => s.Id.HasValue).Select(s => s.Id!.Value).ToArray();
        if (ids.Distinct().Count() != ids.Length || ids.Any(id => !_stages.Any(s => s.Id == id)))
            SalesRules.Invalid("stage_id", "Only existing stages from this pipeline can supply an ID.");
        if (_stages.Any(stage => !ids.Contains(stage.Id)))
            SalesRules.Conflict("stage_history_required", "Include every existing stage; archive stages instead of removing them.");
        // All validation precedes mutation, including existing child changes.
        foreach (var plan in plans)
        {
            var stage = plan.Id is { } id ? _stages.Single(s => s.Id == id) : PipelineStage.Create(TenantId, Id);
            stage.Configure(plan.Name, plan.Probability, plan.IsActive, plan.Position);
            if (plan.Id is null) _stages.Add(stage);
        }
        Name = title;
        NormalizedName = title.ToUpperInvariant();
        IsActive = isActive;
    }
}

public sealed class PipelineStage : TenantEntity
{
    public Guid PipelineId { get; private set; }
    public string Name { get; private set; } = "";
    public int Position { get; private set; }
    public int Probability { get; private set; }
    public bool IsActive { get; private set; }
    private PipelineStage() { }
    private PipelineStage(Guid tenantId, Guid pipelineId) : base(tenantId) => PipelineId = pipelineId;
    internal static PipelineStage Create(Guid tenantId, Guid pipelineId) => new(tenantId, pipelineId);
    internal void Configure(string name, int probability, bool active, int position)
    {
        Name = name; Probability = probability; IsActive = active; Position = position;
    }
}
