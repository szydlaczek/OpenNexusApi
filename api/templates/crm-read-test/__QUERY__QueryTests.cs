using OpenNexus.Modules.__MODULE__.Features.__QUERY__;
using OpenNexus.Platform.Application;
using Xunit;

namespace OpenNexusApi.Tests.Unit.__MODULE__;

public sealed class __QUERY__QueryTests
{
    [Fact]
    public async Task Starter_denies_direct_read()
    {
        var query = new __QUERY__Query();
#if (kind == "guarded")
        Assert.IsAssignableFrom<HumanPermissionRequest<__QUERY__Response>>(query);
#else
        Assert.IsAssignableFrom<MembershipRequest<__QUERY__Response>>(query);
#endif
        var handler = new __QUERY__Handler();
        await Assert.ThrowsAsync<RequestAccessDeniedException>(() =>
            handler.Handle(query, CancellationToken.None).AsTask());
    }
}
