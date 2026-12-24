using System.Globalization;
using System.Text;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using Chatbot.Api.Configuration;
using Chatbot.Api.Contracts;
using Chatbot.Api.Security;
using Chatbot.Application.Common;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi.Models;

namespace Chatbot.Api.Extensions;

/// <summary>
/// Web-host concerns: authentication, CORS, rate limiting, model binding and API documentation.
/// Everything else is registered by the Application and Infrastructure layers.
/// </summary>
internal static class ApiServiceCollectionExtensions
{
    public static IServiceCollection AddApiLayer(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddHttpContextAccessor();
        services.AddScoped<ICurrentUserAccessor, CurrentUserAccessor>();

        services.AddOptions<CorsOptions>()
            .BindConfiguration(CorsOptions.SectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddOptions<RateLimitingOptions>()
            .BindConfiguration(RateLimitingOptions.SectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddOptions<DatabaseOptions>()
            .BindConfiguration(DatabaseOptions.SectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddControllersWithJsonDefaults();
        services.AddChatbotCors(configuration);
        services.AddChatbotAuthentication(configuration);
        services.AddChatbotRateLimiting(configuration);
        services.AddApiDocumentation();

        return services;
    }

    private static void AddControllersWithJsonDefaults(this IServiceCollection services)
    {
        services.AddControllers()
            .AddJsonOptions(options =>
            {
                // Enums travel as names. An integer would make the wire format depend on
                // declaration order, and "Dataset" is self-describing in a log where "1" is not.
                options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter());
                options.JsonSerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
            });

        // Model-binding failures are reshaped into the same error contract as everything else,
        // so the client never has to parse two different error formats.
        services.Configure<ApiBehaviorOptions>(options =>
        {
            options.InvalidModelStateResponseFactory = context =>
            {
                var errors = context.ModelState
                    .Where(entry => entry.Value?.Errors.Count > 0)
                    .ToDictionary(
                        entry => entry.Key,
                        entry => entry.Value!.Errors
                            .Select(error => string.IsNullOrWhiteSpace(error.ErrorMessage)
                                ? "The value is not valid."
                                : error.ErrorMessage)
                            .ToArray(),
                        StringComparer.Ordinal);

                var response = new ApiErrorResponse(
                    ApplicationErrorCodes.ValidationFailed,
                    "One or more fields are invalid.",
                    errors,
                    context.HttpContext.TraceIdentifier);

                return new BadRequestObjectResult(response);
            };
        });
    }

    /// <summary>
    /// Restricts the API to the configured client origins.
    /// </summary>
    /// <remarks>
    /// No wildcard, and credentials are allowed only alongside an explicit origin list - the
    /// combination of <c>AllowAnyOrigin</c> and credentials is rejected by the framework anyway,
    /// and would be wrong here regardless.
    /// </remarks>
    private static void AddChatbotCors(this IServiceCollection services, IConfiguration configuration)
    {
        var origins = configuration
            .GetSection(CorsOptions.SectionName)
            .Get<CorsOptions>()?.AllowedOrigins ?? [];

        services.AddCors(options => options.AddPolicy(
            CorsOptions.PolicyName,
            policy => policy
                .WithOrigins([.. origins])
                .WithHeaders("Authorization", "Content-Type")
                .WithMethods("GET", "POST", "PUT", "DELETE", "OPTIONS")
                .AllowCredentials()));
    }

    /// <summary>
    /// Configures bearer-token validation.
    /// </summary>
    /// <remarks>
    /// Issuer, audience, lifetime and signature are all validated - the defaults leave issuer and
    /// audience checks on but it is worth being explicit, because a token signed by this key for
    /// a different audience should still be rejected. Clock skew is reduced from the five-minute
    /// default: both ends of a single-machine deployment share a clock.
    /// </remarks>
    private static void AddChatbotAuthentication(this IServiceCollection services, IConfiguration configuration)
    {
        var signingKey = configuration["Authentication:Jwt:SigningKey"];
        if (string.IsNullOrWhiteSpace(signingKey))
        {
            throw new InvalidOperationException(
                "Authentication:Jwt:SigningKey is not configured. Set CHATBOT_JWT_SIGNING_KEY " +
                "(see .env.example) or add it to user secrets. There is no default.");
        }

        var issuer = configuration["Authentication:Jwt:Issuer"] ?? "chatbot-api";
        var audience = configuration["Authentication:Jwt:Audience"] ?? "chatbot-client";

        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddJwtBearer(options =>
            {
                // Claims keep the names the token uses. Without this, "sub" is silently rewritten
                // to a legacy URI and reading it back becomes guesswork.
                options.MapInboundClaims = false;

                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidIssuer = issuer,
                    ValidateAudience = true,
                    ValidAudience = audience,
                    ValidateIssuerSigningKey = true,
                    IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(signingKey)),
                    ValidateLifetime = true,
                    ClockSkew = TimeSpan.FromSeconds(30),
                    NameClaimType = JwtRegisteredClaimNames.Name,
                    RoleClaimType = "role",
                };

                options.Events = new JwtBearerEvents
                {
                    // The default handler writes an empty body with a WWW-Authenticate header.
                    // These two produce the same error shape as every other failure.
                    OnChallenge = async context =>
                    {
                        context.HandleResponse();

                        if (context.Response.HasStarted)
                        {
                            return;
                        }

                        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                        context.Response.ContentType = "application/json; charset=utf-8";

                        await context.Response.WriteAsJsonAsync(
                            new ApiErrorResponse(
                                ApplicationErrorCodes.Unauthenticated,
                                "You must sign in to perform this action.",
                                null,
                                context.HttpContext.TraceIdentifier),
                            context.HttpContext.RequestAborted).ConfigureAwait(false);
                    },
                    OnForbidden = async context =>
                    {
                        if (context.Response.HasStarted)
                        {
                            return;
                        }

                        context.Response.StatusCode = StatusCodes.Status403Forbidden;
                        context.Response.ContentType = "application/json; charset=utf-8";

                        await context.Response.WriteAsJsonAsync(
                            new ApiErrorResponse(
                                ApplicationErrorCodes.Forbidden,
                                "You do not have access to this resource.",
                                null,
                                context.HttpContext.TraceIdentifier),
                            context.HttpContext.RequestAborted).ConfigureAwait(false);
                    },
                };
            });

        // Every endpoint requires authentication unless it opts out with [AllowAnonymous].
        // Defaulting the other way means a new controller is public until somebody remembers
        // to protect it.
        services.AddAuthorizationBuilder()
            .SetFallbackPolicy(new AuthorizationPolicyBuilder()
                .RequireAuthenticatedUser()
                .Build());
    }

