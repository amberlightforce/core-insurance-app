using CoreIns.Modules.Compliance.Bureau;
using CoreIns.Modules.Migration.Services.Enquiry;
using CoreIns.Host.Database;
using CoreIns.Host.Health;
using CoreIns.Host.Hosting;
using CoreIns.Modules.Billing.Services;
using CoreIns.Modules.Claims.Api;
using CoreIns.Modules.Party.Services;
using CoreIns.Modules.Work.Inbound;
using CoreIns.Platform;
using CoreIns.Platform.Errors;
using CoreIns.Platform.Http;
using CoreIns.Platform.Time;
using Hangfire;
using Serilog;

var builder = WebApplication.CreateBuilder(args);
// D-PRG-21: per-module permission/authority files and the Development sign-in users file (see ModuleSettings).
builder.Configuration.AddModuleSettings(builder.Environment);
var role = AppRoles.Parse(builder.Configuration[AppRoles.ConfigurationKey]);

// D-SLC-03: the Development-only local sign-in; the Host refuses to start if the flag is set in any other environment.
var devSignIn = DevelopmentAuthentication.Guard(builder.Configuration, builder.Environment);

// D-SL3-12: a Shiftable clock stops the Host in Production; the dev clock (advance endpoint, shared offset table reader)
// exists only in Development with Platform:Time:Mode=Shiftable.
var devClock = DevClockRegistration.Guard(builder.Configuration, builder.Environment);

builder.AddCoreInsObservability(role);
builder.Services.AddCoreInsModules(builder.Configuration);

if (role == AppRole.Migrate)
{
    builder.Services.AddSingleton<DatabaseBootstrapper>();
    builder.Services.AddSingleton<DatabaseMigrator>();

    // The migrate role resolves only the bootstrapper and the migrator; module services (which need the api/worker data
    // source and data protection) are registered but never built, so Development's build-time DI validation is skipped here.
    builder.Host.UseDefaultServiceProvider(options => options.ValidateOnBuild = false);
    await using var migrateApp = builder.Build();
    var stopping = migrateApp.Services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping;

    // Bootstrap phase (server administrator credential): roles, privileges, extensions. Then exit.
    if (builder.Configuration.GetValue<bool>(DatabaseBootstrapper.BootstrapKey))
    {
        return await migrateApp.Services.GetRequiredService<DatabaseBootstrapper>().RunAsync(stopping);
    }

    return await migrateApp.Services.GetRequiredService<DatabaseMigrator>().RunAsync(stopping);
}

var connectionString = builder.Configuration.GetRequiredCoreConnectionString();
builder.Services.AddCoreInsDataSource(connectionString);
if (devClock)
{
    builder.Services.AddDevClock(api: role == AppRole.Api);
}

builder.Services.AddCoreInsHealthChecks(role);
builder.Services.AddCoreInsJobs(connectionString, role);
builder.Services.AddCountryPacks(builder.Configuration, builder.Environment);

// BIL verification-of-payee and bank-channel stubs (D-SL2-05): never bound in Production.
builder.Services.AddBillingPaymentAdapters(builder.Environment);
// BO-WRK-11: malware scanner of inbound documents (ClamAV when configured, stub outside Production, none in Production otherwise = fail closed).
builder.Services.AddWorkMalwareScanner(builder.Configuration, builder.Environment);
// BO-CMP-08: motor bureau adapter stub outside Production; none in Production = fail closed (facts stay pending).
builder.Services.AddComplianceBureauAdapter(builder.Environment);
// BO-MIG-16: read-only legacy enquiry adapter stub outside Production; none in Production = the enquiry answers degraded (fail closed).
builder.Services.AddMigrationLegacyEnquiryAdapter(builder.Environment);
// D-SL2-05: PTY sanctions screening is a stub (Clear, marked) outside Production; in Production it fails closed.
builder.Services.AddPartyScreening(builder.Environment);
builder.Services.AddCoreInsDataProtection(builder.Configuration, builder.Environment);
builder.Services.AddCoreInsDsar();

if (role == AppRole.Worker)
{
    // Outbox dispatcher: in-process event handlers run in the worker only (D-ARC-02, INFRASTRUCTURE §1).
    builder.Services.AddOutboxDispatcher();
}

if (role == AppRole.Api)
{
    builder.Services.AddProblemDetails();
    builder.Services.AddControllers().AddModuleControllers(ModuleCatalog.ApiAssemblies);
    builder.Services.AddOpenApi();
    builder.Services.AddCoreInsSecurity(builder.Configuration, devSignIn);
    builder.Services.AddCoreInsHttpHardening(builder.Configuration, builder.Environment);
}

var app = builder.Build();

if (role == AppRole.Api)
{
    var hardening = new HttpHardeningOptions();
    app.Configuration.GetSection(HttpHardeningOptions.Section).Bind(hardening);
    app.UseCoreInsCorrelation();
    app.UseCoreInsSecurityHeaders(app.Environment, hardening);
    app.UseExceptionHandler();
    app.UseSerilogRequestLogging();

    // The built React app (web/dist, copied to wwwroot by the Dockerfile) is public; the API is not.
    app.UseDefaultFiles();
    app.UseStaticFiles();

    app.UseCors(HttpHardeningExtensions.CorsPolicy);
    app.UseAuthentication();
    app.UseRateLimiter();
    app.UseAuthorization();

    // Request context (actor, language, trace, stamp, configuration hash) and HTTP idempotency (D-API-01).
    app.UseCoreInsPlatform();

    app.MapCoreInsHealth();
    app.MapCoreInsProblemPages();
    app.MapControllers();
    if (devClock)
    {
        app.MapDevClock();
    }

    if (!app.Environment.IsProduction())
    {
        // Development-only inbound clearing notifications (D-SL4-18); the GR stub is bound only outside Production too.
        app.MapDevFsClearing();
    }

    if (devSignIn)
    {
        app.MapDevelopmentSignIn();
    }

    var openApi = app.MapOpenApi();
    if (app.Environment.IsDevelopment())
    {
        openApi.AllowAnonymous();
    }

    app.MapHangfireDashboardWithAuthorizationPolicy(AuthPolicies.Admin);

    // A request with a file extension matches no endpoint and would meet the authenticated-user fallback policy: the
    // browser's /favicon.ico is public like the rest of the static app.
    app.MapGet("/favicon.ico", () => Results.Redirect("/favicon.svg", permanent: false)).AllowAnonymous();

    app.MapFallback("/api/{**path}", () => Results.NotFound());
    app.MapFallbackToFile("index.html").AllowAnonymous();
}
else
{
    app.MapCoreInsHealth();
}

await app.RunAsync();
return 0;

/// <summary>Entry point; public so integration tests can boot the Host with <c>WebApplicationFactory</c>.</summary>
public partial class Program;
