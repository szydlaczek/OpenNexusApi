using System.Text.Json;
using FluentValidation;
using FluentValidation.Results;
using Microsoft.EntityFrameworkCore;
using OpenNexus.Modules.Contacts.Contracts;
using OpenNexus.Modules.Contacts.Domain;
using OpenNexus.Modules.Contacts.Permissions;
using OpenNexus.Modules.Contacts.Persistence;
using OpenNexus.Modules.Contacts.Services;
using OpenNexus.Platform.Application;
using OpenNexus.Platform.Core.Contracts;
using OpenNexus.Platform.Core.Metadata;
using OpenNexus.Platform.Core.MultiTenancy;
using OpenNexus.Platform.Persistence;

namespace OpenNexus.Modules.Contacts.Features;

public sealed record CreateContactCommand(ContactInput Input) : PermissionRequest<ContactResponse>(ContactPermissions.Create), IHasInput<ContactInput>;
public sealed record UpdateContactCommand(Guid Id, UpdateContactInput Input, bool BasicDetailsOnly = false) : PermissionRequest<ContactResponse?>(ContactPermissions.Update), IHasInput<UpdateContactInput>;
public sealed record DeleteContactCommand(Guid Id, long ExpectedVersion) : PermissionRequest<bool>(ContactPermissions.Delete);
public sealed record GetContactQuery(Guid Id) : PermissionRequest<ContactResponse?>(ContactPermissions.Read);
public sealed record ListContactsQuery(int Page = 1, int PageSize = 20, string? Search = null, Guid? CustomerId = null,
    bool? IsActive = null, string? CustomField = null, string? CustomValue = null)
    : PermissionRequest<PagedResult<ContactResponse>>(ContactPermissions.Read), IPagedRequest;

public sealed class CreateContactHandler(ContactsDbContext db, ITenantContext tenant, ICustomFieldService fields, ContactReferencesGuard references)
{
    public async Task<ContactResponse> Handle(CreateContactCommand request, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await EntitySchemaLocks.AcquireAsync(db, tenant.RequiredTenantId, ContactsMetadata.EntityType, false, ct);
        var input = request.Input;
        await references.EnsureAsync(input.CustomerId, ct);
        var schema = await fields.LoadAsync(ContactsMetadata.EntityType, ct);
        var contact = Contact.Create(tenant.RequiredTenantId, input.FirstName, input.LastName, input.Email, input.Phone, input.JobTitle,
            input.CustomerId, input.IsActive, schema.PrepareWrite(input.CustomFields));
        db.Contacts.Add(contact);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return ContactResponse.From(contact, schema.Read(contact.CustomFields));
    }
}
public sealed class UpdateContactHandler(ContactsDbContext db, ITenantContext tenant, ICustomFieldService fields, ContactReferencesGuard references)
{
    public async Task<ContactResponse?> Handle(UpdateContactCommand request, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await EntitySchemaLocks.AcquireAsync(db, tenant.RequiredTenantId, ContactsMetadata.EntityType, false, ct);
        var contact = await db.Contacts.FromSqlInterpolated($"SELECT * FROM contacts.contacts WHERE \"Id\" = {request.Id} AND \"TenantId\" = {tenant.RequiredTenantId} FOR UPDATE").SingleOrDefaultAsync(ct);
        if (contact is null) return null;
        contact.EnsureVersion(request.Input.ExpectedVersion);
        var input = request.Input.Values;
        if (request.BasicDetailsOnly && (input.CustomerId is not null || input.CustomFields is not null))
            throw new ValidationException([new ValidationFailure(nameof(input), "Basic edits cannot include customerId or customFields.")]);
        await references.EnsureAsync(input.CustomerId, ct);
        var schema = await fields.LoadAsync(ContactsMetadata.EntityType, ct);
        if (request.BasicDetailsOnly)
            contact.UpdateBasics(request.Input.ExpectedVersion, input.FirstName, input.LastName, input.Email, input.Phone,
                input.JobTitle, input.IsActive);
        else
            contact.Update(request.Input.ExpectedVersion, input.FirstName, input.LastName, input.Email, input.Phone, input.JobTitle,
                input.CustomerId, input.IsActive, schema.PrepareWrite(input.CustomFields, contact.CustomFields));
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return ContactResponse.From(contact, schema.Read(contact.CustomFields));
    }
}
public sealed class DeleteContactHandler(ContactsDbContext db, ITenantContext tenant)
{
    public async Task<bool> Handle(DeleteContactCommand request, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var contact = await db.Contacts.FromSqlInterpolated($"SELECT * FROM contacts.contacts WHERE \"Id\" = {request.Id} AND \"TenantId\" = {tenant.RequiredTenantId} FOR UPDATE").SingleOrDefaultAsync(ct);
        if (contact is null) return false;
        contact.EnsureVersion(request.ExpectedVersion);
        db.Contacts.Remove(contact);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return true;
    }
}
public sealed class GetContactHandler(ContactsDbContext db, ICustomFieldService fields)
{
    public async Task<ContactResponse?> Handle(GetContactQuery request, CancellationToken ct)
    {
        var contact = await db.Contacts.AsNoTracking().SingleOrDefaultAsync(contact => contact.Id == request.Id, ct);
        if (contact is null) return null;
        var schema = await fields.LoadAsync(ContactsMetadata.EntityType, ct);
        return ContactResponse.From(contact, schema.Read(contact.CustomFields));
    }
}
public sealed class ListContactsHandler(ContactsDbContext db, ICustomFieldService fields)
{
    public async Task<PagedResult<ContactResponse>> Handle(ListContactsQuery request, CancellationToken ct)
    {
        var schema = await fields.LoadAsync(ContactsMetadata.EntityType, ct);
        var query = db.Contacts.AsNoTracking();
        using var filter = request.CustomField is { } key ? JsonDocument.Parse(schema.CreateScalarFilter(key, request.CustomValue!).GetRawText()) : null;
        if (filter is not null) query = query.Where(contact => EF.Functions.JsonContains(EF.Property<JsonDocument>(contact, "_customFields"), filter));
        if (!string.IsNullOrWhiteSpace(request.Search))
        {
            var search = request.Search.Trim();
            query = query.Where(contact => (contact.FirstName + " " + contact.LastName).Contains(search) || contact.Email != null && contact.Email.Contains(search));
        }
        if (request.CustomerId is { } customer) query = query.Where(contact => contact.CustomerId == customer);
        if (request.IsActive is { } active) query = query.Where(contact => contact.IsActive == active);
        var total = await query.CountAsync(ct);
        var contacts = await query.OrderBy(contact => contact.LastName).ThenBy(contact => contact.FirstName).ThenBy(contact => contact.Id)
            .Skip((request.Page - 1) * request.PageSize).Take(request.PageSize).ToArrayAsync(ct);
        return new(contacts.Select(contact => ContactResponse.From(contact, schema.Read(contact.CustomFields))).ToArray(), request.Page, request.PageSize, total);
    }
}
