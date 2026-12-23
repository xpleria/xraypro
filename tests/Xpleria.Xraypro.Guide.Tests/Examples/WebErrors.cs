using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Xpleria.Xraypro.Core;

namespace Xpleria.Xraypro.Guide.Tests.Examples;

#region example
/// <summary>Turns the library's errors into answers of the web server.</summary>
public static class RadarErrors
{
    public static void Answer(WebApplication app) => app.Use(async (context, next) =>
    {
        try
        {
            await next(context);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            // Nobody is waiting.
        }
        catch (XrayproException error) when (!context.Response.HasStarted)
        {
            context.Response.StatusCode = error switch
            {
                InvalidRequestException => StatusCodes.Status400BadRequest,
                RequestTooLargeException => StatusCodes.Status413PayloadTooLarge,
                DataUnavailableException { MayRetry: true } => StatusCodes.Status503ServiceUnavailable,
                DataUnavailableException => StatusCodes.Status404NotFound,
                _ => StatusCodes.Status500InternalServerError,
            };
            await context.Response.WriteAsJsonAsync(new { message = error.Message }, context.RequestAborted);
        }
    });
}
#endregion
