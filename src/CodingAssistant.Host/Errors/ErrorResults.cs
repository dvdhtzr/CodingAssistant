using CodingAssistant.Domain;

namespace CodingAssistant.Host.Errors;

/// <summary>
/// Maps failures to <c>{ "error": CODE }</c> responses. The HTTP status comes only from
/// the code's <see cref="ErrorCategory"/>, so every catalogued code has a defined status.
/// </summary>
public static class ErrorResults
{
    public const int ClientClosedRequest = 499;

    public sealed record ErrorView(string Error);

    public static int StatusFor(ErrorCategory category) => category switch
    {
        ErrorCategory.Validation => StatusCodes.Status400BadRequest,
        ErrorCategory.NotFound => StatusCodes.Status404NotFound,
        ErrorCategory.Conflict => StatusCodes.Status409Conflict,
        ErrorCategory.Unavailable => StatusCodes.Status503ServiceUnavailable,
        ErrorCategory.Provider => StatusCodes.Status502BadGateway,
        ErrorCategory.Cancelled => ClientClosedRequest,
        ErrorCategory.Internal => StatusCodes.Status500InternalServerError,
        _ => throw new ArgumentOutOfRangeException(nameof(category)),
    };

    public static IResult For(ErrorCode error) =>
        Results.Json(new ErrorView(error.Code), statusCode: StatusFor(error.Category));

    /// <summary>Applies the mapping to every endpoint in a route group.</summary>
    public static RouteGroupBuilder WithErrorMapping(this RouteGroupBuilder group)
    {
        group.AddEndpointFilter(async (context, next) =>
        {
            try
            {
                return await next(context);
            }
            catch (DomainException exception)
            {
                if (exception.InnerException is { } cause)
                {
                    Logger(context).LogWarning("{Code} in {Endpoint}, caused by {Cause}", exception.Error.Code,
                        context.HttpContext.GetEndpoint()?.DisplayName, DomainException.CauseOf(cause));
                }

                return For(exception.Error);
            }
            catch (OperationCanceledException) when (context.HttpContext.RequestAborted.IsCancellationRequested)
            {
                return For(ErrorCode.RequestCancelled);
            }
            catch (Exception exception)
            {
                Logger(context).LogError(exception, "Unhandled exception in {Endpoint}",
                    context.HttpContext.GetEndpoint()?.DisplayName);
                return For(ErrorCode.InternalError);
            }
        });
        return group;
    }

    private static ILogger Logger(EndpointFilterInvocationContext context) => context.HttpContext.RequestServices
        .GetRequiredService<ILoggerFactory>().CreateLogger("CodingAssistant.Host.Errors");
}
