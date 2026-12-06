namespace OpenNexus.Modules.Customers.Contracts;

public sealed record CustomerCreatedEvent(Guid TenantId, Guid CustomerId);
