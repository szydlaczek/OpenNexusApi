using OpenNexus.Modules.Sales.Domain;

namespace OpenNexus.Modules.Sales.Permissions;

public static class SalesPermissions
{
    public const string PipelinesRead = "sales.pipelines.read", PipelinesCreate = "sales.pipelines.create",
        PipelinesUpdate = "sales.pipelines.update", PipelinesDelete = "sales.pipelines.delete";
    public const string OpportunitiesRead = "sales.opportunities.read", OpportunitiesCreate = "sales.opportunities.create",
        OpportunitiesUpdate = "sales.opportunities.update", OpportunitiesDelete = "sales.opportunities.delete";
    public const string QuotesRead = "sales.quotes.read", QuotesCreate = "sales.quotes.create",
        QuotesUpdate = "sales.quotes.update", QuotesDelete = "sales.quotes.delete", QuotesConvert = "sales.quotes.convert";
    public const string OrdersRead = "sales.orders.read", OrdersCreate = "sales.orders.create",
        OrdersUpdate = "sales.orders.update", OrdersDelete = "sales.orders.delete";
    public static readonly string[] All = [PipelinesRead, PipelinesCreate, PipelinesUpdate, PipelinesDelete,
        OpportunitiesRead, OpportunitiesCreate, OpportunitiesUpdate, OpportunitiesDelete,
        QuotesRead, QuotesCreate, QuotesUpdate, QuotesDelete, QuotesConvert, OrdersRead, OrdersCreate, OrdersUpdate, OrdersDelete];
    public static string Document(DocumentKind kind, string operation) => kind switch
    {
        DocumentKind.Quote => "sales.quotes." + operation, DocumentKind.Order => "sales.orders." + operation,
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };
}
