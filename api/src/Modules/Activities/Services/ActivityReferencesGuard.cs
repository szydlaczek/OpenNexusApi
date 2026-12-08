using FluentValidation;
using FluentValidation.Results;
using OpenNexus.Modules.Contacts.PublicContracts;
using OpenNexus.Modules.Customers.PublicContracts;
using OpenNexus.Platform.Application;
using OpenNexus.Platform.Core.MultiTenancy;
using OpenNexus.Platform.Core.Security;

namespace OpenNexus.Modules.Activities.Services;

public sealed class ActivityReferencesGuard(ICustomerLookup customers, IContactLookup contacts,
    IUserAccessService accessService, ICurrentUser user, ITenantContext tenant)
{
    public async Task EnsureAsync(Guid? customerId, Guid? contactId, CancellationToken ct)
    {
        if (customerId is null && contactId is null) return;
        var access = await accessService.GetAccessAsync(user.Principal, tenant.RequiredTenantId, ct);
        if (!access.IsActive || customerId is not null && !access.Permissions.Contains(CustomerReferences.ReadPermission) ||
            contactId is not null && !access.Permissions.Contains(ContactReferences.ReadPermission)) throw new RequestAccessDeniedException();
        if (customerId is { } customer && !await customers.ExistsAsync(customer, ct))
            throw new ValidationException([new ValidationFailure("CustomerId", "The selected customer is unavailable in this tenant.")]);
        if (contactId is { } contact && !await contacts.ExistsAsync(contact, ct))
            throw new ValidationException([new ValidationFailure("ContactId", "The selected contact is unavailable in this tenant.")]);
    }
}
