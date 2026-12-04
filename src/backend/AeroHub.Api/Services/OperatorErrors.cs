namespace AeroHub.Api.Services;

/// <summary>
/// The managers report requests they can't carry out (unknown IDs, an import already running,
/// a decoder missing from PATH) as <see cref="InvalidOperationException"/> with a message meant
/// for the operator. This returns those as 400 problem responses carrying the message, so the
/// console can show why instead of a bare 500.
/// </summary>
public static class OperatorErrors
{
    public static IApplicationBuilder UseOperatorErrors(this IApplicationBuilder app)
    {
        return app.Use(async (context, next) =>
        {
            try
            {
                await next(context);
            }
            // ObjectDisposedException is an InvalidOperationException too, but it means a service
            // was used during shutdown (or after a race), not that the operator asked for
            // something impossible: it stays a server error, without the raw message.
            catch (InvalidOperationException exception) when (exception is not ObjectDisposedException && !context.Response.HasStarted)
            {
                context.Response.Clear();
                context.Response.StatusCode = StatusCodes.Status400BadRequest;
                await context.Response.WriteAsJsonAsync(
                    new { title = "The request could not be completed.", status = 400, detail = exception.Message },
                    options: null,
                    contentType: "application/problem+json");
            }
        });
    }
}
