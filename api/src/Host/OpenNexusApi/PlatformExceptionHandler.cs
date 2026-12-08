using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using FluentValidation;
using OpenNexus.Platform.Application;
using OpenNexus.Platform.Domain;

namespace OpenNexusApi;

internal sealed class PlatformExceptionHandler(IProblemDetailsService problems) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(
        HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        if (exception is ValidationException validation)
        {
            httpContext.Response.StatusCode = StatusCodes.Status400BadRequest;
            var errors = validation.Errors.GroupBy(error => error.PropertyName)
                .ToDictionary(group => group.Key, group => group.Select(error => error.ErrorMessage).Distinct().ToArray());
            return await problems.TryWriteAsync(new ProblemDetailsContext
            {
                HttpContext = httpContext,
                ProblemDetails = new HttpValidationProblemDetails(errors) { Status = StatusCodes.Status400BadRequest }
            });
        }
        if (exception is BadHttpRequestException { StatusCode: StatusCodes.Status400BadRequest })
        {
            httpContext.Response.StatusCode = StatusCodes.Status400BadRequest;
            return await problems.TryWriteAsync(new ProblemDetailsContext
            {
                HttpContext = httpContext,
                ProblemDetails = new ProblemDetails { Status = StatusCodes.Status400BadRequest, Title = "Invalid request format." }
            });
        }
        if (exception is DomainException domain)
        {
            var status = domain.Failure switch
            {
                DomainFailure.InvalidValue => StatusCodes.Status400BadRequest,
                DomainFailure.AccessDenied => StatusCodes.Status403Forbidden,
                _ => StatusCodes.Status409Conflict
            };
            httpContext.Response.StatusCode = status;
            return await problems.TryWriteAsync(new ProblemDetailsContext
            {
                HttpContext = httpContext,
                ProblemDetails = new ProblemDetails { Status = status, Title = domain.Message, Extensions = { ["code"] = domain.Code } }
            });
        }
        if (exception is AuthenticationRequiredException or RequestAccessDeniedException)
        {
            var status = exception is AuthenticationRequiredException ? StatusCodes.Status401Unauthorized : StatusCodes.Status403Forbidden;
            httpContext.Response.StatusCode = status;
            return await problems.TryWriteAsync(new ProblemDetailsContext
            {
                HttpContext = httpContext,
                ProblemDetails = new ProblemDetails { Status = status, Title = status == 401 ? "Authentication required." : "Access denied." }
            });
        }
        var conflict = exception is DbUpdateConcurrencyException || exception is DbUpdateException
            { InnerException: PostgresException { SqlState: "23505" or "23503" } };
        httpContext.Response.StatusCode = conflict ? StatusCodes.Status409Conflict : StatusCodes.Status500InternalServerError;
        return await problems.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            ProblemDetails = new ProblemDetails
            {
                Status = httpContext.Response.StatusCode,
                Title = conflict ? "The operation conflicts with the current resource state." : "An unexpected error occurred."
            }
        });
    }
}
