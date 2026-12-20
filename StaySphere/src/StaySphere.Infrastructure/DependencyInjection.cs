using Azure.Identity;
using Azure.Messaging.ServiceBus;
using Azure.Storage.Blobs;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using StaySphere.Application.Abstractions;
using StaySphere.Application.Ai;
using StaySphere.Infrastructure.Ai;
using StaySphere.Infrastructure.Health;
using StaySphere.Infrastructure.Caching;
using StaySphere.Infrastructure.Email;
using StaySphere.Infrastructure.External;
using StaySphere.Infrastructure.Identity;
using StaySphere.Infrastructure.Jobs;
using StaySphere.Infrastructure.Messaging;
using StaySphere.Infrastructure.Payments;
using StaySphere.Infrastructure.Persistence;
using StaySphere.Infrastructure.Seeding;
using StaySphere.Infrastructure.Storage;

namespace StaySphere.Infrastructure;

public static class DependencyInjection
{
    /// <summary>Wires every port to an adapter. Each Azure dependency has a local/dev alternative chosen by configuration.</summary>
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<JwtOptions>(configuration.GetSection(JwtOptions.Section));
        services.Configure<QuoteOptions>(configuration.GetSection(QuoteOptions.Section));
        services.Configure<SecretsOptions>(configuration.GetSection(SecretsOptions.Section));
        services.AddSingleton<ISecretProtector, AesGcmSecretProtector>();
        services.AddHttpClient<ICalendarFetcher, External.HttpCalendarFetcher>(External.HttpCalendarFetcher.Configure)
            .ConfigurePrimaryHttpMessageHandler(External.HttpCalendarFetcher.CreateHandler);
        services.Configure<StorageOptions>(configuration.GetSection(StorageOptions.Section));
        services.Configure<EmailOptions>(configuration.GetSection(EmailOptions.Section));
        services.Configure<FakePaymentOptions>(configuration.GetSection(FakePaymentOptions.Section));
        services.Configure<ExternalServicesOptions>(configuration.GetSection(ExternalServicesOptions.Section));
        services.Configure<MessagingOptions>(configuration.GetSection(MessagingOptions.Section));
        services.Configure<WorkerOptions>(configuration.GetSection(WorkerOptions.Section));

        // Persistence
        var connectionString = configuration.GetConnectionString("Sql")
            ?? throw new InvalidOperationException("ConnectionStrings:Sql is not configured.");
        services.AddSingleton<OutboxAndAuditInterceptor>();
        services.AddDbContext<AppDbContext>((sp, options) => options
            .UseSqlServer(connectionString, sql =>
            {
                sql.EnableRetryOnFailure(3);
                sql.UseQuerySplittingBehavior(QuerySplittingBehavior.SplitQuery);
                sql.MigrationsHistoryTable("__EFMigrationsHistory", "platform");
            })
            .AddInterceptors(sp.GetRequiredService<OutboxAndAuditInterceptor>()));
        services.AddScoped<IAppDbContext>(sp => sp.GetRequiredService<AppDbContext>());
        services.AddScoped<Application.Catalog.IListingActivityStore, Analytics.SqlListingActivityStore>();
        services.AddScoped<DevDataSeeder>();
        services.AddScoped<DemoTourSeeder>();

        // Security
        services.AddSingleton<IPasswordHasher, IdentityPasswordHasher>();
        services.AddSingleton<IJwtTokenService, JwtTokenService>();
        services.AddMemoryCache();
        services.AddScoped<SecurityStampValidator>();
        AddExternalSignIn(services, configuration);
        services.AddSingleton<IQuoteTokenService, HmacQuoteTokenService>();

        // Cache: Redis when configured, otherwise in-process (single instance dev).
        var redis = configuration.GetConnectionString("Redis");
        if (!string.IsNullOrWhiteSpace(redis))
            services.AddStackExchangeRedisCache(o => { o.Configuration = redis; o.InstanceName = "staysphere:"; });
        else
            services.AddDistributedMemoryCache();
        services.AddSingleton<ICacheService, DistributedCacheService>();

