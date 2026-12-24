using System.Diagnostics;
using System.Text.Json;
using Chatbot.Api.Contracts;
using Chatbot.Application.Authentication;
using Chatbot.Application.Chat;
using Chatbot.Application.Common;
using Chatbot.Application.Datasets;
using Chatbot.Domain.Common;

namespace Chatbot.Api.Middleware;

/// <summary>
/// Turns every unhandled exception into the one error shape the client understands
///.
/// </summary>
/// <remarks>
/// <para>
/// The rule this enforces: the client is told <em>what</em> went wrong in terms it can act on,
/// and the server log holds <em>why</em>. Expected failures derive from
/// <see cref="ApplicationErrorException"/> and carry a message written to be read by a user, so
/// that message is returned verbatim. Anything else is reported as a generic error - its message
/// might contain a connection string, a file path, or a provider's response body.
/// </para>
/// <para>
/// No stack trace is ever serialised, in any environment. A developer looking at a failure has
/// the trace id in the response and the full detail in the log; nothing is gained by also putting
/// it on the wire, and a debug-only branch here is exactly the kind of thing that survives into
/// production by accident.
/// </para>
/// </remarks>
internal sealed class ExceptionHandlingMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ILogger<ExceptionHandlingMiddleware> _logger;

    public ExceptionHandlingMiddleware(RequestDelegate next, ILogger<ExceptionHandlingMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        try
        {
            await _next(context).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            // The caller hung up. There is nobody to send a response to, and this is routine
            // (a closed browser tab), so it is not logged as an error.
            _logger.LogDebug("The request was aborted by the client.");
        }
        catch (Exception exception)
        {
            await WriteErrorAsync(context, exception).ConfigureAwait(false);
        }
    }

    private async Task WriteErrorAsync(HttpContext context, Exception exception)
    {
        var traceId = Activity.Current?.Id ?? context.TraceIdentifier;
        var (statusCode, response) = Translate(exception, traceId);

        if (statusCode >= StatusCodes.Status500InternalServerError)
        {
            _logger.LogError(
                exception,
                "Unhandled exception for {Method} {Path}. TraceId={TraceId}",
                context.Request.Method,
                context.Request.Path,
                traceId);
        }
        else
        {
            // Expected failures are noise at error level but genuinely useful when diagnosing a
            // client problem, so they are recorded without the stack trace.
            _logger.LogInformation(
                "Request {Method} {Path} failed with {StatusCode} ({Code}). TraceId={TraceId}",
                context.Request.Method,
                context.Request.Path,
                statusCode,
                response.Code,
                traceId);
        }

        if (context.Response.HasStarted)
        {
            // The response is already on the wire; replacing it would corrupt it. This is the
            // one case where the client sees a truncated response instead of an error body.
            _logger.LogWarning("The response had already started, so the error body could not be written.");
            return;
        }

        context.Response.Clear();
        context.Response.StatusCode = statusCode;
        context.Response.ContentType = "application/json; charset=utf-8";

        await context.Response
            .WriteAsJsonAsync(response, JsonSerializerOptions.Web, context.RequestAborted)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Maps an exception onto a status code and a safe body. The default arm is the important
    /// one: an unrecognised exception reveals nothing about itself.
    /// </summary>
    private static (int StatusCode, ApiErrorResponse Response) Translate(Exception exception, string traceId) =>
        exception switch
        {
            InputValidationException validation => (
                StatusCodes.Status400BadRequest,
                new ApiErrorResponse(validation.Code, validation.Message, validation.Failures, traceId)),

            UnauthenticatedException unauthenticated => (
                StatusCodes.Status401Unauthorized,
                Simple(unauthenticated, traceId)),

            // Rejected credentials are a 401, not a 400: the request was well-formed. The message
            // is identical whether the address is unknown or the password is wrong, so the status
            // code does not become a user-enumeration oracle either.
            InvalidCredentialsException credentials => (
                StatusCodes.Status401Unauthorized,
                Simple(credentials, traceId)),

            ForbiddenException forbidden => (
                StatusCodes.Status403Forbidden,
                Simple(forbidden, traceId)),

            ResourceNotFoundException notFound => (
                StatusCodes.Status404NotFound,
                Simple(notFound, traceId)),

            ConflictException conflict => (
                StatusCodes.Status409Conflict,
                Simple(conflict, traceId)),

            // A file that is too large is its own status code; the browser and the client both
            // treat 413 differently from a generic 400.
            UploadRejectedException { Code: ApplicationErrorCodes.FileTooLarge } tooLarge => (
                StatusCodes.Status413PayloadTooLarge,
                Simple(tooLarge, traceId)),

            UploadRejectedException rejected => (
                StatusCodes.Status400BadRequest,
                Simple(rejected, traceId)),

            // Every provider failed. This is a service condition, not a client mistake, and 503
            // is what tells the client that retrying later is reasonable.
            ChatGenerationException generation => (
                StatusCodes.Status503ServiceUnavailable,
                Simple(generation, traceId)),

            DataProcessingException processing => (
                StatusCodes.Status422UnprocessableEntity,
                Simple(processing, traceId)),

            // A domain rule was broken. The message is written for the user by construction.
            DomainException domain => (
                StatusCodes.Status400BadRequest,
                new ApiErrorResponse(domain.Code, domain.Message, null, traceId)),

            ApplicationErrorException application => (
                StatusCodes.Status400BadRequest,
                Simple(application, traceId)),

            // The request body exceeded the configured limit before any handler saw it.
            BadHttpRequestException { StatusCode: StatusCodes.Status413PayloadTooLarge } => (
                StatusCodes.Status413PayloadTooLarge,
                new ApiErrorResponse(
                    ApplicationErrorCodes.FileTooLarge,
                    "The upload is larger than this server accepts.",
                    null,
                    traceId)),

            BadHttpRequestException => (
                StatusCodes.Status400BadRequest,
                new ApiErrorResponse(
                    ApplicationErrorCodes.ValidationFailed,
                    "The request could not be read.",
                    null,
                    traceId)),

            _ => (
                StatusCodes.Status500InternalServerError,
                new ApiErrorResponse(
                    ApplicationErrorCodes.Unexpected,
                    "Something went wrong. The problem has been logged.",
                    null,
                    traceId)),
        };

    private static ApiErrorResponse Simple(ApplicationErrorException exception, string traceId) =>
        new(exception.Code, exception.Message, null, traceId);
}

/// <summary>Registers <see cref="ExceptionHandlingMiddleware"/> in the pipeline.</summary>
internal static class ExceptionHandlingMiddlewareExtensions
{
    public static IApplicationBuilder UseChatbotExceptionHandling(this IApplicationBuilder app) =>
        app.UseMiddleware<ExceptionHandlingMiddleware>();
}
