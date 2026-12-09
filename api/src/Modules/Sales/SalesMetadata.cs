using OpenNexus.Modules.Sales.Domain;
using OpenNexus.Modules.Sales.Permissions;
using OpenNexus.Platform.Core.Metadata;

namespace OpenNexus.Modules.Sales;

public static class SalesMetadata
{
    public const string OpportunityType = "sales.opportunity", QuoteType = "sales.quote", OrderType = "sales.order";
    public static string DocumentType(DocumentKind kind) => kind == DocumentKind.Quote ? QuoteType : OrderType;
    public static EntityMetadata Opportunity => new(OpportunityType, "sales", "Opportunity", SalesPermissions.OpportunitiesRead,
        [new("id", "ID", "Guid", true, true), new("title", "Title", "Text", true, MaxLength: 200),
         new("description", "Description", "Text", MaxLength: 4000), new("pipelineId", "Pipeline", "Guid", true),
         new("stageId", "Stage", "Guid", true), new("customerId", "Customer", "Guid"),
         new("contactId", "Primary contact", "Guid"),
         new("amount", "Amount", "Decimal", true), new("currency", "Currency", "Select", true, Options: SalesRules.Currencies),
         new("probability", "Probability", "Integer", true, true),
         new("status", "Status", "Select", true, true, Options: ["Open", "Won", "Lost"]),
         new("expectedCloseOn", "Expected close", "Date"), new("closedAt", "Closed at", "DateTime", ReadOnly: true),
         new("lostReason", "Lost reason", "Text", ReadOnly: true, MaxLength: 1000),
         new("version", "Version", "Integer", true, true), new("createdAt", "Created at", "DateTime", true, true),
         new("updatedAt", "Updated at", "DateTime", true, true)]);
    public static EntityMetadata Document(DocumentKind kind) => new(DocumentType(kind), "sales", kind.ToString(),
        SalesPermissions.Document(kind, "read"),
        [new("id", "ID", "Guid", true, true), new("kind", "Kind", "Text", true, true),
         new("number", "Number", "Text", true, true), new("title", "Title", "Text", true, MaxLength: 200),
         new("customerId", "Customer", "Guid", true), new("opportunityId", "Opportunity", "Guid"),
         new("currency", "Currency", "Select", true, Options: SalesRules.Currencies), new("lines", "Lines", "Json", true),
         new("netTotal", "Net total", "Decimal", true, true), new("taxTotal", "Tax total", "Decimal", true, true),
         new("grossTotal", "Gross total", "Decimal", true, true), new("status", "Status", "Select", true, true,
             Options: kind == DocumentKind.Quote ? ["Draft","Sent","Accepted","Rejected","Expired","Converted"] : ["Draft","Confirmed","Completed","Cancelled"]),
         new("validUntil", "Valid until", "Date", ReadOnly: kind == DocumentKind.Order),
         new("sourceQuoteId", "Source quote", "Guid", ReadOnly: true), new("convertedOrderId", "Converted order", "Guid", ReadOnly: true),
         new("statusReason", "Status reason", "Text", ReadOnly: true, MaxLength: 1000),
         new("statusChangedAt", "Status changed at", "DateTime", ReadOnly: true),
         new("version", "Version", "Integer", true, true), new("createdAt", "Created at", "DateTime", true, true),
         new("updatedAt", "Updated at", "DateTime", true, true)]);
}
