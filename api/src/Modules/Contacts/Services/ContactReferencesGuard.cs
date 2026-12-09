using FluentValidation;
using FluentValidation.Results;
using Microsoft.EntityFrameworkCore;
using OpenNexus.Modules.Contacts.Persistence;
using OpenNexus.Modules.Contacts.PublicContracts;
using OpenNexus.Modules.Customers.PublicContracts;
using OpenNexus.Platform.Application;
using OpenNexus.Platform.Core.MultiTenancy;
using OpenNexus.Platform.Core.Security;

namespace OpenNexus.Modules.Contacts.Services;

public sealed class ContactLookup(ContactsDbContext db) : IContactLookup
{
    public Task<ContactReference?> FindAsync(Guid contactId, CancellationToken cancellationToken) =>
        db.Contacts.AsNoTracking().Where(contact => contact.Id == contactId)
            .Select(contact => new ContactReference(contact.Id, contact.CustomerId)).SingleOrDefaultAsync(cancellationToken);

    public Task<bool> ExistsAsync(Guid contactId, CancellationToken cancellationToken) =>
        db.Contacts.AnyAsync(contact => contact.Id == contactId, cancellationToken);
}
public sealed class ContactReferencesGuard(ICustomerLookup customers, IUserAccessService accessService, ICurrentUser user, ITenantContext tenant)
{
    public async Task EnsureAsync(Guid? customerId, CancellationToken ct)
    {
        if (customerId is not { } id) return;
        var access = await accessService.GetAccessAsync(user.Principal, tenant.RequiredTenantId, ct);
        if (!access.IsActive || !access.Permissions.Contains(CustomerReferences.ReadPermission)) throw new RequestAccessDeniedException();
        if (!await customers.ExistsAsync(id, ct))
            throw new ValidationException([new ValidationFailure("CustomerId", "The selected customer is unavailable in this tenant.")]);
    }
}
