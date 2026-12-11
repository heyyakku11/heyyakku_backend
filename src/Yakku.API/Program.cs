using System.Net;
using System.Security.Claims;
using System.Text;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi;
using Yakku.API.AdminSecurity;
using Yakku.API.Configuration;
using Yakku.API.Middleware;
using Yakku.API.Swagger;
using Yakku.Application;
using Yakku.Application.Audit;
using Yakku.Application.Auth;
using Yakku.Application.Common.Responses;
using Yakku.Application.Configuration;
using Yakku.Domain.Enums;
using Yakku.Infrastructure;
using Yakku.Application.Common;
using Yakku.Infrastructure.Configuration;
using Yakku.Infrastructure.Persistence;

EnvLoader.Load();

var builder = WebApplication.CreateBuilder(args);
builder.Configuration.AddFlatEnvironmentBridge();

var port = Environment.GetEnvironmentVariable("PORT");
if (!string.IsNullOrWhiteSpace(port))
{
    builder.WebHost.UseUrls($"http://0.0.0.0:{port}");
}

var jwtSecret = builder.Configuration.GetSection(JwtSettings.SectionName)["Secret"]?.Trim().Trim('"');
if (string.IsNullOrWhiteSpace(jwtSecret))
{
    throw new InvalidOperationException("Jwt:Secret is not set. Add JWT_SECRET to your .env file or environment variables.");
}

if (Encoding.UTF8.GetByteCount(jwtSecret) < 32)
{
    throw new InvalidOperationException("JWT_SECRET / Jwt:Secret must be at least 32 characters.");
}

var corsOrigins = ParseCorsOrigins(builder.Configuration.GetSection(CorsSettings.SectionName)["Origins"]);

// Admin cookie, CSRF and session settings. Anything outside Development is treated as production, and an
// insecure combination stops the app from starting.
var adminSecurity = AdminSecuritySettings.Load(
    !builder.Environment.IsDevelopment(),
    jwtSecret,
    builder.Configuration);
builder.Services.AddAdminSecurity(adminSecurity);

// Behind Render (and the Vercel proxy) the socket address is a proxy. ForwardedHeaders:ProxyHopCount is how many
// proxies append to X-Forwarded-For before the request reaches us; the client address is taken from that many
// entries from the right, so an attacker-supplied leading entry is never believed.
var proxyHops = builder.Configuration.GetValue("ForwardedHeaders:ProxyHopCount", 1);
if (proxyHops < 1)
{
    proxyHops = 1;
}

builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    options.ForwardLimit = proxyHops;

    // In development, trust localhost for X-Forwarded-For headers (useful for load testing with different IPs)
    if (builder.Environment.IsDevelopment())
    {
        options.KnownProxies.Add(System.Net.IPAddress.Parse("127.0.0.1"));
        options.KnownProxies.Add(System.Net.IPAddress.Parse("::1"));
    }
    else
    {
        options.KnownIPNetworks.Clear();
        options.KnownProxies.Clear();
    }
});

builder.Services.AddControllers()
    .ConfigureApiBehaviorOptions(options =>
    {
        options.InvalidModelStateResponseFactory = InvalidModelStateFactory.Create;
    });
builder.Services.AddExceptionHandler<FluentValidationExceptionHandler>();
builder.Services.AddExceptionHandler<AppExceptionHandler>();
builder.Services.AddExceptionHandler<GlobalExceptionHandler>();
builder.Services.AddProblemDetails();

builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = false,
            ValidateAudience = false,
            ValidateIssuerSigningKey = true,
            ValidateLifetime = true,
            ClockSkew = TimeSpan.Zero,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtSecret))
        };
        options.Events = new JwtBearerEvents
        {
            OnTokenValidated = AdminSecurityExtensions.RejectAdminBearer,
            // Browsers and mobile WebSocket clients cannot set an Authorization header, so the hub takes the
            // token from the query string. Only for hub paths; the REST API still needs the header.
            OnMessageReceived = context =>
            {
                var accessToken = context.Request.Query["access_token"];
                if (!string.IsNullOrEmpty(accessToken)
                    && context.HttpContext.Request.Path.StartsWithSegments("/hubs"))
                {
                    context.Token = accessToken;
                }

                return Task.CompletedTask;
            },
            OnChallenge = async context =>
            {
                context.HandleResponse();
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                await context.Response.WriteAsJsonAsync(
                    ApiResponse.Fail(
                        "Unauthorized.",
                        [
                            new ApiError
                            {
                                Code = ApiErrorCodes.Unauthorized,
                                Message = "Unauthorized."
                            }
                        ]));
            },
            OnForbidden = async context =>
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                await context.Response.WriteAsJsonAsync(
                    ApiResponse.Fail(
                        "Forbidden.",
                        [
                            new ApiError
                            {
                                Code = ApiErrorCodes.Forbidden,
                                Message = "Forbidden."
                            }
                        ]));
            }
        };
    });

