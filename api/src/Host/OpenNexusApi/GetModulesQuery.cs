using Mediator;
using OpenNexus.Platform.Application;
using OpenNexus.Platform.Core.Modules;

namespace OpenNexusApi;

public sealed record ModuleResponse(string Id);
public sealed record GetModulesQuery : MembershipRequest<IReadOnlyList<ModuleResponse>>;
public sealed class GetModulesHandler(ModuleRegistry registry) : IRequestHandler<GetModulesQuery, IReadOnlyList<ModuleResponse>>
{
    public ValueTask<IReadOnlyList<ModuleResponse>> Handle(GetModulesQuery request, CancellationToken ct) =>
        ValueTask.FromResult<IReadOnlyList<ModuleResponse>>(registry.Modules.Select(module => new ModuleResponse(module.Id)).ToArray());
}
