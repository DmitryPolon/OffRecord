using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.FileProviders;
using OffRecord.Api;
using OffRecord.Application;
using OffRecord.Infrastructure;

var app = OffRecordHost.Build(args);
app.Run();

public static class OffRecordHost
{
    public static WebApplication Build(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);
        var url = RequireLoopback(Environment.GetEnvironmentVariable("OFFRECORD_URL"));
        builder.WebHost.UseUrls(url);
        builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);

        var home = OffRecordPaths.ResolveHome();
        Directory.CreateDirectory(home);
        var database = new SqliteOffRecordDatabase(Path.Combine(home, "offrecord.db"));
        database.Migrate();
        var imported = new BrokerCatalogImporter(database).ImportCurrent();
        if (imported > 0)
        {
            Console.WriteLine($"Imported {imported} brokers.");
        }

        var optOut = new OptOutCatalogImporter(database).ImportCurrent();
        if (optOut > 0)
        {
            Console.WriteLine($"Imported {optOut} opt-out sites.");
        }

        builder.Services.AddSingleton<IOffRecordDatabase>(database);
        builder.Services.AddSingleton<ISecretProtector>(_ => new FileSecretProtector(home));
        builder.Services.AddSingleton<IClock, SystemClock>();
        builder.Services.AddSingleton<PlaywrightSession>();
        builder.Services.AddSingleton<IRenderedPage>(serviceProvider => serviceProvider.GetRequiredService<PlaywrightSession>());
        builder.Services.AddSingleton(serviceProvider =>
        {
            var handler = new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                AutomaticDecompression = DecompressionMethods.All,
                PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            };
            var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(15) };
            client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36");
            client.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "text/html,application/xhtml+xml");
            return new HttpBrokerListingProbe(client);
        });
        builder.Services.AddSingleton<IBrokerListingProbe>(serviceProvider => new BrowserListingProbe(
            serviceProvider.GetRequiredService<IRenderedPage>(),
            serviceProvider.GetRequiredService<HttpBrokerListingProbe>()));
        builder.Services.AddSingleton<IRemovalDispatcher, RemovalDispatcher>();
        builder.Services.AddSingleton<IUnsubscribeLog, UnsubscribeLog>();
        builder.Services.AddSingleton<PeopleService>();
        builder.Services.AddSingleton<BrokerService>();
        builder.Services.AddSingleton<ReportService>();
        builder.Services.AddSingleton(serviceProvider => new RemovalService(
            serviceProvider.GetRequiredService<IOffRecordDatabase>(),
            serviceProvider.GetRequiredService<IRemovalDispatcher>(),
            serviceProvider.GetRequiredService<IUnsubscribeLog>())
        {
            Gap = TimeSpan.FromSeconds(2),
        });
        builder.Services.AddSingleton<ScheduleService>();
        builder.Services.AddSingleton<MailService>();
        builder.Services.AddSingleton<PrivacyService>();
        builder.Services.AddSingleton<DashboardService>();
        builder.Services.AddSingleton<CaseFileService>();
        builder.Services.AddHostedService<ReRunWorker>();
        builder.Services.ConfigureHttpJsonOptions(options =>
        {
            options.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
            options.SerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.Never;
        });

        var app = builder.Build();
        app.Lifetime.ApplicationStopping.Register(() =>
        {
            app.Services.GetRequiredService<PlaywrightSession>().DisposeAsync().AsTask().GetAwaiter().GetResult();
        });
        app.Use(async (context, next) =>
        {
            context.Response.Headers["X-Content-Type-Options"] = "nosniff";
            context.Response.Headers["Referrer-Policy"] = "no-referrer";
            context.Response.Headers["X-Frame-Options"] = "DENY";
            context.Response.Headers["Content-Security-Policy"] =
                "default-src 'self'; style-src 'self'; script-src 'self'; img-src 'self'; frame-ancestors 'none'; base-uri 'self'; form-action 'self'";
            await next();
        });
        app.Use(async (context, next) =>
        {
            try
            {
                await next();
            }
            catch (AppException exception)
            {
                context.Response.StatusCode = exception.Status;
                await context.Response.WriteAsJsonAsync(new { error = exception.Message });
            }
            catch (InvalidOperationException exception)
            {
                context.Response.StatusCode = 400;
                await context.Response.WriteAsJsonAsync(new { error = exception.Message });
            }
        });
        app.Use(async (context, next) =>
        {
            var changing = HttpMethods.IsPost(context.Request.Method)
                || HttpMethods.IsPut(context.Request.Method)
                || HttpMethods.IsDelete(context.Request.Method);
            if (context.Request.Path.StartsWithSegments("/api") && changing)
            {
                if (context.Request.Headers["X-OffRecord"] != "1")
                {
                    context.Response.StatusCode = 400;
                    await context.Response.WriteAsJsonAsync(new { error = "This action has to come from the OffRecord screen." });
                    return;
                }

                var origin = context.Request.Headers.Origin.ToString();
                if (origin.Length > 0)
                {
                    var allowed = $"{context.Request.Scheme}://{context.Request.Host}";
                    if (!string.Equals(origin, allowed, StringComparison.OrdinalIgnoreCase))
                    {
                        context.Response.StatusCode = 403;
                        await context.Response.WriteAsJsonAsync(new { error = "That page is not allowed to call OffRecord." });
                        return;
                    }
                }
            }

            await next();
        });

        ApiEndpoints.Map(app);
        var webRoot = FindWebRoot();
        var files = new PhysicalFileProvider(webRoot);
        app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = files });
        app.UseStaticFiles(new StaticFileOptions { FileProvider = files });
        app.MapFallback(async context =>
        {
            if (context.Request.Path.StartsWithSegments("/api"))
            {
                context.Response.StatusCode = 404;
                await context.Response.WriteAsJsonAsync(new { error = "Not found." });
                return;
            }

            context.Response.ContentType = "text/html; charset=utf-8";
            await context.Response.SendFileAsync(Path.Combine(webRoot, "index.html"));
        });
        return app;
    }

    public static string RequireLoopback(string? configured)
    {
        var url = string.IsNullOrWhiteSpace(configured) ? "http://127.0.0.1:4747" : configured.Trim();
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            || !IsLoopbackHost(uri.IdnHost))
        {
            throw new InvalidOperationException("OffRecord only listens on localhost.");
        }

        return url;
    }

    private static bool IsLoopbackHost(string host)
    {
        if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return IPAddress.TryParse(host, out var address) && IPAddress.IsLoopback(address);
    }

    public static string FindWebRoot()
    {
        var candidates = new[]
        {
            Path.Combine(AppContext.BaseDirectory, "web"),
            Path.Combine(Directory.GetCurrentDirectory(), "web"),
        };
        foreach (var candidate in candidates)
        {
            if (File.Exists(Path.Combine(candidate, "index.html")))
            {
                return candidate;
            }
        }

        throw new InvalidOperationException("The web folder is missing. Expected index.html next to the app.");
    }
}

public sealed class ReRunWorker(IServiceProvider services, ILogger<ReRunWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(15));
        do
        {
            try
            {
                var schedules = services.GetRequiredService<ScheduleService>();
                var ran = await schedules.RunDueAsync(stoppingToken);
                if (ran > 0)
                {
                    logger.LogInformation("Filed {Count} scheduled re-run report(s).", ran);
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogError("Scheduled re-run failed ({Type}).", exception.GetType().Name);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