builder.Services.AddSingleton<PollAuditInterceptor>();

// OTP route timing diagnostics (console logs only). Off unless AuthPerf:Enabled is true.
builder.Services.Configure<Yakku.Application.Diagnostics.AuthPerfOptions>(
    builder.Configuration.GetSection(Yakku.Application.Diagnostics.AuthPerfOptions.SectionName));
builder.Services.AddHostedService<Yakku.API.Diagnostics.AuthPerfRuntimeSampler>();
builder.Services.AddSingleton<AuthPerfConnectionInterceptor>();
builder.Services.AddSingleton<AuthPerfCommandInterceptor>();
builder.Services.AddSingleton<AuthPerfTransactionInterceptor>();
builder.Services.AddSingleton<AuthPerfSaveChangesInterceptor>();
builder.Services.AddDbContext<YakkuDbContext>((serviceProvider, options) =>
{
    var connectionString = serviceProvider.GetRequiredService<IConfiguration>()
        .GetSection(DatabaseOptions.SectionName)["ConnectionString"];
    if (string.IsNullOrWhiteSpace(connectionString))
    {
        throw new InvalidOperationException(
            "Database:ConnectionString is not set. Add DB_CONNECTION_STRING to your .env file or environment variables.");
    }

    options.UseNpgsql(PostgresConnection.Normalize(connectionString))
        .AddInterceptors(
            serviceProvider.GetRequiredService<PollAuditInterceptor>(),
            serviceProvider.GetRequiredService<AuthPerfConnectionInterceptor>(),
            serviceProvider.GetRequiredService<AuthPerfCommandInterceptor>(),
            serviceProvider.GetRequiredService<AuthPerfTransactionInterceptor>(),
            serviceProvider.GetRequiredService<AuthPerfSaveChangesInterceptor>());
});

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    options.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    {
        Name = "Authorization",
        Type = SecuritySchemeType.Http,
        Scheme = "bearer",
        BearerFormat = "JWT",
        In = ParameterLocation.Header,
        Description = "Access token from POST /api/v1/auth/verify-otp"
    });
    options.OperationFilter<AuthorizeCheckOperationFilter>();
});

builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.OnRejected = async (context, token) =>
    {
        context.HttpContext.Response.StatusCode = StatusCodes.Status429TooManyRequests;

        var policy = context.HttpContext.GetEndpoint()?.Metadata.GetMetadata<EnableRateLimitingAttribute>()?.PolicyName;
        await context.HttpContext.RequestServices.GetRequiredService<IAuditLogWriter>().WriteSystemAsync(
            new SystemLogEntry(
                SystemLogCategory.RateLimit,
                SystemLogSeverity.Warning,
                "RateLimiter",
                "Request rejected by the rate limiter.",
                HttpMethod: context.HttpContext.Request.Method,
                Path: context.HttpContext.Request.Path.Value,
                StatusCode: StatusCodes.Status429TooManyRequests,
                Metadata: new Dictionary<string, string?> { ["policy"] = policy }),
            CancellationToken.None);

        await context.HttpContext.Response.WriteAsJsonAsync(
            ApiResponse.Fail(
                "Too many requests.",
                [
                    new ApiError
                    {
                        Code = ApiErrorCodes.RateLimited,
                        Message = "Too many requests."
                    }
                ]),
            token);
    };
    // Global rate limiting policies
    options.AddPolicy("global-per-ip", httpContext => RateLimitPerIp(httpContext, RateLimitingSettings.GlobalPerIpRequestsPerMinute));
    options.AddPolicy("global-per-user", httpContext => RateLimitPerUser(httpContext, RateLimitingSettings.GlobalPerUserRequestsPerMinute));

    // Endpoint-specific rate limiting policies
    options.AddPolicy("otp-send", httpContext => FixedWindow(httpContext, RateLimitingSettings.OtpSendRequestsPerMinute));
    options.AddPolicy("otp-verify", httpContext => FixedWindow(httpContext, RateLimitingSettings.OtpVerifyRequestsPerMinute));
    options.AddPolicy("poll-votes", httpContext => FixedWindow(httpContext, RateLimitingSettings.PollVotesRequestsPerMinute));
    options.AddPolicy("admin-auth", httpContext => FixedWindow(httpContext, adminSecurity.LoginRateLimitPerMinute));
    options.AddPolicy("device-write", httpContext => FixedWindow(httpContext, RateLimitingSettings.DeviceWriteRequestsPerMinute));
    options.AddPolicy("device-read", httpContext => FixedWindow(httpContext, RateLimitingSettings.DeviceReadRequestsPerMinute));
    options.AddPolicy("guest-create", httpContext => FixedWindow(httpContext, RateLimitingSettings.GuestCreateRequestsPerMinute));
    options.AddPolicy("anonymous-name-regenerate", httpContext => FixedWindow(httpContext, RateLimitingSettings.AnonymousNameRegenerateRequestsPerMinute));
    options.AddPolicy("card-share-write", httpContext => FixedWindow(httpContext, RateLimitingSettings.CardShareWriteRequestsPerMinute));
    options.AddPolicy("ask-back-write", httpContext => FixedWindow(httpContext, RateLimitingSettings.AskBackWriteRequestsPerMinute));
    options.AddPolicy("ask-back-read", httpContext => FixedWindow(httpContext, RateLimitingSettings.AskBackReadRequestsPerMinute));
    options.AddPolicy("payments-write", httpContext => FixedWindow(httpContext, RateLimitingSettings.PaymentsWriteRequestsPerMinute));
    options.AddPolicy("payments-read", httpContext => FixedWindow(httpContext, RateLimitingSettings.PaymentsReadRequestsPerMinute));
});

builder.Services.AddApplication();
builder.Services.AddInfrastructure(builder.Configuration);
builder.Services.AddSignalR();
builder.Services.AddSingleton<Microsoft.AspNetCore.SignalR.IUserIdProvider, Yakku.API.AskBack.YakkuUserIdProvider>();
builder.Services.AddSingleton<Yakku.API.AskBack.AskBackPresence>();
// Registered after AddApplication, so these replace its do-nothing defaults.
builder.Services.AddSingleton<Yakku.Application.AskBack.Interfaces.IAskBackPresence>(
    sp => sp.GetRequiredService<Yakku.API.AskBack.AskBackPresence>());
builder.Services.AddSingleton<Yakku.Application.AskBack.Interfaces.IAskBackRealtime, Yakku.API.AskBack.AskBackRealtime>();
builder.Services.AddScoped<Yakku.API.Guests.GuestCookieService>();
builder.Services.AddScoped<Yakku.API.Media.MediaCallerResolver>();
builder.Services.AddScoped<Yakku.API.Devices.DeviceCallerResolver>();
builder.Services.AddScoped<Yakku.API.Auth.LiveSessionFilter>();

if (corsOrigins.Length > 0)
{
    builder.Services.AddCors(options =>
    {
        options.AddPolicy("YakkuCors", policy =>
        {
            policy.WithOrigins(corsOrigins)
                .AllowCredentials()
                .AllowAnyHeader()
                .AllowAnyMethod();
        });
    });
}

var app = builder.Build();

{
    var authPerfOptions = app.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<Yakku.Application.Diagnostics.AuthPerfOptions>>().Value;
    Yakku.Application.Diagnostics.AuthPerf.Configure(authPerfOptions, app.Services.GetRequiredService<ILoggerFactory>());
}

// First in the pipeline so the timing includes the rate limiter, auth and model binding. No-op unless enabled.
app.UseMiddleware<AuthPerfMiddleware>();
app.UseForwardedHeaders();

// Skip global rate limiting middleware in development (for performance testing)
if (!app.Environment.IsDevelopment())
{
    app.UseMiddleware<GlobalRateLimitingMiddleware>();
}

