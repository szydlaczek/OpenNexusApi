using System.Data;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using OpenNexus.Modules.Contacts.Permissions;
using OpenNexus.Modules.Contacts.Persistence;
using OpenNexus.Modules.Contacts.PublicContracts;
using OpenNexus.Platform.Application;
using Wolverine;

namespace OpenNexus.Modules.Contacts.Features;

public sealed class ContactNameSearch(IMessageBus bus) : IContactNameSearch
{
    public Task<ContactNames> FindAsync(string term, Guid? after, int take, CancellationToken ct, bool includeTotal = true) =>
        bus.InvokeAsync<ContactNames>(new SearchContactNames(term, after, take, includeTotal), ct);
}

public sealed record SearchContactNames(string Term, Guid? After, int Take, bool IncludeTotal = true)
    : HumanPermissionRequest<ContactNames>(ContactPermissions.Read)
{
    public override string ToString() => nameof(SearchContactNames);
}

public sealed class SearchContactNamesValidator : AbstractValidator<SearchContactNames>
{
    public SearchContactNamesValidator()
    {
        RuleFor(q => q.Term).Must(t => t is { Length: >= 2 and <= 100 } && t == t.Trim() && !t.Contains('\0'));
        RuleFor(q => q.Take).InclusiveBetween(0, 51);
    }
}

public sealed class SearchContactNamesHandler(ContactsDbContext db)
{
    public async Task<ContactNames> Handle(SearchContactNames request, CancellationToken ct)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(5));
        var token = deadline.Token;
        await using var snapshot = request.IncludeTotal
            ? await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, token) : null;
        var matches = db.Contacts.AsNoTracking().Where(row => (row.FirstName + " " + row.LastName).Contains(request.Term));
        long? total = request.IncludeTotal ? await matches.LongCountAsync(token) : null;
        if (request.After is Guid after) matches = matches.Where(row => row.Id.CompareTo(after) > 0);
        ContactName[] items = request.Take == 0 ? [] : await matches.OrderBy(row => row.Id)
            .Take(request.Take).Select(row => new ContactName(row.Id, row.FirstName + " " + row.LastName)).ToArrayAsync(token);
        if (snapshot is not null) await snapshot.CommitAsync(token);
        return new(total, items);
    }
}
