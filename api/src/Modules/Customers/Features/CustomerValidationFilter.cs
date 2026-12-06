using FluentValidation;
using Microsoft.AspNetCore.Http;
using OpenNexus.Modules.Customers.Contracts;

namespace OpenNexus.Modules.Customers.Features;

internal sealed class CustomerValidationFilter(IValidator<CustomerInput> validator) : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var input = context.Arguments.OfType<CustomerInput>().Single();
        var result = await validator.ValidateAsync(input, context.HttpContext.RequestAborted);
        return result.IsValid ? await next(context) : Results.ValidationProblem(result.ToDictionary());
    }
}
