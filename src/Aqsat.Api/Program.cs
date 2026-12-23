using System.Globalization;
using System.Net;
using System.Reflection;
using System.Text;
using Aqsat.Api.Hangfire;
using Aqsat.Api.Hubs;
using Aqsat.Api.Middleware;
using Aqsat.Application.Auth;
using Aqsat.Domain.Enums;
using Aqsat.Infrastructure;
using Aqsat.Infrastructure.Auth;
using Aqsat.Infrastructure.Jobs;
using Aqsat.Infrastructure.Monitoring;
using Aqsat.Infrastructure.Persistence;
using Aqsat.Infrastructure.Security;
using Hangfire;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.Net.Http.Headers;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using Serilog;
using System.Threading.RateLimiting;

const string ViteDevCorsPolicy = "ViteDev";

// dotnet test hosts the app in-process via WebApplicationFactory, which never sets a distinct
// environment name for it — the entry assembly is the only reliable signal. Hangfire's recurring
// jobs iterate every agency and write to the DB on a real timer, which would otherwise run
// against the same database the test fixtures write to.
var isTestHost = Assembly.GetEntryAssembly()?.GetName().Name == "testhost";

// Several test collections host this app at the same time in one process; a shared rolling log file
// would have them fighting over the same handle (and the same log), so test hosts log to the
// console only.
var bootstrapLogger = new LoggerConfiguration()
    .MinimumLevel.Information()
    .Enrich.FromLogContext()
    .WriteTo.Console();
if (!isTestHost)
{
    bootstrapLogger = bootstrapLogger.WriteTo.File(
        "logs/aqsat-api-.log", rollingInterval: RollingInterval.Day, retainedFileCountLimit: 30);
}

// A reloadable bootstrap logger can be frozen exactly once per process (UseSerilog does that while
// building a host), which breaks the moment three collections build three hosts side by side under
// dotnet test — the second one throws "The logger is already frozen". Test hosts therefore use a
// plain logger; the app keeps the reloadable one.
Log.Logger = isTestHost
    ? bootstrapLogger.CreateLogger()
    : bootstrapLogger.CreateBootstrapLogger();

