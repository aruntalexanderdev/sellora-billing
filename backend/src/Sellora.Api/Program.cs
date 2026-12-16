using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi;
using Sellora.Api.Authorization;
using Sellora.Api.ErrorHandling;
using Sellora.Api.Notifications;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Companies;
using Sellora.Infrastructure;
using Sellora.Infrastructure.Data;
using Sellora.Infrastructure.Security;
using Sellora.Infrastructure.Services;

var builder = WebApplication.CreateBuilder(args);

// PD-D2/PD-D18: QuestPDF Community licence, environment fonts off, bundled Noto fonts registered once.
Sellora.Infrastructure.Services.Printing.Pdf.PdfFonts.EnsureConfigured();

const string FrontendCorsPolicy = "Frontend";

// Add services to the container.
builder.Services.AddControllers()
    .AddJsonOptions(options => options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()));

builder.Services.AddExceptionHandler<GlobalExceptionHandler>();
// Every ProblemDetails (incl. MVC ValidationProblem 400s, which otherwise prefer Activity.Current?.Id) carries the request's
// TraceIdentifier, which CorrelationIdMiddleware sets from the client's X-Correlation-Id (Phase 11 D6).
builder.Services.AddProblemDetails(options =>
    options.CustomizeProblemDetails = ctx => ctx.ProblemDetails.Extensions["traceId"] = ctx.HttpContext.TraceIdentifier);

builder.Services.AddSwaggerGen(options =>
{
    options.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    {
        Name = "Authorization",
        Type = SecuritySchemeType.Http,
        Scheme = "Bearer",
        BearerFormat = "JWT",
        In = ParameterLocation.Header,
        Description = "Paste the access token returned by /api/v1/auth/login.",
    });
    options.AddSecurityRequirement(_ => new OpenApiSecurityRequirement
    {
        { new OpenApiSecuritySchemeReference("Bearer"), new List<string>() },
    });
});

builder.Services.AddInfrastructure(builder.Configuration);

// AI assist (D15): the Data Protection key ring (protects the stored provider API keys) lives in the database. The ring itself is encrypted outside the
// database with an Azure Key Vault key (DataProtection:KeyVaultKeyId, managed identity) or a certificate (DataProtection:CertificatePath/-Password or
// DataProtection:CertificateThumbprint). The key manager runs in its own DI scope, where CompanyContext has no company: DataProtectionKeys is not
// company-owned, so the query filter does not apply. Never delete key rows (losing the ring only means re-entering provider keys).
var dataProtection = builder.Services.AddDataProtection().SetApplicationName("Sellora").PersistKeysToDbContext<SelloraDbContext>();
var keyVaultKeyId = builder.Configuration["DataProtection:KeyVaultKeyId"];
var certificatePath = builder.Configuration["DataProtection:CertificatePath"];
var certificateThumbprint = builder.Configuration["DataProtection:CertificateThumbprint"];
var keyRingProtected = false;
if (!string.IsNullOrWhiteSpace(keyVaultKeyId))
{
    dataProtection.ProtectKeysWithAzureKeyVault(new Uri(keyVaultKeyId), new Azure.Identity.DefaultAzureCredential());
    keyRingProtected = true;
}
else if (!string.IsNullOrWhiteSpace(certificatePath))
{
    var certificate = System.Security.Cryptography.X509Certificates.X509CertificateLoader.LoadPkcs12FromFile(
        certificatePath, builder.Configuration["DataProtection:CertificatePassword"]);
    dataProtection.ProtectKeysWithCertificate(certificate);
    keyRingProtected = true;
}
else if (!string.IsNullOrWhiteSpace(certificateThumbprint))
{
    using var store = new System.Security.Cryptography.X509Certificates.X509Store(
        System.Security.Cryptography.X509Certificates.StoreName.My, System.Security.Cryptography.X509Certificates.StoreLocation.CurrentUser);
    store.Open(System.Security.Cryptography.X509Certificates.OpenFlags.ReadOnly);
    var found = store.Certificates.Find(System.Security.Cryptography.X509Certificates.X509FindType.FindByThumbprint, certificateThumbprint, validOnly: false);
    if (found.Count == 0) throw new InvalidOperationException("DataProtection:CertificateThumbprint matches no certificate in CurrentUser/My.");
    dataProtection.ProtectKeysWithCertificate(found[0]);
    keyRingProtected = true;
}
builder.Services.AddSingleton(new Sellora.Infrastructure.Ai.AiKeyRingInfo(keyRingProtected));

