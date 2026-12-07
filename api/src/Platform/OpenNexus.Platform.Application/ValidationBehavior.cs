using FluentValidation;
using Mediator;
using Microsoft.Extensions.DependencyInjection;

namespace OpenNexus.Platform.Application;

public sealed class ValidationBehavior<TMessage, TResponse>(IEnumerable<IValidator<TMessage>> validators)
    : IPipelineBehavior<TMessage, TResponse> where TMessage : IMessage
{
    public async ValueTask<TResponse> Handle(TMessage message, MessageHandlerDelegate<TMessage, TResponse> next,
        CancellationToken cancellationToken)
    {
        var errors = new List<FluentValidation.Results.ValidationFailure>();
        // Validators can share the scoped DbContext and must not run concurrently.
        foreach (var validator in validators)
        {
            var result = await validator.ValidateAsync(message, cancellationToken);
            errors.AddRange(result.Errors);
        }
        if (errors.Count != 0) throw new ValidationException(errors);
        return await next(message, cancellationToken);
    }
}

public sealed class RequestInputValidator<TRequest, TInput> : AbstractValidator<TRequest>
    where TRequest : IHasInput<TInput>
{
    public RequestInputValidator(IValidator<TInput> validator) => RuleFor(request => request.Input)
        .NotNull().SetValidator(validator).OverridePropertyName(string.Empty);
}

public class PagedRequestValidator<TRequest> : AbstractValidator<TRequest> where TRequest : IPagedRequest
{
    public PagedRequestValidator()
    {
        RuleFor(request => request.Page).InclusiveBetween(1, 1_000_000);
        RuleFor(request => request.PageSize).InclusiveBetween(1, 100);
    }
}

public static class ApplicationValidationExtensions
{
    public static IServiceCollection AddInputValidation<TRequest, TInput>(this IServiceCollection services)
        where TRequest : class, IHasInput<TInput>
    {
        services.AddScoped<IValidator<TRequest>, RequestInputValidator<TRequest, TInput>>();
        return services;
    }
}
