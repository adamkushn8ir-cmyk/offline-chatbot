using Chatbot.Api.Configuration;
using Chatbot.Api.Extensions;
using Chatbot.Api.Middleware;
using Chatbot.Application;
using Chatbot.Application.Configuration;
using Chatbot.Infrastructure;
using Microsoft.AspNetCore.Http.Features;
using Serilog;
using Serilog.Events;

// The composition root, and the only file in this project that knows Infrastructure exists.
// Everything below wires layers together; no request handling happens here.
var builder = WebApplication.CreateBuilder(args);

ConfigureLogging(builder);

builder.Services.AddApplication();
builder.Services.AddInfrastructure(builder.Configuration);
builder.Services.AddApiLayer(builder.Configuration);

ConfigureUploadLimits(builder);

var app = builder.Build();

await app.ApplyDatabaseMigrationsAsync().ConfigureAwait(false);

// Order matters. Exception handling wraps everything so that a failure anywhere below still
// produces the standard error body; CORS precedes authentication so a rejected pre-flight
// still carries the right headers; rate limiting sits after authentication because two of the
// three policies partition by user id.
app.UseChatbotExceptionHandling();
app.UseSerilogRequestLogging(options =>
{
    options.GetLevel = static (context, _, exception) =>
        exception is not null || context.Response.StatusCode >= StatusCodes.Status500InternalServerError
            ? LogEventLevel.Error
            : LogEventLevel.Debug;
});

app.UseCors(CorsOptions.PolicyName);
app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();

if (app.Environment.IsDevelopment())
{
    // Documentation is a development affordance. In production it is an inventory of the
    // attack surface, offered to anyone who asks.
    app.UseSwagger();
    app.UseSwaggerUI(options => options.SwaggerEndpoint("/swagger/v1/swagger.json", "Chatbot API v1"));
}

app.MapControllers();

await app.RunAsync().ConfigureAwait(false);

// Structured logging to the console, which is where a container's logs are read from.
//
// The properties written are request metadata only. Passwords, tokens, API keys and imported
// document content never reach a log statement anywhere in this application, and this
// configuration adds nothing that would change that.
static void ConfigureLogging(WebApplicationBuilder builder)
{
    builder.Host.UseSerilog((context, services, configuration) => configuration
        .ReadFrom.Configuration(context.Configuration)
        .ReadFrom.Services(services)
        .Enrich.FromLogContext()
        .WriteTo.Console());
}

// Applies the configured upload ceiling to the server and to multipart parsing.
//
// The limit is enforced in three places: here for the raw request body, here again for the
// multipart section, and in the upload validator which is the authority. Kestrel rejects an
// oversized body before any application code runs, which is the only way to stop a large
// upload from consuming a request thread at all.
static void ConfigureUploadLimits(WebApplicationBuilder builder)
{
    var importOptions = builder.Configuration
        .GetSection(ImportOptions.SectionName)
        .Get<ImportOptions>() ?? new ImportOptions();

    // Headroom for the multipart envelope: boundaries, headers and the name/description fields
    // all count towards the request body even though only the file counts towards the limit.
    var requestLimit = importOptions.MaxFileSizeInBytes + (1024 * 1024);

    builder.Services.Configure<FormOptions>(options =>
    {
        options.MultipartBodyLengthLimit = requestLimit;
        options.ValueLengthLimit = 64 * 1024;
        options.MultipartHeadersLengthLimit = 32 * 1024;
    });

    builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = requestLimit);
}

/// <summary>
/// Exposed so <c>WebApplicationFactory</c> can host this application in integration tests.
/// </summary>
/// <remarks>
/// Top-level statements produce an internal <c>Program</c> class; this declaration only makes
/// that name referenceable. It adds no behaviour.
/// </remarks>
public partial class Program;