var jwtOptions = builder.Configuration.GetSection(JwtOptions.SectionName).Get<JwtOptions>()
    ?? throw new InvalidOperationException("Jwt configuration section is missing.");

builder.Services
    .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = jwtOptions.Issuer,
            ValidateAudience = true,
            ValidAudience = jwtOptions.Audience,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(Convert.FromBase64String(jwtOptions.SigningKey)),
            ClockSkew = TimeSpan.FromSeconds(30),
        };
        // Browsers cannot set headers on a WebSocket / SSE connection: SignalR sends the token as ?access_token=. Accepted for /hubs/* only,
        // never for REST. Request logging must not record these query strings (Microsoft.AspNetCore stays at Warning in appsettings.json).
        options.Events = new JwtBearerEvents
        {
            OnMessageReceived = context =>
            {
                var token = context.Request.Query["access_token"];
                if (!string.IsNullOrEmpty(token) && context.HttpContext.Request.Path.StartsWithSegments("/hubs"))
                {
                    context.Token = token;
                }
                return Task.CompletedTask;
            },
        };
    });

builder.Services.AddAuthorization();
builder.Services.AddSingleton<IAuthorizationPolicyProvider, PermissionPolicyProvider>();
builder.Services.AddScoped<IAuthorizationHandler, PermissionAuthorizationHandler>();
// Handlers read the database / membership context per request, so they are scoped (permission evaluation is server-side, claims are ignored).
builder.Services.AddScoped<IAuthorizationHandler, PlatformAdminHandler>();
builder.Services.AddScoped<IAuthorizationHandler, GovernanceAuthorizationHandler>();
builder.Services.AddSingleton<IAuthorizationMiddlewareResultHandler, PlatformAuthorizationResultHandler>();
builder.Services.Configure<PlatformOptions>(builder.Configuration.GetSection(PlatformOptions.SectionName));
// GitHub App client for the Database releases retry (D20); unconfigured settings simply disable the action.
builder.Services.AddHttpClient<Sellora.Domain.Releases.IGitHubActionsClient, Sellora.Infrastructure.GitHub.GitHubActionsClient>(
    client => client.Timeout = TimeSpan.FromSeconds(20));
builder.Services.AddScoped<IPlatformService, PlatformService>();

// Global search (GS-D19..D24): providers (one per type; the controller never invokes a type the caller may not view) and the 30/min per-membership limiter.
builder.Services.Configure<Sellora.Api.Search.SearchOptions>(builder.Configuration.GetSection(Sellora.Api.Search.SearchOptions.SectionName));
builder.Services.AddScoped<Sellora.Api.Search.ISearchProvider, Sellora.Api.Search.InvoiceSearchProvider>();
builder.Services.AddScoped<Sellora.Api.Search.ISearchProvider, Sellora.Api.Search.SalesReturnSearchProvider>();
builder.Services.AddScoped<Sellora.Api.Search.ISearchProvider, Sellora.Api.Search.PurchaseSearchProvider>();
builder.Services.AddScoped<Sellora.Api.Search.ISearchProvider, Sellora.Api.Search.PurchaseReturnSearchProvider>();
builder.Services.AddScoped<Sellora.Api.Search.ISearchProvider, Sellora.Api.Search.TransferSearchProvider>();
builder.Services.AddScoped<Sellora.Api.Search.ISearchProvider, Sellora.Api.Search.ShipmentSearchProvider>();
builder.Services.AddScoped<Sellora.Api.Search.ISearchProvider, Sellora.Api.Search.ConsignmentSearchProvider>();
builder.Services.AddScoped<Sellora.Api.Search.ISearchProvider, Sellora.Api.Search.ExpenseSearchProvider>();
builder.Services.AddScoped<Sellora.Api.Search.ISearchProvider, Sellora.Api.Search.CustomerSearchProvider>();
builder.Services.AddScoped<Sellora.Api.Search.ISearchProvider, Sellora.Api.Search.SupplierSearchProvider>();
builder.Services.AddScoped<Sellora.Api.Search.ISearchProvider, Sellora.Api.Search.ProductSearchProvider>();
builder.Services.AddScoped<Sellora.Api.Search.ISearchProvider, Sellora.Api.Search.CategorySearchProvider>();
builder.Services.AddRateLimiter(limiter =>
{
    limiter.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    limiter.AddPolicy(Sellora.Api.Search.SearchRateLimit.PolicyName, Sellora.Api.Search.SearchRateLimit.Partition);
    limiter.AddPolicy(Sellora.Api.Ai.AiRateLimit.PolicyName, Sellora.Api.Ai.AiRateLimit.Partition);
    limiter.AddPolicy(Sellora.Api.Authorization.ForgotPasswordRateLimit.PolicyName, Sellora.Api.Authorization.ForgotPasswordRateLimit.Partition);
    limiter.AddPolicy(Sellora.Api.Payments.WebhookRateLimit.PolicyName, Sellora.Api.Payments.WebhookRateLimit.Partition);
    limiter.OnRejected = Sellora.Api.Ai.RateLimitRejections.WriteAsync; // picks the per-policy body/code (search, ai-assist)
});
// Platform Console data reset: inert unless Platform:DataResetEnabled is true (development and delivery checks only).
builder.Services.AddScoped<IDataResetService, DataResetService>();

