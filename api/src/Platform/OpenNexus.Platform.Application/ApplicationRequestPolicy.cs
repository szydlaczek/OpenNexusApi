using JasperFx;
using JasperFx.CodeGeneration;
using Wolverine.Configuration;
using Wolverine.Runtime.Handlers;
using OpenNexus.Platform.Core.Events;
using Wolverine.ErrorHandling;

namespace OpenNexus.Platform.Application;

public sealed class ApplicationRequestPolicy : IHandlerPolicy
{
    public void Apply(IReadOnlyList<HandlerChain> chains, GenerationRules rules, IServiceContainer container)
    {
        foreach (var chain in chains)
        {
            // Infrastructure-only notification: resolves canonical event data, never a business command.
            if (chain.MessageType == typeof(RecordedChange))
            {
                chain.OnException<Exception>().ScheduleRetry(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(30));
                continue;
            }
            if (!typeof(IApplicationRequest).IsAssignableFrom(chain.MessageType))
            {
                if (chain.MessageType.Assembly.GetName().Name!.StartsWith("OpenNexus", StringComparison.Ordinal))
                    throw new InvalidOperationException($"Application message {chain.MessageType.FullName} must declare its access requirements.");
                continue;
            }
            chain.AddMiddleware(typeof(ApplicationRequestMiddleware<>).MakeGenericType(chain.MessageType), "BeforeAsync");
        }
    }
}