    /// <summary>
    /// Applies the three rate-limit policies.
    /// </summary>
    /// <remarks>
    /// Authentication is partitioned by client address because there is no user yet; the others
    /// are partitioned by user id, so one busy account cannot exhaust another's allowance and a
    /// shared NAT address does not throttle everybody behind it.
    /// </remarks>
    private static void AddChatbotRateLimiting(this IServiceCollection services, IConfiguration configuration)
    {
        var options = configuration
            .GetSection(RateLimitingOptions.SectionName)
            .Get<RateLimitingOptions>() ?? new RateLimitingOptions();

        services.AddRateLimiter(limiter =>
        {
            limiter.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

            limiter.OnRejected = async (context, cancellationToken) =>
            {
                if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
                {
                    context.HttpContext.Response.Headers.RetryAfter =
                        ((int)retryAfter.TotalSeconds).ToString(CultureInfo.InvariantCulture);
                }

                if (context.HttpContext.Response.HasStarted)
                {
                    return;
                }

                context.HttpContext.Response.ContentType = "application/json; charset=utf-8";

                await context.HttpContext.Response.WriteAsJsonAsync(
                    new ApiErrorResponse(
                        "RATE_LIMITED",
                        "Too many requests. Please wait a moment and try again.",
                        null,
                        context.HttpContext.TraceIdentifier),
                    cancellationToken).ConfigureAwait(false);
            };

            if (!options.Enabled)
            {
                // Every policy still has to exist, because [EnableRateLimiting] names them and
                // an unknown policy is a startup failure. They are simply unlimited.
                AddUnlimited(limiter, RateLimitingOptions.AuthenticationPolicy);
                AddUnlimited(limiter, RateLimitingOptions.ChatPolicy);
                AddUnlimited(limiter, RateLimitingOptions.UploadPolicy);
                return;
            }

            limiter.AddPolicy(
                RateLimitingOptions.AuthenticationPolicy,
                context => RateLimitPartition.GetFixedWindowLimiter(
                    ClientAddress(context),
                    _ => Window(options.AuthenticationRequestsPerMinute, options.QueueLimit)));

            limiter.AddPolicy(
                RateLimitingOptions.ChatPolicy,
                context => RateLimitPartition.GetFixedWindowLimiter(
                    UserPartition(context),
                    _ => Window(options.ChatRequestsPerMinute, options.QueueLimit)));

            limiter.AddPolicy(
                RateLimitingOptions.UploadPolicy,
                context => RateLimitPartition.GetFixedWindowLimiter(
                    UserPartition(context),
                    _ => Window(options.UploadRequestsPerMinute, options.QueueLimit)));
        });
    }

    private static void AddUnlimited(RateLimiterOptions limiter, string policyName) =>
        limiter.AddPolicy(policyName, _ => RateLimitPartition.GetNoLimiter("unlimited"));

    private static FixedWindowRateLimiterOptions Window(int permitsPerMinute, int queueLimit) => new()
    {
        PermitLimit = permitsPerMinute,
        Window = TimeSpan.FromMinutes(1),
        QueueLimit = queueLimit,
        QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
    };

    private static string UserPartition(HttpContext context) =>
        context.User.FindFirst(JwtRegisteredClaimNames.Sub)?.Value ?? ClientAddress(context);

    /// <summary>
    /// Partition key for anonymous traffic. Falls back to a shared bucket when the address is
    /// unavailable, which throttles conservatively rather than not at all.
    /// </summary>
    private static string ClientAddress(HttpContext context) =>
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown";

    private static void AddApiDocumentation(this IServiceCollection services)
    {
        services.AddEndpointsApiExplorer();
        services.AddSwaggerGen(options =>
        {
            options.SwaggerDoc("v1", new OpenApiInfo
            {
                Title = "Offline-first personal data chatbot",
                Version = "v1",
                Description =
                    "Import personal data, ask questions about it, and keep working with no internet connection.",
            });

            options.AddSecurityDefinition("bearer", new OpenApiSecurityScheme
            {
                Name = "Authorization",
                Type = SecuritySchemeType.Http,
                Scheme = "bearer",
                BearerFormat = "JWT",
                In = ParameterLocation.Header,
                Description = "Paste the access token returned by /api/auth/login.",
            });

            options.AddSecurityRequirement(new OpenApiSecurityRequirement
            {
                [new OpenApiSecurityScheme
                {
                    Reference = new OpenApiReference { Type = ReferenceType.SecurityScheme, Id = "bearer" },
                }] = [],
            });

            var documentationPath = Path.Combine(
                AppContext.BaseDirectory,
                $"{typeof(ApiServiceCollectionExtensions).Assembly.GetName().Name}.xml");

            if (File.Exists(documentationPath))
            {
                options.IncludeXmlComments(documentationPath);
            }
        });
    }
}