        // Storage + images
        var storage = configuration.GetSection(StorageOptions.Section).Get<StorageOptions>() ?? new StorageOptions();
        if (storage.Provider.Equals("Blob", StringComparison.OrdinalIgnoreCase))
        {
            // Azure: Managed Identity via AccountUrl (no keys). Local: Azurite connection string.
            services.AddSingleton(_ => string.IsNullOrWhiteSpace(storage.ConnectionString)
                ? new BlobServiceClient(new Uri(storage.AccountUrl ?? throw new InvalidOperationException("Storage:AccountUrl or Storage:ConnectionString is required.")), new DefaultAzureCredential())
                : new BlobServiceClient(storage.ConnectionString));
            services.AddSingleton<IFileStorageService, BlobFileStorageService>();
        }
        else
        {
            services.AddSingleton<IFileStorageService, LocalFileStorageService>();
        }

        services.AddSingleton<IImageProcessor, SkiaImageProcessor>();
        services.AddSingleton<IMalwareScanner, BasicMalwareScanner>();

        // Email
        var email = configuration.GetSection(EmailOptions.Section).Get<EmailOptions>() ?? new EmailOptions();
        if (email.Provider.Equals("Smtp", StringComparison.OrdinalIgnoreCase))
            services.AddSingleton<IEmailSender, SmtpEmailSender>();
        else
            services.AddSingleton<IEmailSender, LoggingEmailSender>();