// CORS (Phase 2 D10): origins come from configuration (Cors:AllowedOrigins; environments override with
// Cors__AllowedOrigins__0..n). Fail closed: an empty list allows no cross-origin access. Bearer tokens travel in headers
// and the refresh token in the body, so credentials (cookies) are not allowed. Custom headers (Idempotency-Key,
// X-Branch-Id) trigger a preflight, which is cached for 10 minutes.
var corsOrigins = (builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [])
    .Select(o => o.Trim().TrimEnd('/'))
    .Where(o => o.Length > 0)
    .Distinct(StringComparer.OrdinalIgnoreCase)
    .ToArray();

builder.Services.AddCors(options =>
{
    options.AddPolicy(FrontendCorsPolicy, policy =>
    {
        if (corsOrigins.Length == 0) return;

        policy.WithOrigins(corsOrigins)
              .WithHeaders("Authorization", "Content-Type", "Idempotency-Key", "X-Branch-Id", "X-Correlation-Id", "X-Requested-With", "X-SignalR-User-Agent")
              .WithExposedHeaders("X-Correlation-Id", "Content-Disposition")
              .AllowAnyMethod()
              .SetPreflightMaxAge(TimeSpan.FromMinutes(10));
    });
});

// Notifications N2: SignalR hub (refresh signal only) + hosted dispatcher that coalesces committed-notification signals per company.
builder.Services.AddSignalR();
builder.Services.AddSingleton<INotificationBroadcaster, SignalRNotificationBroadcaster>();
builder.Services.AddHostedService(sp => new NotificationDispatchService(
    sp.GetRequiredService<NotificationSignalQueue>(),
    sp.GetRequiredService<INotificationBroadcaster>(),
    sp.GetRequiredService<ILogger<NotificationDispatchService>>(),
    sp.GetRequiredService<TimeProvider>(),
    push: sp.GetRequiredService<Sellora.Domain.Abstractions.INotificationPushDispatcher>()));
// Notifications N5: the Web Push channel (disabled without Push:* VAPID settings). A singleton owning one long-lived client (pooled, no redirects), as the dispatcher is a singleton too.
builder.Services.AddSingleton<Sellora.Domain.Abstractions.IPushSender>(sp => new Sellora.Infrastructure.Services.WebPushSender(
    Sellora.Infrastructure.Services.WebPushSender.CreateHttpClient(),
    sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<Sellora.Infrastructure.Services.PushOptions>>(),
    sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<Sellora.Infrastructure.Services.WebPushSender>>()));
