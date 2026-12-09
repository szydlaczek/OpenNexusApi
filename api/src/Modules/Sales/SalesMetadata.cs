using OpenNexus.Modules.Sales.Domain;
using OpportunityAggregate = OpenNexus.Modules.Sales.Domain.Opportunity;
using OpenNexus.Modules.Sales.Permissions;
using OpenNexus.Modules.Customers.PublicContracts;
using OpenNexus.Modules.Contacts.PublicContracts;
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
         new("updatedAt", "Updated at", "DateTime", true, true)], OpportunityOperations);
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
         new("updatedAt", "Updated at", "DateTime", true, true)], DocumentOperations(kind));
    private static IReadOnlyList<EntityOperationMetadata> OpportunityOperations =>
        [.. EntityOperationDefinitions.Crud("/api/sales/opportunities", SalesPermissions.OpportunitiesRead,
                SalesPermissions.OpportunitiesCreate, SalesPermissions.OpportunitiesUpdate, SalesPermissions.OpportunitiesDelete)
            .Select(operation => operation.Key switch
            {
                "list" => operation with { ConditionalPermissions = [new("contact-filter", [ContactReferences.ReadPermission])] },
                "create" => operation with { RequiredPermissions = [SalesPermissions.OpportunitiesCreate, SalesPermissions.PipelinesRead],
                    InitialStatuses = OpportunityAggregate.EditableStatuses, ConditionalPermissions = OpportunityReferences,
                    Constraints = ["custom-fields", "references", "selected-stage"] },
                "update" => operation with { RequiredPermissions = [SalesPermissions.OpportunitiesUpdate, SalesPermissions.PipelinesRead],
                    AllowedRecordStatuses = OpportunityAggregate.EditableStatuses, ConditionalPermissions = OpportunityReferences,
                    Constraints = ["custom-fields", "references", "selected-stage"] },
                "delete" => operation with { AllowedRecordStatuses = OpportunityAggregate.EditableStatuses, Constraints = ["references"] },
                _ => operation
            }),
         new("transition", "POST", "/api/sales/opportunities/{id}/status", [SalesPermissions.OpportunitiesUpdate], "body.expectedVersion",
            AllowedRecordStatuses: OpportunityAggregate.StatusTransitions.Select(t => t.From).Distinct().ToArray(),
            Transitions: OpportunityAggregate.StatusTransitions.Select(t => new OperationTransitionMetadata(t.From, t.To)).ToArray(),
            ConditionalPermissions: [new("reopening", [SalesPermissions.PipelinesRead])], Constraints: ["selected-stage", "lost-reason"])];

    private static IReadOnlyList<ConditionalOperationPermission> OpportunityReferences =>
        [new("customer-selected", [CustomerReferences.ReadPermission]), new("contact-selected", [ContactReferences.ReadPermission])];

    private static IReadOnlyList<EntityOperationMetadata> DocumentOperations(DocumentKind kind)
    {
        var quote = kind == DocumentKind.Quote;
        var route = quote ? "/api/sales/quotes" : "/api/sales/orders";
        var editable = quote ? Quote.EditableStatuses : Order.EditableStatuses;
        var transitions = quote ? Quote.StatusTransitions : Order.StatusTransitions;
        var conditional = new ConditionalOperationPermission[] { new("opportunity-selected", [SalesPermissions.OpportunitiesRead]) };
        var operations = EntityOperationDefinitions.Crud(route, SalesPermissions.Document(kind, "read"), SalesPermissions.Document(kind, "create"),
            SalesPermissions.Document(kind, "update"), SalesPermissions.Document(kind, "delete"))
            .Select(operation => operation.Key switch
            {
                "create" => operation with { RequiredPermissions = [SalesPermissions.Document(kind, "create"), CustomerReferences.ReadPermission],
                    InitialStatuses = editable, ConditionalPermissions = conditional, Constraints = ["custom-fields", "references"] },
                "update" => operation with { RequiredPermissions = [SalesPermissions.Document(kind, "update"), CustomerReferences.ReadPermission],
                    AllowedRecordStatuses = editable, ConditionalPermissions = conditional, Constraints = ["custom-fields", "references"] },
                "delete" => operation with { AllowedRecordStatuses = editable, Constraints = quote ? ["references"] : ["conversion-history"] },
                _ => operation
            }).ToList();
        operations.Add(new("transition", "POST", route + "/{id}/status", [SalesPermissions.Document(kind, "update")], "body.expectedVersion",
            AllowedRecordStatuses: transitions.Select(t => t.From).Distinct().ToArray(),
            Transitions: transitions.Select(t => new OperationTransitionMetadata(t.From, t.To)).ToArray(),
            Constraints: quote ? ["quote-validity"] : []));
        if (quote) operations.Add(new("convert", "POST", route + "/{id}/convert",
            [SalesPermissions.QuotesConvert, SalesPermissions.QuotesRead, SalesPermissions.OrdersCreate, SalesPermissions.OrdersRead], "body.expectedVersion",
            AllowedRecordStatuses: [Quote.ConversionTransition.From, Quote.ConversionTransition.To],
            Transitions: [new(Quote.ConversionTransition.From, Quote.ConversionTransition.To)],
            ConditionalPermissions: [new("new-conversion-customer", [CustomerReferences.ReadPermission]),
                new("new-conversion-opportunity", [SalesPermissions.OpportunitiesRead])],
            Constraints: ["custom-fields", "references", "conversion-replay"]));
        return operations;
    }
}
