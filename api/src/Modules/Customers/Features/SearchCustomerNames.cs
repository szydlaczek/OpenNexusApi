using System.Data;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using OpenNexus.Modules.Customers.Permissions;
using OpenNexus.Modules.Customers.Persistence;
using OpenNexus.Modules.Customers.PublicContracts;
using OpenNexus.Platform.Application;
using Wolverine;

namespace OpenNexus.Modules.Customers.Features;

public sealed class CustomerNameSearch(IMessageBus bus) : ICustomerNameSearch
{
    public Task<CustomerNames> FindAsync(string term, Guid? after, int take, CancellationToken ct) =>
        bus.InvokeAsync<CustomerNames>(new SearchCustomerNames(term, after, take), ct);
}

public sealed record SearchCustomerNames(string Term, Guid? After, int Take)
    : HumanPermissionRequest<CustomerNames>(CustomerPermissions.Read)
{
    public override string ToString() => nameof(SearchCustomerNames);
}

public sealed class SearchCustomerNamesValidator : AbstractValidator<SearchCustomerNames>
{
    public SearchCustomerNamesValidator()
    {
        RuleFor(q => q.Term).Must(t => t is { Length: >= 2 and <= 100 } && t == t.Trim() && !t.Contains('\0'));
        RuleFor(q => q.Take).InclusiveBetween(0, 51);
    }
}

public sealed class SearchCustomerNamesHandler(CustomersDbContext db)
{
    public async Task<CustomerNames> Handle(SearchCustomerNames request, CancellationToken ct)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(5));
        var token = deadline.Token;
        await using var snapshot = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, token);
        var matches = db.Customers.AsNoTracking().Where(row => row.Name.Contains(request.Term));
        var total = await matches.LongCountAsync(token);
        if (request.After is Guid after) matches = matches.Where(row => row.Id.CompareTo(after) > 0);
        CustomerName[] items = request.Take == 0 ? [] : await matches.OrderBy(row => row.Id)
            .Take(request.Take).Select(row => new CustomerName(row.Id, row.Name)).ToArrayAsync(token);
        await snapshot.CommitAsync(token);
        return new(total, items);
    }
}
