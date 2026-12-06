using Microsoft.Extensions.Logging;
using OpenNexus.Modules.Customers.Contracts;
using OpenNexus.Platform.Core.Events;

namespace OpenNexus.Modules.Customers.Subscribers;

internal sealed class CustomerCreatedLogger(ILogger<CustomerCreatedLogger> logger) : IEventHandler<CustomerCreatedEvent>
{
    public Task HandleAsync(CustomerCreatedEvent message, CancellationToken cancellationToken)
    {
        logger.LogInformation("Customer {CustomerId} created for tenant {TenantId}", message.CustomerId, message.TenantId);
        return Task.CompletedTask;
    }
}