        // Browser push (Web Push + VAPID). Redirects are never followed: only the allowlisted push service is contacted.
        services.AddSingleton<Push.VapidSigner>();
        services.AddSingleton<Push.ChannelPushQueue>();
        services.AddSingleton<Application.Engagement.IPushQueue>(sp => sp.GetRequiredService<Push.ChannelPushQueue>());
        services.AddHostedService<Push.PushDeliveryWorker>();
        services.AddHttpClient<Application.Engagement.IPushSender, Push.WebPushSender>(c => c.Timeout = TimeSpan.FromSeconds(10))
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false });

        // Payments — adapter chosen here; Stripe/Adyen adapters would register under the same port.
        services.AddHttpClient("fake-payments-webhook", c => c.Timeout = TimeSpan.FromSeconds(10));
        services.AddSingleton<IPaymentProvider, LocalFakePaymentProvider>();
        var payouts = configuration.GetSection(PayoutOptions.Section).Get<PayoutOptions>() ?? new PayoutOptions();
        if (payouts.Provider.Equals("StripeConnect", StringComparison.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(payouts.Stripe.SecretKey))
                throw new InvalidOperationException("Payouts:Provider is StripeConnect but Payouts:Stripe:SecretKey is not set.");
            services.AddHttpClient<IPayoutProvider, StripeConnectPayoutProvider>(c => StripeConnectPayoutProvider.Configure(c, payouts.Stripe));
        }
        else
        {
            services.AddSingleton<IPayoutProvider, FakePayoutProvider>();
        }

        var identity = configuration.GetSection(IdentityVerification.IdentityVerificationOptions.Section).Get<IdentityVerification.IdentityVerificationOptions>()
            ?? new IdentityVerification.IdentityVerificationOptions();
        switch (identity.Provider.ToLowerInvariant())
        {
            case "stripeidentity":
                if (string.IsNullOrWhiteSpace(identity.Stripe.SecretKey))
                    throw new InvalidOperationException("IdentityVerification:Provider is StripeIdentity but IdentityVerification:Stripe:SecretKey is not set.");
                services.AddHttpClient(nameof(IdentityVerification.StripeIdentityProvider), c => IdentityVerification.StripeIdentityProvider.Configure(c, identity.Stripe));
                services.AddTransient<IIdentityVerificationProvider>(sp => new IdentityVerification.StripeIdentityProvider(
                    sp.GetRequiredService<IHttpClientFactory>().CreateClient(nameof(IdentityVerification.StripeIdentityProvider)), identity.Stripe));
                break;
            case "simulated":
                services.AddSingleton<IIdentityVerificationProvider, IdentityVerification.SimulatedIdentityVerificationProvider>();
                break;
            default:
                services.AddSingleton<IIdentityVerificationProvider, IdentityVerification.DisabledIdentityVerificationProvider>();
                break;
        }

        AddExternalServices(services, configuration);
        AddMessaging(services, configuration);
        AddAi(services, configuration);
        AddDemoImages(services, configuration);

        services.AddHealthChecks()
            .AddSqlServer(connectionString, name: "sql", tags: ["ready"])
            .AddCheck<OutboxHealthCheck>("outbox", tags: ["ready"])
            // Not "ready": a flaky free API must not take instances out of rotation (the app falls back gracefully).
            .AddCheck<ExternalApisHealthCheck>("external-apis", failureStatus: HealthStatus.Degraded, tags: ["external"]);
        if (!string.IsNullOrWhiteSpace(redis))
            services.AddHealthChecks().AddRedis(redis, name: "redis", tags: ["ready"]);
        if (storage.Provider.Equals("Blob", StringComparison.OrdinalIgnoreCase))
            services.AddHealthChecks().AddAzureBlobStorage(name: "blob", tags: ["ready"]);

        return services;
    }

    /// <summary>
    /// "Continue with Google / Microsoft / GitHub" (each only when its client id and secret are configured) and the
    /// Cloudflare Turnstile bot check (only when its keys are). Neither HTTP client retries: an authorization code is
    /// single-use, and a Turnstile token too.
    /// </summary>
    private static void AddExternalSignIn(IServiceCollection services, IConfiguration configuration)
    {
        services.AddHttpClient(ExternalAuthOptions.HttpClientName, c => c.Timeout = TimeSpan.FromSeconds(15))
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false, PooledConnectionLifetime = TimeSpan.FromMinutes(5) });
        services.AddHttpClient(TurnstileOptions.HttpClientName, c => c.Timeout = TimeSpan.FromSeconds(5))
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false, PooledConnectionLifetime = TimeSpan.FromMinutes(5) });
        services.AddSingleton<IExternalLoginStateProtector, ExternalLoginStateProtector>();
        services.Configure<TurnstileOptions>(configuration.GetSection(TurnstileOptions.Section));
        services.AddScoped<IHumanVerification, TurnstileVerification>();

        var external = configuration.GetSection(ExternalAuthOptions.Section).Get<ExternalAuthOptions>() ?? new ExternalAuthOptions();
        if (external.Google.IsConfigured)
            services.AddSingleton<IExternalIdentityProvider>(sp => OidcIdentityProvider.Google(external.Google, sp.GetRequiredService<IHttpClientFactory>()));
        if (external.Microsoft.IsConfigured)
            services.AddSingleton<IExternalIdentityProvider>(sp => OidcIdentityProvider.Microsoft(external.Microsoft, sp.GetRequiredService<IHttpClientFactory>()));
        if (external.GitHub.IsConfigured)
            services.AddSingleton<IExternalIdentityProvider>(sp => new GitHubIdentityProvider(external.GitHub, sp.GetRequiredService<IHttpClientFactory>()));
    }

    private static void AddExternalServices(IServiceCollection services, IConfiguration configuration)
    {
        var external = configuration.GetSection(ExternalServicesOptions.Section).Get<ExternalServicesOptions>() ?? new ExternalServicesOptions();
        services.AddSingleton<ITaxRateProvider, ConfigTaxRateProvider>();
        services.AddSingleton<ExternalApiMonitor>();
        services.AddSingleton<MockCurrencyService>();
        services.AddSingleton<MockCountryService>();

        if (!external.Mode.Equals("Live", StringComparison.OrdinalIgnoreCase))
        {
            services.AddSingleton<IGeocodingService, MockGeocodingService>();
            services.AddSingleton<IWeatherService, MockWeatherService>();
            services.AddSingleton<ICurrencyService>(sp => sp.GetRequiredService<MockCurrencyService>());
            services.AddSingleton<ICountryService>(sp => sp.GetRequiredService<MockCountryService>());
            return;
        }

        // Every outbound call: timeout + retry (idempotent GETs only) + circuit breaker via the standard resilience pipeline.
        // The tracking handler sits outside the resilience pipeline, so it records each call's final outcome (after retries).
        services.AddHttpClient<IGeocodingService, NominatimGeocodingService>(c =>
        {
            c.BaseAddress = new Uri(external.NominatimBaseUrl);
            c.DefaultRequestHeaders.UserAgent.ParseAdd(external.UserAgent);
        }).AddHttpMessageHandler(sp => new ExternalApiTrackingHandler(sp.GetRequiredService<ExternalApiMonitor>(), "geocoding"))
          .AddStandardResilienceHandler();
        services.AddHttpClient<IWeatherService, OpenMeteoWeatherService>(c => c.BaseAddress = new Uri(external.OpenMeteoBaseUrl))
            .AddHttpMessageHandler(sp => new ExternalApiTrackingHandler(sp.GetRequiredService<ExternalApiMonitor>(), "weather"))
            .AddStandardResilienceHandler();
        services.AddHttpClient<ICurrencyService, FrankfurterCurrencyService>(c => c.BaseAddress = new Uri(external.FrankfurterBaseUrl))
            .AddHttpMessageHandler(sp => new ExternalApiTrackingHandler(sp.GetRequiredService<ExternalApiMonitor>(), "currency"))
            .AddStandardResilienceHandler();
        services.AddHttpClient<ICountryService, RestCountriesService>(c => c.BaseAddress = new Uri(external.RestCountriesBaseUrl))
            .AddHttpMessageHandler(sp => new ExternalApiTrackingHandler(sp.GetRequiredService<ExternalApiMonitor>(), "countries"))
            .AddStandardResilienceHandler();
    }

    private static void AddMessaging(IServiceCollection services, IConfiguration configuration)
    {
        var messaging = configuration.GetSection(MessagingOptions.Section).Get<MessagingOptions>() ?? new MessagingOptions();
        var workers = configuration.GetSection(WorkerOptions.Section).Get<WorkerOptions>() ?? new WorkerOptions();

        if (messaging.Transport.Equals("ServiceBus", StringComparison.OrdinalIgnoreCase))
        {
            services.AddSingleton(_ => string.IsNullOrWhiteSpace(messaging.ServiceBusConnectionString)
                ? new ServiceBusClient(messaging.ServiceBusNamespace ?? throw new InvalidOperationException("Messaging:ServiceBusNamespace or connection string is required."), new DefaultAzureCredential())
                : new ServiceBusClient(messaging.ServiceBusConnectionString));
            services.AddSingleton<IMessageBus, ServiceBusMessageBus>();
            services.AddHealthChecks().AddCheck<ServiceBusHealthCheck>("servicebus", tags: ["ready"]);
            if (workers.Consumers) services.AddHostedService<ServiceBusConsumer>();
        }
        else
        {
            services.AddSingleton<InMemoryMessageBus>();
            services.AddSingleton<IMessageBus>(sp => sp.GetRequiredService<InMemoryMessageBus>());
            if (workers.Consumers) services.AddHostedService<InMemoryConsumer>();
        }

        services.AddSingleton<OutboxPublisher>();
        if (workers.Outbox) services.AddHostedService(sp => sp.GetRequiredService<OutboxPublisher>());
        if (workers.Jobs) services.AddHostedService<ScheduledJobs>();
    }

    private static void AddDemoImages(IServiceCollection services, IConfiguration configuration)
    {
        var options = configuration.GetSection(Ai.DemoImageOptions.Section).Get<Ai.DemoImageOptions>() ?? new Ai.DemoImageOptions();
        static string? Blank(string? v) => string.IsNullOrWhiteSpace(v) ? null : v;
        var key = Blank(options.ApiKey) ?? Blank(configuration["AI:ApiKey"]) ?? Blank(Environment.GetEnvironmentVariable("GEMINI_API_KEY"))
            ?? Blank(Environment.GetEnvironmentVariable("GOOGLE_API_KEY"));
        if (options.Model.StartsWith("imagen", StringComparison.OrdinalIgnoreCase))
            services.TryAddSingleton<ITextToImageGenerator>(new Ai.DisabledImageGenerator(
                $"DemoImages:Model '{options.Model}' is an Imagen model, which the Gemini API key route doesn't support. Use a Gemini image model such as gemini-2.5-flash-image."));
        else if (key is null)
            services.TryAddSingleton<ITextToImageGenerator>(new Ai.DisabledImageGenerator(
                "No Gemini API key for image generation. Set GEMINI_API_KEY (or DemoImages:ApiKey); image models need a key with billing enabled."));
        else
            services.TryAddSingleton<ITextToImageGenerator>(new Ai.GeminiImageGenerator(options, key));
    }

    private static void AddAi(IServiceCollection services, IConfiguration configuration)
    {
        var options = configuration.GetSection(AiOptions.Section).Get<AiOptions>() ?? new AiOptions();
        var ai = AiProviderSettings.Resolve(options, name => configuration[name]);
        services.AddSingleton(ai);
        services.AddHostedService<AiStartupReport>();
        if (!ai.UsesAgent) return;

        // The provider's own client is keyed so tests can swap in a scripted model and still run the real pipeline.
        services.TryAddKeyedSingleton<IChatClient>(AiChatClients.ProviderKey, (_, _) => AiChatClients.Create(ai, options.TimeoutSeconds));
        services.TryAddSingleton<IChatClient>(sp => new ChatClientBuilder(sp.GetRequiredKeyedService<IChatClient>(AiChatClients.ProviderKey))
            .UseFunctionInvocation(configure: f =>
            {
                f.MaximumIterationsPerRequest = 8;          // model round trips per message
                f.MaximumConsecutiveErrorsPerRequest = 2;   // stop when the model keeps calling tools wrongly
                f.TerminateOnUnknownCalls = true;           // a call to a tool this agent wasn't given ends the run
                f.AllowConcurrentInvocation = false;        // tools share the request's DbContext
                f.IncludeDetailedErrors = false;            // exception details never reach the model
            })
            // Inside function invocation, so every model call gets its own span (token counts, latency, finish reason).
            // Message content is never recorded.
            .UseOpenTelemetry(sourceName: AgentTelemetry.SourceName, configure: o => o.EnableSensitiveData = false)
            .Build(sp));
        services.AddScoped<IAssistantEngine, AgentFrameworkAssistantEngine>();
    }
}

/// <summary>Readiness signal: a growing backlog of failed/unpublished outbox messages means messaging is unhealthy.</summary>
public sealed class OutboxHealthCheck(IServiceScopeFactory scopes) : Microsoft.Extensions.Diagnostics.HealthChecks.IHealthCheck
{
    public async Task<Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckResult> CheckHealthAsync(
        Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var cutoff = DateTimeOffset.UtcNow.AddMinutes(-5);
        var stuck = await db.OutboxMessages.CountAsync(m => m.ProcessedAt == null && (m.FailedAt != null || m.OccurredAt < cutoff), cancellationToken);
        return stuck switch
        {
            0 => Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckResult.Healthy(),
            < 100 => Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckResult.Degraded($"{stuck} outbox message(s) delayed or failed."),
            _ => Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckResult.Unhealthy($"{stuck} outbox message(s) delayed or failed."),
        };
    }
}