// Notifications N4: hourly cleanup + 1-minute scheduled-announcement release + request poke. Every run is exception-safe, so an unreachable database at startup only logs.
builder.Services.AddHostedService<NotificationMaintenanceService>();
// Payment gateway: status checks, expiry, refund reconcile, webhook re-processing, raw-payload purge (PaymentGateway:JobEnabled). Safe on several instances.
builder.Services.AddHostedService<Sellora.Api.Payments.PaymentGatewayMaintenanceService>();

builder.Services.AddScoped<IBranchService, BranchService>();
builder.Services.AddScoped<Sellora.Domain.Printing.IPrintAccessCheck, Sellora.Api.Controllers.PrintAccessCheck>();
builder.Services.AddScoped<IStockLocationUsage, StockLocationUsageService>();
builder.Services.AddScoped<IWarehouseService, WarehouseService>();
builder.Services.AddScoped<IVehicleService, VehicleService>();

var app = builder.Build();
if (!Sellora.Infrastructure.Services.Printing.Pdf.PdfFonts.FontsRegistered)
    app.Logger.LogWarning("PDF fonts (Noto Sans / Noto Sans Malayalam) are not all embedded; PDFs fall back to the default font and Malayalam text will not render.");

if (!keyRingProtected && !app.Environment.IsDevelopment())
{
    app.Logger.LogWarning(
        "The Data Protection key ring is not protected (set DataProtection:KeyVaultKeyId or a certificate). Stored AI provider API keys are only as safe as the database; /platform/ai/status reports keyRingProtected=false.");
}

if (corsOrigins.Length == 0)
{
    app.Logger.LogWarning("Cors:AllowedOrigins is empty; cross-origin browser requests are blocked.");
}

// Configure the HTTP request pipeline.
app.UseMiddleware<CorrelationIdMiddleware>();
app.UseExceptionHandler();

if (app.Configuration.GetValue($"{PlatformOptions.SectionName}:{nameof(PlatformOptions.DataResetEnabled)}", false))
{
    // Loud on purpose: with this switch a platform administrator can erase the business data of every company of this database.
    app.Logger.LogWarning(
        "Platform:DataResetEnabled is true: the Platform Console data reset is available. Keep it off in client environments.");
}

// Startup migrations + idempotent seed data are gated by Database:ApplyMigrationsOnStartup (decision D10).
// Both the code default and the base appsettings.json are false. Local development opts in through
// appsettings.Development.json (copy of appsettings.Development.json.example sets true); a dev Azure App Service
// that should keep migrating/seeding must set Database__ApplyMigrationsOnStartup=true explicitly.
// Production must keep it false and apply a reviewed `dotnet ef migrations script --idempotent` output after
// taking a database snapshot/branch.
var applyMigrationsOnStartup = app.Configuration.GetValue("Database:ApplyMigrationsOnStartup", false);
if (applyMigrationsOnStartup)
{
    if (app.Environment.IsProduction())
    {
        // Not blocking: the dev Azure app currently runs with the Production environment name.
        app.Logger.LogWarning(
            "Applying EF Core migrations and seed on startup in Production — D10 requires reviewed scripts for production; set Database__ApplyMigrationsOnStartup=false.");
    }

    app.Logger.LogInformation("Applying EF Core migrations and seed data on startup.");
    using var scope = app.Services.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<SelloraDbContext>();
    var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher>();
    // Seed data always belongs to the default company (ADR-11).
    scope.ServiceProvider.GetRequiredService<CompanyContext>().Set(DefaultTenant.CompanyId);
    // Seeding must see every branch's documents (the "Branch" filter would otherwise make it blind): unrestricted scope.
    scope.ServiceProvider.GetRequiredService<BranchContext>().Set(null, null);
    await db.Database.MigrateAsync();
    // Database:SeedDemoData=false keeps a database that was emptied on purpose (scripts/sql/dev-reset-fresh-setup.sql) empty: the
    // demo masters (units, taxes, products, categories, suppliers, customers, expense categories) are not seeded again. System data,
    // the walk-in customer and the Main Cash account are always seeded.
    var seedDemoData = app.Configuration.GetValue("Database:SeedDemoData", true);
    if (!seedDemoData)
    {
        app.Logger.LogInformation("Database:SeedDemoData is false; demo masters are not seeded.");
    }
    await DbSeeder.SeedAsync(db, hasher, seedDemoData);
}
else
{
    app.Logger.LogInformation(
        "Database:ApplyMigrationsOnStartup is false; EF Core migrations and seed data were not applied on startup.");

    // D10 guard: with startup migration off, a deployment can run code ahead of its schema (new tables/columns missing), which
    // otherwise only shows up as failing queries. Report it loudly at startup; Database:FailOnPendingMigrations=true refuses to start.
    var failOnPending = app.Configuration.GetValue("Database:FailOnPendingMigrations", false);
    List<string> pending;
    try
    {
        using var scope = app.Services.CreateScope();
        pending = (await scope.ServiceProvider.GetRequiredService<SelloraDbContext>().Database.GetPendingMigrationsAsync()).ToList();
    }
    catch (Exception ex) when (!failOnPending)
    {
        app.Logger.LogWarning(ex, "Could not check the database for pending EF Core migrations at startup.");
        pending = [];
    }

    if (pending.Count > 0)
    {
        app.Logger.LogError(
            "Database schema is behind the application: {Count} pending EF Core migration(s): {Migrations}. Requests that use the new " +
            "tables/columns will fail until the reviewed idempotent migration script is applied (D10). /health reports 503 until then.",
            pending.Count, string.Join(", ", pending));
        if (failOnPending)
        {
            throw new InvalidOperationException(
                $"Refusing to start: {pending.Count} pending EF Core migration(s) and Database:FailOnPendingMigrations is true.");
        }
    }
    else
    {
        app.Logger.LogInformation("Database schema is up to date: no pending EF Core migrations.");
    }
}

