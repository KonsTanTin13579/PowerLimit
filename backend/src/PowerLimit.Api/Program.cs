using Microsoft.AspNetCore.Authentication;
using Microsoft.OpenApi;
using PowerLimit.Api.Security;
using PowerLimit.Api.Telemetry;
using PowerLimit.Api.Storage;
using Npgsql;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using PowerLimit.Api.Health;
using Serilog;

// Bootstrap-логгер нужен, чтобы видеть ошибки, случившиеся до чтения конфигурации.
Log.Logger = new LoggerConfiguration()
    .WriteTo.Console()
    .CreateBootstrapLogger();

try
{
    var builder = WebApplication.CreateBuilder(args);

    builder.Services.AddSerilog((services, config) => config
        .ReadFrom.Configuration(builder.Configuration)
        .ReadFrom.Services(services)
        .Enrich.FromLogContext());

    var deviceId = builder.Configuration["Telemetry:DeviceId"];
    var limitA = builder.Configuration.GetValue<double>("Telemetry:LimitA");
    if (string.IsNullOrWhiteSpace(deviceId) || deviceId.IndexOfAny(['/', '+', '#']) >= 0 ||
        !double.IsFinite(limitA) || limitA <= 0)
        throw new InvalidOperationException("Проверьте Telemetry:DeviceId и положительный Telemetry:LimitA");

    builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(
        builder.Configuration.GetConnectionString("Postgres") ?? throw new InvalidOperationException("Задайте ConnectionStrings:Postgres")));
    builder.Services.AddSingleton<ReadingStore>();
    builder.Services.AddSingleton(sp => new DeviceLimits(sp.GetRequiredService<NpgsqlDataSource>(), deviceId, limitA));
    builder.Services.AddSingleton(sp => new DeviceTelemetry(TimeProvider.System, deviceId, sp.GetRequiredService<ReadingStore>(), sp.GetRequiredService<DeviceLimits>()));
    builder.Services.AddHostedService<MqttReceiver>();
    builder.Services.AddControllers();
    builder.Services.AddAuthentication("Bearer")
        .AddScheme<AuthenticationSchemeOptions, OperatorAuthentication>("Bearer", _ => { });
    builder.Services.AddAuthorization();
    builder.Services.AddOpenApi(options => options.AddDocumentTransformer((document, _, _) =>
    {
        document.AddComponent("Operator", new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.Http,
            Scheme = "bearer",
            Description = "Ключ оператора для изменения лимита"
        });
        document.Paths!["/api/settings"].Operations![HttpMethod.Put].Security =
            [new OpenApiSecurityRequirement { [new OpenApiSecuritySchemeReference("Operator", document)] = [] }];
        return Task.CompletedTask;
    }));
    builder.Services.AddProblemDetails();

    var allowedOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];
    builder.Services.AddCors(options => options.AddDefaultPolicy(policy => policy
        .WithOrigins(allowedOrigins)
        .AllowAnyHeader()
        .AllowAnyMethod()));

    builder.Services.AddHealthChecks()
        .AddCheck<PostgresHealthCheck>("postgres", tags: [HealthTags.Ready], timeout: TimeSpan.FromSeconds(2))
        .AddCheck("self", () => HealthCheckResult.Healthy(), tags: [HealthTags.Live]);

    var app = builder.Build();

    app.UseExceptionHandler();
    app.UseStatusCodePages();

    app.UseSerilogRequestLogging(options =>
    {
        // Healthcheck дёргается часто (Docker, мониторинг) — не засоряем им лог.
        options.GetLevel = (http, _, ex) =>
            ex is not null || http.Response.StatusCode >= 500 ? Serilog.Events.LogEventLevel.Error
            : http.Request.Path.StartsWithSegments("/health") ? Serilog.Events.LogEventLevel.Verbose
            : Serilog.Events.LogEventLevel.Information;
    });

    if (app.Environment.IsDevelopment())
    {
        app.MapOpenApi();
        app.UseSwaggerUI(options => options.SwaggerEndpoint("/openapi/v1.json", "PowerLimit API v1"));
    }

    app.UseCors();
    app.UseAuthentication();
    app.UseAuthorization();

    app.MapHealthChecks("/health/live", new HealthCheckOptions
    {
        Predicate = check => check.Tags.Contains(HealthTags.Live),
        ResponseWriter = HealthResponseWriter.WriteAsync,
    });
    app.MapHealthChecks("/health", new HealthCheckOptions
    {
        ResponseWriter = HealthResponseWriter.WriteAsync,
    });

    app.MapControllers();

    app.Run();
}
catch (Exception ex) when (ex is not HostAbortedException)
{
    Log.Fatal(ex, "Приложение завершилось с ошибкой при запуске");
    throw;
}
finally
{
    Log.CloseAndFlush();
}