app.UseMiddleware<SecurityHeadersMiddleware>(app.Environment.IsDevelopment());
app.UseExceptionHandler();
app.UseMiddleware<RequestMonitoringMiddleware>(TimeSpan.FromMilliseconds(OperationalSettings.Monitoring.SlowRequestThresholdMs));

if (corsOrigins.Length > 0)
{
    app.UseCors("YakkuCors");
}

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
    app.UseHttpsRedirection();
}

app.UseAuthentication();
app.UseAuthorization();
app.UseMiddleware<HttpGetCacheHeadersMiddleware>();
app.UseMiddleware<AdminRequestGuardMiddleware>();
app.UseRateLimiter();

app.MapControllers();
app.MapHub<Yakku.API.AskBack.AskBackHub>("/hubs/ask-back");

// Keep the database schema at the same version as the code: apply any pending migrations before serving.
// If a migration fails the app does not start, so a deploy can never serve code against an older schema.
// Set Database:AutoMigrate=false (or DB_AUTO_MIGRATE=false) to apply migrations yourself instead.
var autoMigrate = app.Configuration.GetValue("Database:AutoMigrate", true);
if (autoMigrate)
{
    using var migrationScope = app.Services.CreateScope();
    var migrationDb = migrationScope.ServiceProvider.GetRequiredService<YakkuDbContext>();
    var migrationLog = migrationScope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("DatabaseMigration");
    var pendingMigrations = (await migrationDb.Database.GetPendingMigrationsAsync()).ToList();
    if (pendingMigrations.Count > 0)
    {
        migrationLog.LogInformation("Applying {Count} pending database migration(s): {Migrations}", pendingMigrations.Count, string.Join(", ", pendingMigrations));
        await migrationDb.Database.MigrateAsync();
        migrationLog.LogInformation("Database schema is up to date.");
    }
}

app.Run();

static RateLimitPartition<string> RateLimitPerIp(HttpContext httpContext, int permitLimit)
{
    var ipAddress = httpContext.Connection.RemoteIpAddress?.ToString() ?? "anonymous";

    return RateLimitPartition.GetFixedWindowLimiter(
        ipAddress,
        _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = permitLimit,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0
        });
}

static RateLimitPartition<string> RateLimitPerUser(HttpContext httpContext, int permitLimit)
{
    var userId = httpContext.User.FindFirstValue(ClaimTypes.NameIdentifier)
        ?? httpContext.User.FindFirstValue("sub");
    var key = string.IsNullOrWhiteSpace(userId)
        ? httpContext.Connection.RemoteIpAddress?.ToString() ?? "anonymous"
        : userId;

    return RateLimitPartition.GetFixedWindowLimiter(
        key,
        _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = permitLimit,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0
        });
}

static RateLimitPartition<string> FixedWindow(HttpContext httpContext, int permitLimit)
{
    var userId = httpContext.User.FindFirstValue(ClaimTypes.NameIdentifier)
        ?? httpContext.User.FindFirstValue("sub");
    var key = string.IsNullOrWhiteSpace(userId)
        ? httpContext.Connection.RemoteIpAddress?.ToString() ?? "anonymous"
        : userId;

    return RateLimitPartition.GetFixedWindowLimiter(
        key,
        _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = permitLimit,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0
        });
}

static string[] ParseCorsOrigins(string? raw)
{
    if (string.IsNullOrWhiteSpace(raw))
    {
        return [];
    }

    return raw
        .Trim()
        .Trim('"')
        .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(StripTrailingComment)
        .Where(origin => origin.Length > 0)
        .ToArray();
}

static string StripTrailingComment(string value)
{
    // Require a preceding space so "https://" is not treated as a comment.
    var hash = value.IndexOf(" #", StringComparison.Ordinal);
    var slashSlash = value.IndexOf(" //", StringComparison.Ordinal);
    var cutAt = -1;
    if (hash >= 0)
    {
        cutAt = hash;
    }

    if (slashSlash >= 0 && (cutAt < 0 || slashSlash < cutAt))
    {
        cutAt = slashSlash;
    }

    return (cutAt >= 0 ? value[..cutAt] : value).Trim().Trim('"');
}