// Global search (GS-D16): read-only presence check for pg_trgm, whether or not this process migrated. Logs an error, never blocks startup.
using (var searchCheckScope = app.Services.CreateScope())
{
    await SearchStartupCheck.VerifyPgTrgmAsync(searchCheckScope.ServiceProvider.GetRequiredService<SelloraDbContext>(), app.Logger);
}

/*
if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}
*/
var enableSwagger = app.Configuration.GetValue<bool>("Swagger:Enabled", false);

if (app.Environment.IsDevelopment() || enableSwagger)
{
    app.UseSwagger();
    app.UseSwaggerUI(options =>
    {
        options.SwaggerEndpoint("/swagger/v1/swagger.json", "Sellora API v1");
        options.RoutePrefix = "swagger";
    });
}

app.UseCors(FrontendCorsPolicy);

app.UseHttpsRedirection();

app.UseAuthentication();
app.UseMiddleware<CompanyContextMiddleware>();
app.UseAuthorization();
app.UseRateLimiter(); // global search only (policy "search", GS-D24): after authorization so the membership is known
app.UseMiddleware<NotificationMaintenancePokeMiddleware>(); // N4: non-blocking, arms the maintenance poke only

app.MapControllers();
// After UseAuthorization so CompanyContextMiddleware runs on negotiate/connect. The hub needs the company only: X-Branch-Id is optional in the
// middleware (a WebSocket cannot send it), and [AllowWithoutBranch] metadata keeps a member without a branch allocation connected (the REST fetch filters).
app.MapHub<NotificationsHub>(NotificationsHub.Route).WithMetadata(new AllowWithoutBranchAttribute(), new AllowWhilePasswordChangeRequiredAttribute());

app.MapGet("/health", async (SelloraDbContext db) =>
{
    var canConnect = await db.Database.CanConnectAsync();
    if (!canConnect) return Results.StatusCode(503);
    // A schema behind the code is unhealthy (D10 guard). Only the count is public; names are in the startup log.
    var pendingMigrations = (await db.Database.GetPendingMigrationsAsync()).Count();
    return pendingMigrations == 0
        ? Results.Ok(new { status = "healthy", database = "connected", pendingMigrations })
        : Results.Json(new { status = "unhealthy", database = "connected", reason = "pending_migrations", pendingMigrations }, statusCode: StatusCodes.Status503ServiceUnavailable);
});

app.Run();

/// <summary>Exposes the entry point to WebApplicationFactory in integration tests.</summary>
public partial class Program;
