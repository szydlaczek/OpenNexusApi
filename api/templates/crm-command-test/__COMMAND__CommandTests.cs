using OpenNexus.Modules.__MODULE__.Features.__COMMAND__;
using OpenNexus.Platform.Application;
using Xunit;

namespace OpenNexusApi.Tests.Unit.__MODULE__;

public sealed class __COMMAND__CommandTests
{
    [Fact]
    public async Task Starter_denies_direct_command()
    {
        var command = new __COMMAND__Command(new __COMMAND__Input());
#if (guarded)
        Assert.IsAssignableFrom<HumanPermissionRequest<__COMMAND__Outcome>>(command);
#else
        Assert.IsAssignableFrom<MembershipRequest<__COMMAND__Outcome>>(command);
#endif
        var handler = new __COMMAND__Handler();
        await Assert.ThrowsAsync<RequestAccessDeniedException>(() =>
            handler.Handle(command, CancellationToken.None).AsTask());
    }
}
