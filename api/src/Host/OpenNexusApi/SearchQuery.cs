using System.Security.Cryptography;
using System.Text.Json;
using FluentValidation;
using Microsoft.AspNetCore.DataProtection;
using OpenNexus.Modules.Contacts.PublicContracts;
using OpenNexus.Modules.Customers.PublicContracts;
using OpenNexus.Platform.Application;
using OpenNexus.Platform.Core.MultiTenancy;
using OpenNexus.Platform.Core.Security;

namespace OpenNexusApi;

public sealed record SearchQuery(string Term, int Limit = 20, string? Cursor = null, bool IncludeTotal = true) : IApplicationRequest<SearchPage>
{
    public RequestAccess Access => new(RequiresActiveMembership: true, RequiresHumanIdentity: true);
    public override string ToString() => nameof(SearchQuery);
}

public sealed record SearchHit(string Kind, Guid Id, string Label);
public sealed record SearchPage(IReadOnlyList<SearchHit> Items, long? Total, string? NextCursor);

public sealed class SearchValidator : AbstractValidator<SearchQuery>
{
    public SearchValidator()
    {
        RuleFor(q => q.Term).Must(t => t?.Trim().Length is >= 2 and <= 100 && !t.Contains('\0'));
        RuleFor(q => q.Limit).InclusiveBetween(1, 50);
        RuleFor(q => q.Cursor).Must(c => c is null || c.Length is > 0 and <= 1024 && c.All(char.IsAscii))
            .WithMessage("Invalid cursor.");
    }
}

public sealed class SearchHandler(ICurrentUser user, ITenantContext tenant, IUserAccessService access,
    ICustomerNameSearch customers, IContactNameSearch contacts, IDataProtectionProvider protection, TimeProvider clock)
{
    private sealed record Position(string Kind, Guid Id, DateTimeOffset Expires);

    public async Task<SearchPage> Handle(SearchQuery query, CancellationToken ct)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(5));
        var token = deadline.Token;
        var term = query.Term.Trim();
        var tenantId = tenant.RequiredTenantId;
        var actor = ExternalIdentity.From(user.Principal) ?? throw new AuthenticationRequiredException();
        var current = await access.GetAccessAsync(user.Principal, tenantId, token);
        if (!current.IsActive) throw new RequestAccessDeniedException();

        // Bind the fixed kind order and caller context without exposing input in protection purposes.
        var binding = SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { tenantId, actor, term, query.Limit }));
        var protector = protection.CreateProtector("Search.CustomerThenContact.v1", Convert.ToHexString(binding));
        var position = query.Cursor is null ? null : Decode(protector, query.Cursor);
        var hits = new List<SearchHit>(query.Limit + 1);
        long? total = query.IncludeTotal ? 0 : null;
        if ((query.IncludeTotal || position?.Kind != "Contact") && current.Permissions.Contains(CustomerReferences.ReadPermission))
        {
            var take = position?.Kind == "Contact" ? 0 : query.Limit + 1;
            var page = await customers.FindAsync(term, position?.Id, take, token, query.IncludeTotal);
            total = page.Total;
            hits.AddRange(page.Items.Select(row => new SearchHit("Customer", row.Id, row.Label)));
        }
        if ((query.IncludeTotal || hits.Count <= query.Limit) && current.Permissions.Contains(ContactReferences.ReadPermission))
        {
            var after = position?.Kind == "Contact" ? position.Id : (Guid?)null;
            var page = await contacts.FindAsync(term, after, query.Limit + 1 - hits.Count, token, query.IncludeTotal);
            total = checked(total + page.Total);
            hits.AddRange(page.Items.Select(row => new SearchHit("Contact", row.Id, row.Label)));
        }

        token.ThrowIfCancellationRequested();
        if (hits.Count <= query.Limit) return new(hits, total, null);
        hits.RemoveAt(query.Limit);
        var last = hits[^1];
        var next = new Position(last.Kind, last.Id, clock.GetUtcNow().AddMinutes(15));
        return new(hits, total, Convert.ToBase64String(protector.Protect(JsonSerializer.SerializeToUtf8Bytes(next))));
    }

    private Position Decode(IDataProtector protector, string cursor)
    {
        try
        {
            var bytes = Convert.FromBase64String(cursor);
            if (Convert.ToBase64String(bytes) == cursor &&
                JsonSerializer.Deserialize<Position>(protector.Unprotect(bytes)) is { } pos && pos.Expires > clock.GetUtcNow())
                return pos;
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException or JsonException) { }
        throw new ValidationException([new FluentValidation.Results.ValidationFailure(nameof(SearchQuery.Cursor), "Invalid cursor.")]);
    }
}
