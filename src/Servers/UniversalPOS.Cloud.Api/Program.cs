using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Serilog;
using UniversalPOS.Application;
using UniversalPOS.Cloud.Api.Validation;
using UniversalPOS.Contracts.Sync;
using UniversalPOS.Infrastructure.Postgres;
using UniversalPOS.Infrastructure.Postgres.Persistence;

Log.Logger = new LoggerConfiguration().WriteTo.Console().CreateBootstrapLogger();

try
{
    var builder = WebApplication.CreateBuilder(args);

    builder.Services.AddSerilog((services, lc) => lc
        .ReadFrom.Configuration(builder.Configuration)
        .ReadFrom.Services(services)
        .Enrich.FromLogContext()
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
    builder.Services.AddUniversalPosPostgres(connectionString);
    builder.Services.AddSingleton<IValidator<PushBatchRequest>, PushBatchRequestValidator>();

    builder.Services.AddProblemDetails();
    builder.Services.AddControllers();
    builder.Services.AddOpenApi();
    builder.Services.AddHealthChecks().AddDbContextCheck<CloudDbContext>("postgres");
    builder.WebHost.ConfigureKestrel(k => k.Limits.MaxRequestBodySize = 4 * 1024 * 1024);

    var app = builder.Build();

    if (app.Configuration.GetValue<bool>("Database:ApplyMigrationsOnStartup"))
    {
        await using var scope = app.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<CloudDbContext>().Database.MigrateAsync();
    }

    // Errors become ProblemDetails without stack traces; details stay in the server log.
    app.UseExceptionHandler();
    app.UseStatusCodePages();
    app.UseSerilogRequestLogging();

    if (app.Environment.IsDevelopment())
    {
        app.MapOpenApi();
    }

    // TLS is terminated by Nginx in production (docs/DEPLOYMENT.md); the Z108 talks plain HTTP to the dev PC only in Debug.
    app.MapControllers();

    await app.RunAsync();
}
catch (Exception ex) when (ex is not HostAbortedException)
{
    Log.Fatal(ex, "Cloud API terminated unexpectedly");
    throw;
}
finally
{
    await Log.CloseAndFlushAsync();
}

/// <summary>Entry point marker for WebApplicationFactory in tests.</summary>
public partial class Program;