try
{
    // CLAUDE.md's UI rule ("Latin digits in inputs and API payloads") only holds if the process
    // itself parses/formats that way. On a Persian-locale host — this app's actual deployment
    // target — the OS default culture uses the Persian calendar, so an unqualified DateOnly/decimal
    // ToString or [FromQuery] bind silently produces or expects Jalali digits instead of ISO/Latin
    // ones. Forcing invariant culture process-wide is what makes every query-string date filter
    // (e.g. /api/reports/pnl?from=&to=) behave the same regardless of the server's OS locale.
    CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
    CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.InvariantCulture;

    var builder = WebApplication.CreateBuilder(args);

    if (isTestHost)
    {
        // The connection string is NOT read here. Each test collection's host supplies its own
        // database through configuration (tests/Aqsat.UnitTests/Testing/TestApiFactory.cs), which a
        // WebApplicationFactory can only apply while the host is being built — i.e. after these
        // lines. Program therefore never has (and never needs) a test connection at startup, and
        // there is deliberately no default connection string with credentials baked into source.
        //
        // Deterministic TEST-ONLY credentials for the throwaway test host. They sign tokens and
        // hash fields inside this process alone and are never valid in any deployed environment —
        // which is why they can live in source, unlike real keys.
        builder.Configuration["Jwt:Key"] =
            "test-host-signing-key-never-valid-outside-dotnet-test-0123456789abcdef";
        builder.Configuration["Encryption:NationalIdKey"] = "AAECAwQFBgcICQoLDA0ODxAREhMUFRYXGBkaGxwdHh8=";
    }

    builder.Host.UseSerilog((context, services, configuration) =>
    {
        configuration
            .ReadFrom.Configuration(context.Configuration)
            .ReadFrom.Services(services)
            .Enrich.FromLogContext()
            .WriteTo.Console();

        if (!isTestHost)
        {
            configuration.WriteTo.File(
                "logs/aqsat-api-.log", rollingInterval: RollingInterval.Day, retainedFileCountLimit: 30);
        }
    });

    builder.Services.AddControllers()
        .ConfigureApiBehaviorOptions(options =>
        {
            // Framework default validation responses are English ("The Mobile field is required.")
            // — this keeps every user-facing 400 Persian (CLAUDE.md UI conventions).
            options.InvalidModelStateResponseFactory = PersianValidationResponses.InvalidModelStateResponse;
        });
    builder.Services.AddEndpointsApiExplorer();
    builder.Services.AddSwaggerGen();

    builder.Services.AddExceptionHandler<GlobalExceptionHandler>();
    builder.Services.AddProblemDetails();

    // MonsterASP's outbound link is slow (~190 KB/s measured): the 620 KB SPA bundle took >3 s
    // uncompressed, which made every asset request look like a multi-second response. Brotli/gzip
    // cuts the JS/CSS/JSON payload by roughly 70-80% and is applied before static files and
    // controllers, so both the SPA shell and API JSON benefit.
    builder.Services.AddResponseCompression(options =>
    {
        options.EnableForHttps = true;
        options.Providers.Add<BrotliCompressionProvider>();
        options.Providers.Add<GzipCompressionProvider>();
        options.MimeTypes = ResponseCompressionDefaults.MimeTypes.Concat(
        [
            "application/json", "application/javascript", "text/javascript", "text/css",
            "image/svg+xml", "font/woff2", "application/wasm", "text/plain",
        ]);
    });

    builder.Services.AddInfrastructure(builder.Configuration, enableHangfireServer: !isTestHost);

    var jwtSection = builder.Configuration.GetSection("Jwt");

    // Fail fast on a weak signing key rather than silently running with one — an HS256 key under
    // 48 bytes is brute-forceable, and nothing else in the pipeline checks key strength. The dev
    // appsettings key comfortably exceeds this; only a misconfigured production env var trips it.
    if (!isTestHost && Encoding.UTF8.GetByteCount(jwtSection["Key"] ?? string.Empty) < 48)
    {
        throw new InvalidOperationException(
            "Jwt:Key must be at least 48 bytes of entropy (generate one with: openssl rand -base64 48).");
    }

    builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
        .AddJwtBearer(options =>
        {
            // Keep the "sub" claim as-is — ScopeResolutionMiddleware reads it directly;
            // the default inbound claim map would otherwise rewrite it to a legacy URI claim type.
            options.MapInboundClaims = false;
            options.TokenValidationParameters = new TokenValidationParameters
            {
                ValidateIssuer = true,
                ValidIssuer = jwtSection["Issuer"],
                ValidateAudience = true,
                ValidAudience = jwtSection["Audience"],
                ValidateIssuerSigningKey = true,
                IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtSection["Key"]!)),
                ValidateLifetime = true,
                ClockSkew = TimeSpan.FromSeconds(30),
            };
            options.Events = new JwtBearerEvents
            {
                // Browser WebSocket/SSE transports can't set a custom Authorization header, so the
                // SignalR JS client sends the token as a query string param instead — accept it only
                // on the hub path, never for ordinary API requests.
                OnMessageReceived = context =>
                {
                    var accessToken = context.Request.Query["access_token"];
                    if (!string.IsNullOrEmpty(accessToken) && context.HttpContext.Request.Path.StartsWithSegments("/hubs"))
                    {
                        context.Token = accessToken;
                    }

                    return Task.CompletedTask;
                },
            };
        });

    builder.Services.AddSignalR(options => options.EnableDetailedErrors = builder.Environment.IsDevelopment());
    builder.Services.AddSingleton<IUserIdProvider, SubClaimUserIdProvider>();

    builder.Services.AddAuthorization(options =>
    {
        // An action that forgets [Authorize] must not be reachable anonymously; public endpoints opt out with [AllowAnonymous].
        options.FallbackPolicy = new Microsoft.AspNetCore.Authorization.AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build();

        // One policy per Phase-1 permission (docs/PHASE-1-SPEC.md §2) — ScopeResolutionMiddleware
        // attaches a "permission" claim per permission the caller's resolved role grants.
        foreach (var permission in Permissions.All)
        {
            options.AddPolicy(permission, policy => policy.RequireClaim("permission", permission));
        }

        options.AddPolicy(Permissions.PolicyReadOrSettingsWrite, policy =>
            policy.RequireClaim("permission", Permissions.PolicyRead, Permissions.SettingsWrite));
        options.AddPolicy(Permissions.ReferenceDataRead, policy =>
            policy.RequireClaim("permission",
                Permissions.PolicyRead, Permissions.PolicyWrite, Permissions.PaymentWrite,
                Permissions.FinanceRead, Permissions.SettingsWrite));
    });

    // A /health that only proves the process is listening is a false green: the app is useless
    // without its database, and the docker/compose healthcheck (and any uptime monitor) should
    // stop routing traffic to a replica that lost SQL Server. The probe opens a real connection
    // and runs SELECT 1 — deliberately not EntityFrameworkCore's AddDbContextCheck, which would
    // add a package dependency for the same one-liner.
    builder.Services.AddHealthChecks()
        .AddCheck<Aqsat.Api.DatabaseHealthCheck>("database", tags: ["ready"]);

    // docs/TASKS.md Task 19 — hardening. Global per-IP window protects the whole API from a runaway
    // client or scraper; "login" is far tighter since it's the one unauthenticated, password-
    // checking endpoint and the obvious brute-force target. Effectively unlimited under the test
    // host — WebApplicationFactory tests call /api/auth/login dozens of times from the same
    // in-memory "IP" across one process, which a real per-IP window would throttle into failures.
    // Browser E2E runs from one IP and trips the per-IP windows; only Development may opt out.
    var unlimitedRate = isTestHost
        || (builder.Environment.IsDevelopment() && builder.Configuration.GetValue<bool>("RateLimiting:Unlimited"));
    builder.Services.AddRateLimiter(options =>
    {
        options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

        options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(httpContext =>
            RateLimitPartition.GetFixedWindowLimiter(
                httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = unlimitedRate ? int.MaxValue : 300,
                    Window = TimeSpan.FromMinutes(1),
                }));

        options.AddPolicy("login", httpContext => RateLimitPartition.GetFixedWindowLimiter(
            httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = unlimitedRate ? int.MaxValue : 10,
                Window = TimeSpan.FromMinutes(1),
            }));

        // The public portal (api/portal/{token}) is anonymous — its only unauthenticated attack
        // surface is token guessing, so per-IP limits keep a guesser to a crawl without touching
        // real customers. Test host is unlimited like "login": tests probe tokens deliberately.
        options.AddPolicy("portal", httpContext => RateLimitPartition.GetFixedWindowLimiter(
            httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = unlimitedRate ? int.MaxValue : 20,
                Window = TimeSpan.FromMinutes(1),
            }));

        // بله's own servers call this from a small, stable set of IPs with normal update traffic —
        // generous relative to "portal" (token-guessing is not the threat here; Bale already owns
        // the token it posts back). Still bounded so a misbehaving webhook retry loop cannot hammer
        // the endpoint unboundedly.
        options.AddPolicy("bale", httpContext => RateLimitPartition.GetFixedWindowLimiter(
            httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = unlimitedRate ? int.MaxValue : 120,
                Window = TimeSpan.FromMinutes(1),
            }));

        // The owner bootstrap is the single most privileged unauthenticated write in the system.
        // A successful call is only ever needed ONCE per install, so an hourly budget tighter
        // than "login" costs nothing legitimate while making brute-forcing the shared secret
        // from one address hopeless.
        options.AddPolicy("bootstrap", httpContext => RateLimitPartition.GetFixedWindowLimiter(
            httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = unlimitedRate ? int.MaxValue : 5,
                Window = TimeSpan.FromHours(1),
            }));

        // Every 429 lands on the platform owner's security dashboard — rate-limit abuse is an attack
        // signal (token guessing, scraping, brute force upstream of the login counter), not noise.
        // Resolved from the rejected request's own scope; a failure to record is logged inside the
        // writer and never turns into a 500 on top of the 429. The 429 itself must not become an
        // amplification vector: a flood of blocked requests would otherwise write one SecurityEvent
        // row each (a DB write per rejected request), so at most one event per (policy, IP) is
        // recorded per minute — the dashboard counts occurrences, it doesn't need every single one.
        options.OnRejected = async (context, cancellationToken) =>
        {
            var policy = context.HttpContext.GetEndpoint()?.Metadata
                .GetMetadata<EnableRateLimitingAttribute>()?.PolicyName ?? "global";
            var rejectionKey = $"{policy}|{context.HttpContext.Connection.RemoteIpAddress}";
            if (Aqsat.Api.SecurityEventThrottle.ShouldRecord(rejectionKey))
            {
                await context.HttpContext.RequestServices.GetRequiredService<SecurityEventWriter>()
                    .WriteAsync(
                        SecurityEventType.RateLimitRejection,
                        SecuritySeverity.Warning,
                        $"درخواست‌های بیش از حد مجاز (سقف policy «{policy}») از این نشانی رد شد: {context.HttpContext.Request.Path}",
                        cancellationToken: cancellationToken);
            }
            await context.HttpContext.Response.WriteAsJsonAsync(new ProblemDetails
            {
                Status = StatusCodes.Status429TooManyRequests,
                Title = "تعداد درخواست‌های شما بیش از حد مجاز است. لطفاً کمی بعد دوباره تلاش کنید.",
            }, cancellationToken);
        };
    });

    builder.Services.AddCors(options =>
    {
        options.AddPolicy(ViteDevCorsPolicy, policy => policy
            .WithOrigins("http://localhost:5173")
            .AllowAnyHeader()
            .AllowAnyMethod()
            .AllowCredentials());
    });

    var app = builder.Build();

    // In Production a Mock-gateway charge is now REFUSED, not merely logged: PaymentGatewaySafetyGuard
    // throws before any money, row, or redirect exists (see GatewayPaymentCoordinator.ChargeAsync).
    // The rest of the product — issuance, scheduling, cash/bank/cheque receipts, reports — keeps
    // working, so a deployment without a configured PSP is safe rather than merely noisy.
    if (app.Environment.IsProduction())
    {
        Log.Warning(
            "پرداخت آنلاین با درگاه شبیه‌سازی‌شده (Mock) در محیط Production غیرفعال است. " +
            "برای فعال‌سازی، در پنل نمایندگی یک درگاه واقعی (زرین‌پال یا گویاپی) و شناسهٔ پذیرنده را تنظیم کنید. " +
            "ثبت بیمه‌نامه، زمان‌بندی اقساط و دریافت‌های نقدی/چکی/واریز بانکی بدون تغییر کار می‌کنند.");
    }

    // Must run before anything that reads RemoteIpAddress (rate limiting partitions, audit IP
    // attribution). Only proxies in KnownProxies are trusted; the default is loopback only, so a
    // directly-exposed deployment cannot spoof X-Forwarded-For to rotate rate-limit buckets. When
    // a reverse proxy runs elsewhere (a compose sidecar, an off-host LB), add its IP(s) under
    // "Deployment:KnownProxies" — e.g. ["172.18.0.5"].
    var forwardedHeadersOptions = new ForwardedHeadersOptions
    {
        ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto,
    };
    foreach (var knownProxy in app.Configuration.GetSection("Deployment:KnownProxies").GetChildren())
    {
        if (IPAddress.TryParse(knownProxy.Value, out var proxyIp))
        {
            forwardedHeadersOptions.KnownProxies.Add(proxyIp);
        }
    }
    // CIDR networks, the form a containerised reverse proxy actually has: its address is assigned by
    // Docker and can change on every recreate, so pinning a single KnownProxies IP silently stops
    // matching after a redeploy. A network keeps trusting exactly the private Docker range and
    // nothing else — still no trust in anything the client can spoof from the internet.
    foreach (var knownNetwork in app.Configuration.GetSection("Deployment:KnownNetworks").GetChildren())
    {
        if (knownNetwork.Value is { Length: > 0 } cidr
            && Microsoft.AspNetCore.HttpOverrides.IPNetwork.TryParse(cidr, out var network))
        {
            forwardedHeadersOptions.KnownNetworks.Add(network);
        }
        else
        {
            Log.Warning("Deployment:KnownNetworks entry '{Value}' is not a valid CIDR block — ignored.", knownNetwork.Value);
        }
    }
    app.UseForwardedHeaders(forwardedHeadersOptions);

    // First in the pipeline after forwarded headers so it wraps everything — even a 500 out of the
    // exception handler or a 429 out of the rate limiter still lands in the APM numbers with its
    // real status code. Static files are included deliberately: transparent beats flattering.
    app.UseMiddleware<RequestMetricsMiddleware>();

    app.UseExceptionHandler();

    if (app.Environment.IsDevelopment())
    {
        app.UseSwagger();
        app.UseSwaggerUI();
    }

    app.UseHttpsRedirection();
    app.UseResponseCompression();

    // docs/TASKS.md Task 20 — the production image builds the Vite frontend into this API's
    // wwwroot (see src/Aqsat.Api/Dockerfile), so one container serves both. In local dev wwwroot
    // doesn't exist (Vite's own dev server on :5173 serves the frontend instead) — both calls are
    // no-ops against a missing folder, never an error.
    app.UseDefaultFiles();
    // Vite's /assets/* filenames include a content hash, so they can be cached forever; without
    // this header every navigation re-downloaded the bundle. Other files keep the default
    // ETag/Last-Modified revalidation so a new deploy is picked up at once.
    app.UseStaticFiles(new StaticFileOptions
    {
        OnPrepareResponse = ctx =>
        {
            if (ctx.Context.Request.Path.StartsWithSegments("/assets", StringComparison.OrdinalIgnoreCase))
            {
                ctx.Context.Response.Headers[HeaderNames.CacheControl] = "public,max-age=31536000,immutable";
            }
        },
    });

    // CORS exists for the Vite dev server (localhost:5173) calling this API cross-origin. The
    // production topology serves the built SPA from this same origin's wwwroot, where no CORS
    // headers are needed — so the permissive dev policy is never applied outside Development.
    // Leaving it on in production would just be an extra (harmless-looking) Allow-Origin header
    // begging to be widened by mistake someday.
    if (app.Environment.IsDevelopment())
    {
        app.UseCors(ViteDevCorsPolicy);
    }

    app.UseRateLimiter();

    app.UseAuthentication();
    // Registered BEFORE the 403-producing middlewares on purpose: registration order is the
    // pipeline's nesting order, so "after" them would sit INSIDE them and never see their
    // short-circuited 403 responses. Out here it observes every /api 403 — policy denials from
    // UseAuthorization, scope rejections, maintenance mode — as they unwind.
    app.UseMiddleware<PermissionDeniedMiddleware>();
    app.UseMiddleware<ScopeResolutionMiddleware>();
    app.UseAuthorization();
    // After authorization (needs the resolved "permission" claims) so Platform.Owner's own bypass
    // check has something to read.
    app.UseMiddleware<MaintenanceModeMiddleware>();

    app.MapControllers();
    app.MapHub<PresenceHub>("/hubs/presence");
    app.MapHub<PlatformHub>("/hubs/platform");

    if (!isTestHost)
    {
        // docs/TASKS.md Task 20 — migration-on-startup with a lock. A rolling deploy can start two
        // replicas against the same database briefly overlapping; EF Core's own migration history
        // table prevents double-applying, but the SAFEST way to avoid two containers racing DDL
        // against each other is never letting them attempt it concurrently in the first place.
        // sp_getapplock is SQL Server's own advisory lock — cheap, connection-scoped, released
        // automatically if the process dies mid-migration instead of leaving a stale lock behind.
        // Off by default only if an operator explicitly disables it (e.g. applying migrations out of
        // band before a blue/green cutover).
        // Same "log and keep starting" reasoning as the Hangfire registration below — a DB that
        // isn't reachable yet must not take the whole process down with it.
        if (app.Configuration.GetValue("Deployment:ApplyMigrationsOnStartup", true))
        {
            try
            {
                using var migrationScope = app.Services.CreateScope();
                var migrationContext = migrationScope.ServiceProvider.GetRequiredService<AppDbContext>();
                var connection = migrationContext.Database.GetDbConnection();
                await connection.OpenAsync();
                await using (var acquire = connection.CreateCommand())
                {
                    acquire.CommandText = "EXEC sp_getapplock @Resource = 'AqsatMigration', @LockMode = 'Exclusive', @LockOwner = 'Session', @LockTimeout = 60000;";
                    await acquire.ExecuteNonQueryAsync();
                }

                try
                {
                    await migrationContext.Database.MigrateAsync();

                    // Global reference data (no AgencyId) that every policy-issuance flow depends
                    // on — idempotent get-or-create, so running it on every startup is safe and is
                    // the only thing that actually seeds it outside of dev/test fixtures. Without
                    // this, a freshly deployed production database has zero InsuranceLine rows and
                    // "ثبت بیمه‌نامه" renders with nothing selectable.
                    await Aqsat.Infrastructure.Seed.InsuranceLineSeeder.EnsureSeededAsync(migrationContext);
                    // طبقهبندی مشاغل — global reference data for مسئولیت/حوادث/آتشسوزی issuance,
                    // same idempotent startup-seed pattern as InsuranceLineSeeder above.
                    await Aqsat.Infrastructure.Seed.OccupationSeeder.EnsureSeededAsync(migrationContext);
                    // The seeded "بازاریاب" system role — what an agency's manager assigns when giving
                    // a marketer panel access (MarketersController's panel-access endpoints). Idempotent
                    // get-or-create, so it lands here alongside the other startup seeding.
                    await Aqsat.Infrastructure.Seed.MarketerRoleSeeder.EnsureSeededAsync(migrationContext);
                    // Default alert rules for the owner's monitoring dashboard — same idempotent
                    // startup-seed pattern; a database the owner already customized is left alone.
                    await Aqsat.Infrastructure.Seed.AlertRuleSeeder.EnsureSeededAsync(migrationContext);
                    // One-time, idempotent: decrypts the legacy NationalIdEncrypted columns into the new
                    // plaintext NationalId columns and drops the legacy columns once empty (owner
                    // decision 2026-08-28 — CLAUDE.md rule 12 rewritten). SQL cannot decrypt AES-GCM,
                    // so the conversion runs here in the application, before the API starts serving.
                    // It shares the exclusive app-lock above, so concurrent instances cannot
                    // double-convert or drop the column out from under each other.
                    try
                    {
                        var encryptor = migrationScope.ServiceProvider
                            .GetRequiredService<Aqsat.Application.Common.IFieldEncryptor>();
                        var backfillLogger = migrationScope.ServiceProvider
                            .GetRequiredService<Microsoft.Extensions.Logging.ILogger<Aqsat.Infrastructure.Jobs.NationalIdPlaintextBackfillJob>>();
                        await new Aqsat.Infrastructure.Jobs.NationalIdPlaintextBackfillJob(migrationContext, encryptor, backfillLogger)
                            .RunAsync();
                    }
                    catch (Exception ex)
                    {
                        Log.Error(ex, "Failed to decrypt the legacy NationalIdEncrypted columns at startup — the API will continue starting and the next startup retries. Until the conversion completes, customers issued before it may not be findable by national ID.");
                    }
                }
                finally
                {
                    await using var release = connection.CreateCommand();
                    release.CommandText = "EXEC sp_releaseapplock @Resource = 'AqsatMigration', @LockOwner = 'Session';";
                    await release.ExecuteNonQueryAsync();
                }
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Failed to apply database migrations at startup — the database may be unreachable. The API will continue starting.");
            }
        }

        // Platform.Owner JWT required — Hangfire's default (loopback-IP-only "authorization") is no
        // authorization at all against SSRF from inside the network, and it would silently break
        // the day requests arrive through a same-host proxy. See PlatformOwnerDashboardFilter.
        app.UseHangfireDashboard(options: new DashboardOptions
        {
            Authorization = [new PlatformOwnerDashboardFilter()],
        });

        // docs/TASKS.md Task 19 — hardening. Registering recurring jobs acquires a distributed lock
        // over a real DB connection, synchronously, during startup. If the database happens to be
        // unreachable at that exact moment (a slow-starting DB container, a transient network blip),
        // an unhandled SqlException here previously crashed the ENTIRE process before it ever bound
        // its port — every request would fail, not just the DB-dependent ones, and health checks
        // couldn't even report "unhealthy" because nothing was listening. Recurring-job registration
        // is idempotent (Hangfire just re-upserts the same schedule), so it's safe to log and move on
        // — the API still starts and serves what it can; Hangfire's own server retries independently.
        try
        {
            RecurringJob.AddOrUpdate<DeadlineRecalculationJob>(
                "settlement-deadline-recalculation",
                job => job.RecalculateAsync(CancellationToken.None),
                Cron.Daily);
            RecurringJob.AddOrUpdate<PresenceAndLockSweepJob>(
                "presence-and-lock-sweep",
                job => job.SweepAsync(CancellationToken.None),
                "*/2 * * * *");
            RecurringJob.AddOrUpdate<SmsReminderJob>(
                "sms-reminders",
                job => job.RunAsync(CancellationToken.None),
                Cron.Daily);
            RecurringJob.AddOrUpdate<RenewalWatchJob>(
                "renewal-watches",
                job => job.RunAsync(CancellationToken.None),
                Cron.Daily);
            // Phase 2A stage 4 — the nightly assessment that keeps warnings, trends, and the
            // high-risk view current without operator action. Runs after deadline recalculation
            // (Cron.Daily) and before the backup (3) / stats (4) windows.
            RecurringJob.AddOrUpdate<RiskAssessmentJob>(
                "risk-assessment-nightly",
                job => job.RunAsync(CancellationToken.None),
                Cron.Daily(1));
            // Housekeeping — prune old assessment snapshots (keeps the latest per customer and any
            // row still referenced by warnings/reviews) so the table cannot fill the database again.
            RecurringJob.AddOrUpdate<RiskAssessmentRetentionJob>(
                "risk-assessment-retention",
                job => job.RunAsync(CancellationToken.None),
                Cron.Daily(2));
            RecurringJob.AddOrUpdate<DatabaseBackupJob>(
                "database-backup",
                job => job.RunAsync(CancellationToken.None),
                Cron.Daily(3));
            RecurringJob.AddOrUpdate<AgencyStatsRollupJob>(
                "agency-stats-rollup",
                job => job.RunAsync(CancellationToken.None),
                Cron.Daily(4));
            // Backdated IssueDates (Fanavaran imports carry historical dates) are invisible to the
            // nightly trailing window — a monthly full rebuild is what keeps lifetime totals true.
            RecurringJob.AddOrUpdate<AgencyStatsRollupJob>(
                "agency-stats-full-rebuild",
                job => job.RunFullRebuildAsync(CancellationToken.None),
                Cron.Monthly(1, 5));
            // The monitoring pipeline's heartbeat: drains the in-memory request buckets into
            // MetricSample/EndpointStat, probes process/DB health, evaluates alert rules, prunes.
            RecurringJob.AddOrUpdate<MetricsSamplerJob>(
                "metrics-sampler",
                job => job.RunAsync(CancellationToken.None),
                "* * * * *");
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to register Hangfire recurring jobs at startup — the database may be unreachable. The API will continue starting.");
        }

        // The one-time PolicyNumberBackfillJob/VehiclePlateBackfillJob enqueue that lived here has
        // been removed — confirmed successful in production (docs/TASK-24-POLICY-NUMBER.md §9 step
        // 5, docs/TASK-25-IDENTITY-VEHICLE.md §7 step 6). Both jobs are still idempotent and
        // re-runnable by hand later (e.g. from a future "بازتجزیهٔ شماره‌ها" admin action) if needed.

        // One-time (idempotent, re-runnable) backfill for AgencyCommissionEntry on policies issued
        // before stage 3/7 of the accounting buildout existed. Remove this enqueue the same way the
        // two above were removed, once confirmed successful in production.
        // Each backfill now records completion (OneTimeBackfillRunner) and is skipped on later
        // startups, instead of re-scanning its table on every boot.
        try
        {
            var storage = Hangfire.JobStorage.Current;
            if (!Aqsat.Infrastructure.Jobs.OneTimeBackfillRunner.IsCompleted(storage, Aqsat.Infrastructure.Jobs.OneTimeBackfillRunner.AgencyCommission))
            {
                Hangfire.BackgroundJob.Enqueue<Aqsat.Infrastructure.Jobs.OneTimeBackfillRunner>(
                    job => job.RunAgencyCommissionAsync(CancellationToken.None));
            }

            // Recomputes every Customer.NationalIdHash under the new keyed (HMAC-SHA256) algorithm —
            // hashes stored before the switch were unkeyed SHA-256 and are the weak link this
            // hardening pass exists to remove. Re-running after success writes nothing; remove this
            // enqueue once a run has completed cleanly in production.
            if (!Aqsat.Infrastructure.Jobs.OneTimeBackfillRunner.IsCompleted(storage, Aqsat.Infrastructure.Jobs.OneTimeBackfillRunner.NationalIdHash))
            {
                Hangfire.BackgroundJob.Enqueue<Aqsat.Infrastructure.Jobs.OneTimeBackfillRunner>(
                    job => job.RunNationalIdHashAsync(CancellationToken.None));
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to enqueue backfill jobs at startup — the database may be unreachable.");
        }
    }

    app.MapHealthChecks("/health", new HealthCheckOptions
    {
        ResponseWriter = async (context, report) =>
        {
            context.Response.ContentType = "application/json";
            await context.Response.WriteAsJsonAsync(new
            {
                status = report.Status.ToString(),
                checks = report.Entries.Select(e => new { name = e.Key, status = e.Value.Status.ToString() }),
            });
        },
    }).AllowAnonymous();

    // An unknown /api path must be a real 404, never the SPA shell. MapFallbackToFile below matches
    // every non-file GET, so without this a removed/renamed endpoint (or a client on an older
    // version) would answer 200 + text/html and the frontend's JSON parse would fail with no
    // diagnosable status. This endpoint is a catch-all too, but its literal "api" segment makes it
    // more specific than the fallback, while every real controller route (no catch-all, literals
    // first) is more specific than this one — so controller routes still win.
    string[] apiVerbs = ["GET", "POST", "PUT", "PATCH", "DELETE", "HEAD", "OPTIONS"];
    app.MapMethods("/api/{**rest}", apiVerbs, () =>
        Results.Problem(statusCode: StatusCodes.Status404NotFound, title: "این آدرس در سامانه وجود ندارد.")).AllowAnonymous();

    // Serves the SPA's entry point for any non-API GET — a plain static-file server would 404 a
    // hard refresh once Vite's build hashes the asset filenames. No-op if wwwroot is empty (dev,
    // where Vite's own dev server on :5173 handles this instead).
    app.MapFallbackToFile("index.html").AllowAnonymous();

    app.Run();
}
catch (Exception ex) when (ex is not HostAbortedException)
{
    Log.Fatal(ex, "Aqsat.Api terminated unexpectedly during startup");
    // Preserve failure for the process supervisor and test host instead of exiting successfully.
    throw;
}
finally
{
    Log.CloseAndFlush();
}

/// <summary>Lets WebApplicationFactory&lt;Program&gt; see this entry point from the test project.</summary>
public partial class Program;
