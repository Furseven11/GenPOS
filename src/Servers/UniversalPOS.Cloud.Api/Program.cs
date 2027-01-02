using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Serilog;
using UniversalPOS.Application;
using UniversalPOS.Cloud.Api;
using UniversalPOS.Cloud.Api.Auth;
using UniversalPOS.Infrastructure;
using UniversalPOS.Cloud.Api.StoreOrders;
using UniversalPOS.Cloud.Api.Validation;
using UniversalPOS.Contracts.Sync;
using UniversalPOS.Infrastructure.Postgres;
using UniversalPOS.Infrastructure.Postgres.Persistence;
using UniversalPOS.Web;

Log.Logger = new LoggerConfiguration().WriteTo.Console().CreateBootstrapLogger();

if (AdminCli.TryRunOffline(args, Console.Out))
{
    return 0;
}

var isAdmin = AdminCli.IsAdminCommand(args);

try
{
    // Admin verbs are positional, so they are not passed on as configuration.
    var builder = WebApplication.CreateBuilder(isAdmin ? [] : args);

    builder.Services.AddSerilog((services, lc) => lc
        .ReadFrom.Configuration(builder.Configuration)
        .ReadFrom.Services(services)
        .Enrich.FromLogContext()
        .WriteToFiles(builder.Configuration, "api")
        .WriteTo.Console());

    // Connection string comes from user-secrets (dev) or the ConnectionStrings__Cloud environment variable. Never from the repo.
    var connectionString = builder.Configuration.GetConnectionString("Cloud");
    if (string.IsNullOrWhiteSpace(connectionString))
    {
        throw new InvalidOperationException(
            "ConnectionStrings:Cloud is not set. Use 'dotnet user-secrets set ConnectionStrings:Cloud \"...\"' " +
            "or the ConnectionStrings__Cloud environment variable.");
    }

    builder.Services.AddUniversalPosServerApplication();
    if (isAdmin)
    {
        builder.Services.AddUniversalPosPortalData(connectionString); // the commands are written to the same audit log
        builder.Services.AddUniversalPosProviderData(connectionString); // db migrate makes its tables too
    }
    else
    {
        builder.Services.AddUniversalPosPostgres(connectionString);
    }

    builder.Services.AddUniversalPosSecurity();
    builder.Services.AddSingleton<IValidator<PushBatchRequest>, PushBatchRequestValidator>();
    builder.Services.AddDeviceAuthentication(builder.Configuration);
    builder.Services.AddSingleton<UniversalPOS.Cloud.Api.Sync.InboxWake>();
    if (!isAdmin && builder.Configuration.GetValue("Sync:ProcessInbox", true))
    {
        builder.Services.AddHostedService<UniversalPOS.Cloud.Api.Sync.InboxProcessingService>();
    }

    if (!isAdmin)
    {
        builder.Services.AddSingleton(sp => new UniversalPOS.Infrastructure.Postgres.Portal.PortalChangeListener(connectionString,
            sp.GetRequiredService<UniversalPOS.Application.Sync.StoreChangeSignal>(),
            sp.GetRequiredService<ILogger<UniversalPOS.Infrastructure.Postgres.Portal.PortalChangeListener>>()));
        builder.Services.AddHostedService<UniversalPOS.Cloud.Api.Sync.PortalChangeService>();
        builder.Services.AddHostedService<UniversalPOS.Cloud.Api.Sync.PictureClearing>();
    }

    builder.Services.AddSingleton<UniversalPOS.Cloud.Api.SelfOrdering.PhoneRelay>();
    var ordering = builder.Configuration.GetSection(OrderingOptions.Section).Get<OrderingOptions>() ?? new OrderingOptions();
    builder.Services.AddSingleton(ordering);
    builder.Services.AddSingleton<StoreOrderRelay>();
    builder.Services.AddSingleton<StoreOrderLimits>();
    builder.Services.AddSingleton<StoreOrderBook>();
    builder.Services.AddHttpClient<IOrderHumanCheck, OrderHumanCheck>(c => c.Timeout = TimeSpan.FromSeconds(8));
    builder.Services.AddTrustedProxyHeaders(builder.Configuration);
    builder.Services.AddProblemDetails();
    builder.Services.AddControllers();
    builder.Services.AddOpenApi();
    builder.Services.AddHealthChecks().AddDbContextCheck<CloudDbContext>("postgres");
    builder.WebHost.ConfigureKestrel(k => k.Limits.MaxRequestBodySize = UniversalPOS.Cloud.Api.Controllers.SyncController.MaxBodyBytes);

    var app = builder.Build();

    if (isAdmin)
    {
        return await AdminCli.RunAsync(app.Services, args, Console.Out);
    }

    if (app.Configuration.GetValue<bool>("Database:ApplyMigrationsOnStartup"))
    {
        await using var scope = app.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<CloudDbContext>().Database.MigrateAsync();
    }

    // Errors become ProblemDetails without stack traces; details stay in the server log.
    app.UseForwardedHeaders();
    app.UseOrderHosts(ordering);
    app.UseExceptionHandler();
    app.UseStatusCodePages();
    app.UseSerilogRequestLogging(o => o.GetMessageTemplateProperties = (http, path, elapsed, status) =>
    [
        new Serilog.Events.LogEventProperty("RequestMethod", new Serilog.Events.ScalarValue(http.Request.Method)),
        new Serilog.Events.LogEventProperty("RequestPath", new Serilog.Events.ScalarValue(OrderHosts.Masked(path))),
        new Serilog.Events.LogEventProperty("StatusCode", new Serilog.Events.ScalarValue(status)),
        new Serilog.Events.LogEventProperty("Elapsed", new Serilog.Events.ScalarValue(elapsed)),
    ]);
    app.UseServerErrorLog("cloud", user => DeviceClaims.Read(user)?.TenantId);
    app.UseAuthentication();
    app.UseRateLimiter();
    app.UseAuthorization();

    if (app.Environment.IsDevelopment())
    {
        app.MapOpenApi();
    }

    // TLS is terminated by the reverse proxy in production (Caddy on the owner's server, docs/SPRINT-10.md §3); Debug
    // builds talk plain HTTP to the LAN address only.
    app.MapControllers();

    await app.RunAsync();
    return 0;
}
catch (Exception ex) when (ex is not HostAbortedException)
{
    Log.Fatal(ex, "Cloud API terminated unexpectedly");
    return 1;
}
finally
{
    await Log.CloseAndFlushAsync();
}

/// <summary>Entry point marker for WebApplicationFactory in tests.</summary>
public partial class Program;
