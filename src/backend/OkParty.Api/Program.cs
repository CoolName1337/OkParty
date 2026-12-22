using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.Google;
using Microsoft.AspNetCore.SignalR;
using Npgsql;
using OkParty.Api.Content;
using OkParty.Api.Billing;
using OkParty.Api.Games;
using OkParty.Api.Identity;
using OkParty.Api.Infrastructure;
using OkParty.Api.Media;
using OkParty.Api.Rooms;
using OkParty.Contracts.Content;
using OkParty.Contracts.Games;
using OkParty.Domain.Rooms;
using OkParty.Games.Alias;
using OkParty.Games.Quiz;
using OkParty.Games.Jeopardy;
using OkParty.Games.Dubbing;
using OkParty.Games.Jeopardy.Content;
using Prometheus;
using StackExchange.Redis;

DotEnvLoader.Load();
var builder = WebApplication.CreateBuilder(args);
var redisConnection = builder.Configuration.GetConnectionString("Redis") ?? "localhost:6379,abortConnect=false";
var postgresConnection = builder.Configuration.GetConnectionString("Postgres")
    ?? "Host=localhost;Port=5432;Database=okparty;Username=okparty;Password=okparty";

var postgresBuilder = new Npgsql.NpgsqlConnectionStringBuilder(postgresConnection)
{
    MaxPoolSize = 60,
    MinPoolSize = 2,
    Timeout = 15
};

postgresConnection = postgresBuilder.ConnectionString;

builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgresConnection));
builder.Services.AddSingleton<IConnectionMultiplexer>(_ => ConnectionMultiplexer.Connect(redisConnection));
builder.Services.AddHealthChecks()
    .AddCheck<RedisHealthCheck>("redis")
    .AddCheck<PostgresHealthCheck>("postgres");
builder.Services.AddSignalR().AddStackExchangeRedis(redisConnection);
builder.Services.AddSingleton<AliasGameModule>();
builder.Services.AddSingleton<QuizGameModule>();
builder.Services.AddSingleton<WhoAmIGameModule>();
builder.Services.AddSingleton<JeopardyGameModule>();
builder.Services.AddSingleton<DubbingGameModule>();
builder.Services.AddSingleton<IGameModule>(sp => sp.GetRequiredService<AliasGameModule>());
builder.Services.AddSingleton<IGameModule>(sp => sp.GetRequiredService<QuizGameModule>());
builder.Services.AddSingleton<IGameModule>(sp => sp.GetRequiredService<WhoAmIGameModule>());
builder.Services.AddSingleton<IGameModule>(sp => sp.GetRequiredService<JeopardyGameModule>());
builder.Services.AddSingleton<IGameModule>(sp => sp.GetRequiredService<DubbingGameModule>());
builder.Services.AddSingleton<IGameDefinition>(sp => sp.GetRequiredService<AliasGameModule>());
builder.Services.AddSingleton<IGameDefinition>(sp => sp.GetRequiredService<QuizGameModule>());
builder.Services.AddSingleton<IGameDefinition>(sp => sp.GetRequiredService<WhoAmIGameModule>());
builder.Services.AddSingleton<IGameDefinition>(sp => sp.GetRequiredService<JeopardyGameModule>());
builder.Services.AddSingleton<IGameDefinition>(sp => sp.GetRequiredService<DubbingGameModule>());
builder.Services.AddSingleton<IGamePresetProvider>(sp => sp.GetRequiredService<AliasGameModule>());
builder.Services.AddSingleton<IGamePresetProvider>(sp => sp.GetRequiredService<QuizGameModule>());
builder.Services.AddSingleton<IGamePresetProvider>(sp => sp.GetRequiredService<WhoAmIGameModule>());
builder.Services.AddSingleton<IGamePresetProvider>(sp => sp.GetRequiredService<JeopardyGameModule>());
builder.Services.AddSingleton<IGamePresetProvider>(sp => sp.GetRequiredService<DubbingGameModule>());
builder.Services.AddSingleton<GameCatalog>();
builder.Services.AddSingleton<IRoomRepository, PostgresRoomRepository>();
builder.Services.AddSingleton<IEmptyRoomCleanupQueue, RedisEmptyRoomCleanupQueue>();
builder.Services.AddSingleton<IGameSessionRepository, PostgresGameSessionRepository>();
builder.Services.AddSingleton<IGameTimerQueue, RedisGameTimerQueue>();
builder.Services.AddSingleton<IRoomLock, RedisRoomLock>();
builder.Services.AddSingleton<IRoomLaunchCommitter, PostgresRoomLaunchCommitter>();
builder.Services.AddSingleton<GuestIdentityService>();
builder.Services.AddSingleton<AccountService>();
builder.Services.AddSingleton<EntitlementService>();
builder.Services.AddSingleton<IContentTypeDefinition, AliasWordsContentType>();
builder.Services.AddSingleton<IContentTypeDefinition, QuizQuestionsContentType>();
builder.Services.AddSingleton<IContentTypeDefinition, WhoAmIIdentitiesContentType>();
builder.Services.AddSingleton<IContentTypeDefinition, JeopardyBoardContentType>();
builder.Services.AddSingleton<IContentTypeDefinition, DubbingScenesContentType>();
builder.Services.AddSingleton<ContentTypeRegistry>();
builder.Services.AddSingleton<IMediaStorage, LocalMediaStorage>();
builder.Services.AddSingleton<MediaAccessTokenService>();
builder.Services.AddSingleton<MediaService>();
builder.Services.AddSingleton<DubbingRecordingService>();
builder.Services.AddSingleton<DubbingCompositionService>();
builder.Services.AddSingleton<MediaStateProjector>();
builder.Services.AddSingleton<ContentService>();
builder.Services.AddSingleton<ContentPublishingService>();

var googleClientId = builder.Configuration["Authentication:Google:ClientId"];
var googleClientSecret = builder.Configuration["Authentication:Google:ClientSecret"];
var googleEnabled = !string.IsNullOrWhiteSpace(googleClientId) && !string.IsNullOrWhiteSpace(googleClientSecret);
const string externalCookieScheme = "OkParty.External";
builder.Services.AddAuthentication(options =>
    {
        options.DefaultAuthenticateScheme = CookieAuthenticationDefaults.AuthenticationScheme;
        options.DefaultChallengeScheme = CookieAuthenticationDefaults.AuthenticationScheme;
        options.DefaultSignInScheme = CookieAuthenticationDefaults.AuthenticationScheme;
    })
    .AddCookie(CookieAuthenticationDefaults.AuthenticationScheme, options =>
    {
        options.Cookie.Name = builder.Environment.IsDevelopment() ? "okparty_auth_dev" : "__Host-okparty_auth";
        options.Cookie.HttpOnly = true;
        options.Cookie.SecurePolicy = builder.Environment.IsDevelopment() ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always;
        options.Cookie.SameSite = SameSiteMode.Lax;
        options.Cookie.Path = "/";
        options.ExpireTimeSpan = TimeSpan.FromDays(30);
        options.SlidingExpiration = true;
    })
    .AddCookie(externalCookieScheme, options =>
    {
        options.Cookie.Name = builder.Environment.IsDevelopment() ? "okparty_external_dev" : "__Host-okparty_external";
        options.Cookie.HttpOnly = true;
        options.Cookie.SecurePolicy = builder.Environment.IsDevelopment() ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always;
        options.Cookie.SameSite = SameSiteMode.Lax;
        options.Cookie.Path = "/";
        options.ExpireTimeSpan = TimeSpan.FromMinutes(10);
        options.SlidingExpiration = false;
    });

if (googleEnabled)
{
    builder.Services.AddAuthentication().AddGoogle("Google", options =>
    {
        options.ClientId = googleClientId!;
        options.ClientSecret = googleClientSecret!;
        options.SignInScheme = externalCookieScheme;
        options.SaveTokens = false;
        // Google redirects here; the handler stores the external identity in a short-lived cookie.
        // The application callback below then creates and signs in our own principal.
        options.CallbackPath = "/api/v1/auth/google/callback";
        options.Scope.Add("email");
        options.Scope.Add("profile");
        options.Events.OnCreatingTicket = context =>
        {
            Console.WriteLine("[GOOGLE AUTH] OnCreatingTicket ENTERED");
            Console.WriteLine(
                $"[GOOGLE AUTH] PrincipalExists={context.Principal is not null}, " +
                $"IdentityExists={context.Identity is not null}");
            var profile = context.User;

            // Google UserInfo returns the stable OpenID Connect subject as "sub"
            // and the email verification flag as "email_verified".
            var subject = profile.TryGetProperty("sub", out var subjectValue)
                ? subjectValue.GetString()
                : null;
            var email = profile.TryGetProperty("email", out var emailValue)
                ? emailValue.GetString()
                : null;
            var displayName = profile.TryGetProperty("name", out var nameValue)
                ? nameValue.GetString()
                : email;
            var verified = profile.TryGetProperty("email_verified", out var verifiedValue)
                && verifiedValue.ValueKind == System.Text.Json.JsonValueKind.True;

            if (string.IsNullOrWhiteSpace(subject) || string.IsNullOrWhiteSpace(email) || !verified)
            {
                context.Fail("identity.google_email_not_verified");
                return Task.CompletedTask;
            }

            // These claims belong to the temporary external ticket, not the app session.
            var safeDisplayName = string.IsNullOrWhiteSpace(displayName) ? email : displayName;
            // Persist the normalized profile in the external ticket properties as well as claims.
            // This avoids depending on provider claim mapping when the short-lived cookie is read.
            context.Properties.Items[ExternalGoogleClaims.Subject] = subject;
            context.Properties.Items[ExternalGoogleClaims.Email] = email;
            context.Properties.Items[ExternalGoogleClaims.DisplayName] = safeDisplayName!;
            context.Properties.Items[ExternalGoogleClaims.EmailVerified] = "true";

            context.Identity?.AddClaim(new Claim(ExternalGoogleClaims.Subject, subject));
            context.Identity?.AddClaim(new Claim(ExternalGoogleClaims.Email, email));
            context.Identity?.AddClaim(new Claim(ExternalGoogleClaims.DisplayName, safeDisplayName!));
            context.Identity?.AddClaim(new Claim(ExternalGoogleClaims.EmailVerified, "true"));

            Console.WriteLine(
                $"[GOOGLE AUTH AFTER MAP] " +
                $"Claims={string.Join(",", context.Principal?.Claims.Select(c => c.Type) ?? [])}; " +
                $"PropertyKeys={string.Join(",", context.Properties.Items.Keys)}; " +
                $"SubjectPresent={!string.IsNullOrWhiteSpace(subject)}; " +
                $"EmailPresent={!string.IsNullOrWhiteSpace(email)}; " +
                $"Verified={verified}");

            return Task.CompletedTask;
        };
        options.Events.OnRemoteFailure = context =>
        {
            context.Response.Redirect("/?authError=identity.google_auth_failed");
            context.HandleResponse();
            return Task.CompletedTask;
        };
    });
}
builder.Services.AddAuthorization();
builder.Services.AddSingleton<RoomService>();
builder.Services.AddSingleton<RoomLaunchService>();
builder.Services.AddSingleton<GameCommandService>();
builder.Services.AddHostedService<PostgresOutboxRelayWorker>();
builder.Services.AddHostedService<GameEventOutboxWorker>();
builder.Services.AddHostedService<GameTimerWorker>();
builder.Services.AddHostedService<EmptyRoomCleanupWorker>();

var app = builder.Build();
app.UseAuthentication();
app.UseAuthorization();

// Publish lightweight lobby invalidations after successful room mutations.
// Clients then fetch the viewer-specific projection over the authenticated REST API.
app.Use(async (context, next) =>
{
    await next();

    if (context.Response.StatusCode is < 200 or >= 300
        || context.Request.Method is "GET" or "HEAD" or "OPTIONS")
        return;

    var segments = context.Request.Path.Value?
        .Split('/', StringSplitOptions.RemoveEmptyEntries) ?? [];
    if (segments.Length < 4
        || !string.Equals(segments[0], "api", StringComparison.OrdinalIgnoreCase)
        || !string.Equals(segments[1], "v1", StringComparison.OrdinalIgnoreCase)
        || !string.Equals(segments[2], "rooms", StringComparison.OrdinalIgnoreCase))
        return;

    var roomCode = segments[3];
    var repository = context.RequestServices.GetRequiredService<IRoomRepository>();
    var room = await repository.GetByCodeAsync(roomCode, context.RequestAborted);
    if (room is null) return;

    var hub = context.RequestServices.GetRequiredService<Microsoft.AspNetCore.SignalR.IHubContext<RoomHub>>();
    await hub.Clients.Group($"room:{room.Id}").SendAsync(
        "RoomChanged", new { roomCode = room.Code }, context.RequestAborted);
});
app.UseHttpMetrics(options => options.ReduceStatusCodeCardinality());
await PostgresDatabase.InitializeAsync(app.Services.GetRequiredService<NpgsqlDataSource>());
app.MapGet("/", () => Results.Ok(new { name = "OkParty API", status = "running", apiVersion = "v1" }));
app.MapGet("/health/live", () => Results.Ok(new { status = "live" }));
app.MapHealthChecks("/health/ready");
app.MapMetrics();
app.MapGet("/api/v1/games", (GameCatalog games) => Results.Ok(games.GetGames()));
app.MapPost("/api/v1/guest/session", async (HttpContext http, GuestIdentityService identities, CancellationToken ct) =>
{
    await identities.GetOrCreateAsync(http, ct);
    return Results.Ok(new { authenticated = true, recovery = "same-device-cookie" });
});
app.MapGet("/api/v1/auth/google", () =>
    googleEnabled
        ? Results.Challenge(
            new AuthenticationProperties { RedirectUri = "/api/v1/auth/google/complete" },
            ["Google"])
        : Results.Problem(statusCode: 503, title: "identity.google_not_configured"));

app.MapGet("/api/v1/auth/google/complete", async (
    HttpContext http,
    GuestIdentityService identities,
    AccountService accounts,
    CancellationToken ct) =>
{
    // Consume the short-lived external ticket and immediately remove its cookie.
    var external = await http.AuthenticateAsync(externalCookieScheme);
    await http.SignOutAsync(externalCookieScheme);

    if (!external.Succeeded || external.Principal is null)
        return Results.Redirect("/?authError=identity.google_auth_failed");

    var principal = external.Principal;
    var ticketItems = external.Properties?.Items;
    string? ReadTicketValue(string key) =>
        ticketItems is not null && ticketItems.TryGetValue(key, out var value) ? value : null;

    var subject = ReadTicketValue(ExternalGoogleClaims.Subject)
        ?? principal.FindFirst(ExternalGoogleClaims.Subject)?.Value;
    var email = ReadTicketValue(ExternalGoogleClaims.Email)
        ?? principal.FindFirst(ExternalGoogleClaims.Email)?.Value;
    var displayName = ReadTicketValue(ExternalGoogleClaims.DisplayName)
        ?? principal.FindFirst(ExternalGoogleClaims.DisplayName)?.Value;
    var verified = string.Equals(
        ReadTicketValue(ExternalGoogleClaims.EmailVerified)
            ?? principal.FindFirst(ExternalGoogleClaims.EmailVerified)?.Value,
        "true",
        StringComparison.OrdinalIgnoreCase);

    if (string.IsNullOrWhiteSpace(subject)
        || string.IsNullOrWhiteSpace(email)
        || string.IsNullOrWhiteSpace(displayName)
        || !verified)
    {
        app.Logger.LogWarning(
            "Google external profile incomplete. SubjectPresent={SubjectPresent}, EmailPresent={EmailPresent}, DisplayNamePresent={DisplayNamePresent}, EmailVerified={EmailVerified}, ClaimTypes={ClaimTypes}, PropertyKeys={PropertyKeys}",
            !string.IsNullOrWhiteSpace(subject),
            !string.IsNullOrWhiteSpace(email),
            !string.IsNullOrWhiteSpace(displayName),
            verified,
            string.Join(",", principal.Claims.Select(x => x.Type)),
            ticketItems is null ? string.Empty : string.Join(",", ticketItems.Keys));
        return Results.Redirect("/?authError=identity.google_profile_incomplete");
    }

    var guest = await identities.GetOrCreateAsync(http, ct);
    var account = await accounts.SignInWithGoogleAsync(
        subject, email, displayName, guest.Id, ct);

    if (!account.GuestIdentityLinked)
    {
        try
        {
            app.Logger.LogInformation(
                "Google sign-in succeeded, but the browser guest identity was already claimed. Rotating device guest session.");
            await identities.RotateAsync(http, guest.Id, ct);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Authentication itself is already committed. A guest-session rotation
            // failure must not turn a valid Google sign-in into an authentication error.
            app.Logger.LogWarning(exception, "Could not rotate the stale guest session after Google sign-in.");
        }
    }

    var appPrincipal = AccountClaimsFactory.Create(account);
    await http.SignInAsync(
        CookieAuthenticationDefaults.AuthenticationScheme,
        appPrincipal,
        new AuthenticationProperties { IsPersistent = true, AllowRefresh = true });

    return Results.Redirect("/");
});

app.MapPost("/api/v1/auth/logout", async (HttpContext http) =>
{
    await http.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
    await http.SignOutAsync(externalCookieScheme);
    return Results.Ok(new { signedOut = true });
});
app.MapGet("/api/v1/account", (HttpContext http) =>
{
    Console.WriteLine(
    $"[ACCOUNT DEBUG] Authenticated={http.User.Identity?.IsAuthenticated}, " +
    $"HasUserIdClaim={http.User.HasClaim(c => c.Type == "okparty_user_id")}, " +
    $"ClaimTypes={string.Join(",", http.User.Claims.Select(c => c.Type))}");
    var userId = AccountService.GetUserId(http.User);
    if (userId is null) return Results.Unauthorized();
    return Results.Ok(new
    {
        userId,
        email = http.User.FindFirstValue(ClaimTypes.Email),
        displayName = http.User.FindFirstValue(ClaimTypes.Name),
        authenticated = true
    });
});

app.MapGet("/api/v1/account/entitlements", async (
    HttpContext http, EntitlementService entitlements, CancellationToken ct) =>
{
    var userId = AccountService.GetUserId(http.User);
    if (userId is null) return Results.Unauthorized();
    var snapshot = await entitlements.ResolveAsync(userId.Value, ct);
    return Results.Ok(snapshot);
});

app.MapGet("/api/v1/account/billing", async (
    HttpContext http, NpgsqlDataSource dataSource, EntitlementService entitlements, CancellationToken ct) =>
{
    var userId = AccountService.GetUserId(http.User);
    if (userId is null) return Results.Unauthorized();

    string? subscriptionPlan = null;
    string? subscriptionStatus = null;
    DateTimeOffset? currentPeriodEnd = null;
    await using (var subscription = dataSource.CreateCommand("""
        SELECT plan_code, status, current_period_end
        FROM subscriptions
        WHERE user_id = @user_id
          AND status IN ('active', 'trialing', 'grace_period')
          AND (current_period_end IS NULL OR current_period_end > now())
        ORDER BY current_period_end DESC NULLS LAST
        LIMIT 1
        """))
    {
        subscription.Parameters.AddWithValue("user_id", userId.Value);
        await using var reader = await subscription.ExecuteReaderAsync(ct);
        if (await reader.ReadAsync(ct))
        {
            subscriptionPlan = reader.GetString(0);
            subscriptionStatus = reader.GetString(1);
            currentPeriodEnd = reader.IsDBNull(2) ? null : reader.GetFieldValue<DateTimeOffset>(2);
        }
    }

    var devMaximumPlayers = 0;
    DateTimeOffset? devExpiresAt = null;
    var devOverride = false;
    if (app.Environment.IsDevelopment())
    {
        await using var dev = dataSource.CreateCommand("""
            SELECT
                COALESCE(MAX(CASE WHEN entitlement_key = 'room.max_players'
                    THEN (value #>> '{}')::integer END), 0),
                MAX(expires_at)
            FROM entitlement_grants
            WHERE user_id = @user_id
              AND source_type = 'admin'
              AND source_id = @source_id
              AND revoked_at IS NULL
              AND starts_at <= now()
              AND (expires_at IS NULL OR expires_at > now())
            """);
        dev.Parameters.AddWithValue("user_id", userId.Value);
        dev.Parameters.AddWithValue("source_id", userId.Value);
        await using var reader = await dev.ExecuteReaderAsync(ct);
        if (await reader.ReadAsync(ct))
        {
            devMaximumPlayers = reader.GetInt32(0);
            devExpiresAt = reader.IsDBNull(1) ? null : reader.GetFieldValue<DateTimeOffset>(1);
            devOverride = devMaximumPlayers > 0;
        }
    }

    var devPlan = !devOverride ? null
        : devMaximumPlayers == 16 ? "plus"
        : devExpiresAt is not null ? "holidaypass"
        : "pro";
    var snapshot = await entitlements.ResolveAsync(userId.Value, ct);
    return Results.Ok(new
    {
        planCode = devPlan ?? subscriptionPlan ?? "free",
        subscriptionStatus = devPlan is not null ? "development_override" : subscriptionStatus,
        currentPeriodEnd,
        developmentOverride = devOverride,
        developmentOverrideExpiresAt = devExpiresAt,
        developmentToolsAvailable = app.Environment.IsDevelopment(),
        entitlements = snapshot.Entitlements
    });
});

if (app.Environment.IsDevelopment())
{
    app.MapPost("/api/v1/dev/billing/plan", async (
        DevBillingPlanRequest request, HttpContext http, NpgsqlDataSource dataSource, CancellationToken ct) =>
    {
        var userId = AccountService.GetUserId(http.User);
        if (userId is null) return Results.Unauthorized();

        var planCode = request.PlanCode?.Trim().ToLowerInvariant();
        if (planCode is not ("free" or "plus" or "pro" or "holidaypass"))
            return Results.BadRequest(new { error = "billing.dev.invalid_plan" });

        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        await using (var revoke = new NpgsqlCommand("""
            UPDATE entitlement_grants
            SET revoked_at = now()
            WHERE user_id = @user_id
              AND source_type = 'admin'
              AND source_id = @source_id
              AND revoked_at IS NULL
            """, connection, transaction))
        {
            revoke.Parameters.AddWithValue("user_id", userId.Value);
            revoke.Parameters.AddWithValue("source_id", userId.Value);
            await revoke.ExecuteNonQueryAsync(ct);
        }

        if (planCode != "free")
        {
            var sourcePlan = planCode == "holidaypass" ? "pro" : planCode;
            await using var grant = new NpgsqlCommand("""
                INSERT INTO entitlement_grants
                    (id, user_id, entitlement_key, value, source_type, source_id, starts_at, expires_at)
                SELECT
                    gen_random_uuid(), @user_id, entitlement_key, value, 'admin', @source_id, now(),
                    CASE WHEN @is_holiday THEN now() + interval '24 hours' ELSE NULL END
                FROM plan_entitlements
                WHERE plan_code = @plan_code
                """, connection, transaction);
            grant.Parameters.AddWithValue("user_id", userId.Value);
            grant.Parameters.AddWithValue("source_id", userId.Value);
            grant.Parameters.AddWithValue("is_holiday", planCode == "holidaypass");
            grant.Parameters.AddWithValue("plan_code", sourcePlan);
            var granted = await grant.ExecuteNonQueryAsync(ct);
            if (granted == 0)
                return Results.Problem(statusCode: 500, title: "billing.dev.plan_entitlements_missing");
        }

        await transaction.CommitAsync(ct);
        return Results.Ok(new { planCode, developmentOverride = planCode != "free" });
    });
}


var content = app.MapGroup("/api/v1/content");
content.MapGet("/types", (ContentTypeRegistry types) => Results.Ok(types.GetAll()));
content.MapGet("", async (HttpContext http, ContentService service, CancellationToken ct) =>
{
    var userId = AccountService.GetUserId(http.User);
    return userId is null ? Results.Unauthorized() : Results.Ok(await service.ListOwnedAsync(userId.Value, ct));
});
content.MapPost("", async (CreateContentRequest request, HttpContext http, ContentService service, CancellationToken ct) =>
{
    var userId = AccountService.GetUserId(http.User);
    if (userId is null) return Results.Unauthorized();
    try
    {
        var item = await service.CreateAsync(userId.Value, request, ct);
        return Results.Created($"/api/v1/content/{item.Id}", item);
    }
    catch (ContentValidationException ex) { return Results.BadRequest(new { error = ex.ErrorCode }); }
});
content.MapGet("/{id:guid}", async (Guid id, HttpContext http, ContentService service, CancellationToken ct) =>
{
    var userId = AccountService.GetUserId(http.User);
    if (userId is null) return Results.Unauthorized();
    var item = await service.GetOwnedAsync(userId.Value, id, ct);
    return item is null ? Results.NotFound() : Results.Ok(item);
});
content.MapPut("/{id:guid}", async (Guid id, UpdateContentRequest request, HttpContext http, ContentService service, CancellationToken ct) =>
{
    var userId = AccountService.GetUserId(http.User);
    if (userId is null) return Results.Unauthorized();
    try
    {
        var item = await service.UpdateAsync(userId.Value, id, request, ct);
        return item is null ? Results.NotFound() : Results.Ok(item);
    }
    catch (ContentValidationException ex) { return Results.BadRequest(new { error = ex.ErrorCode }); }
    catch (ContentConflictException) { return Results.Conflict(new { error = "content.version_conflict" }); }
});

content.MapDelete("/{id:guid}", async (Guid id, HttpContext http, ContentService service, CancellationToken ct) =>
{
    var userId = AccountService.GetUserId(http.User);
    if (userId is null) return Results.Unauthorized();
    var deleted = await service.DeleteOwnedAsync(userId.Value, id, ct);
    return deleted ? Results.NoContent() : Results.NotFound();
});

content.MapPublishingEndpoints();

var media = app.MapGroup("/api/v1/media");
media.MapPost("", async (HttpContext http, MediaService service, CancellationToken ct) =>
{
    var userId = AccountService.GetUserId(http.User);
    if (userId is null) return Results.Unauthorized();
    if (!http.Request.HasFormContentType) return Results.BadRequest(new { error = "media.multipart_required" });
    var limit = MediaService.MaxFileBytes + 1024 * 1024;
    var sizeFeature = http.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>();
    if (sizeFeature is { IsReadOnly: false }) sizeFeature.MaxRequestBodySize = limit;
    var form = await http.Request.ReadFormAsync(ct);
    var file = form.Files.GetFile("file");
    if (file is null) return Results.BadRequest(new { error = "media.file_required" });
    try { return Results.Created($"/api/v1/media", await service.UploadAsync(userId.Value, file, ct)); }
    catch (MediaValidationException ex) { return Results.BadRequest(new { error = ex.ErrorCode }); }
});
media.MapGet("", async (HttpContext http, MediaService service, CancellationToken ct) =>
{
    var userId = AccountService.GetUserId(http.User);
    return userId is null ? Results.Unauthorized() : Results.Ok(await service.ListOwnedAsync(userId.Value, ct));
});
media.MapGet("/{id:guid}", async (Guid id, HttpContext http, MediaService service, CancellationToken ct) =>
{
    var userId = AccountService.GetUserId(http.User);
    if (userId is null) return Results.Unauthorized();
    var asset = await service.GetOwnedAsync(userId.Value, id, ct);
    return asset is null ? Results.NotFound() : Results.Ok(asset);
});
media.MapGet("/{id:guid}/file", async (Guid id, string? token, HttpContext http, MediaService service, CancellationToken ct) =>
{
    var file = await service.OpenAsync(id, AccountService.GetUserId(http.User), token, ct);
    if (file is null) return Results.NotFound();
    http.Response.Headers.CacheControl = "private, max-age=60";
    return Results.File(file.Content, file.ContentType, enableRangeProcessing: true);
});

var dubbingMedia = app.MapGroup("/api/v1/rooms/{code}/dubbing/recordings");
dubbingMedia.MapPost("", async (string code, HttpContext http, GuestIdentityService identities, DubbingRecordingService recordings, CancellationToken ct) =>
{
    var identity = await identities.ResolveAsync(http, ct);
    if (identity is null) return Results.Unauthorized();
    if (!http.Request.HasFormContentType) return Results.BadRequest(new { error = "media.multipart_required" });
    var sizeFeature = http.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>();
    if (sizeFeature is { IsReadOnly: false }) sizeFeature.MaxRequestBodySize = DubbingRecordingService.MaxTakeBytes + 1024 * 1024;
    var form = await http.Request.ReadFormAsync(ct);
    var file = form.Files.GetFile("file");
    if (file is null || !int.TryParse(form["durationMs"], out var durationMs) || string.IsNullOrWhiteSpace(form["lineId"]))
        return Results.BadRequest(new { error = "dubbing.recording.file_and_duration_required" });
    try
    {
        var take = await recordings.UploadAsync(code, identity, file, form["lineId"].ToString(), durationMs, ct);
        return Results.Created($"/api/v1/rooms/{code}/dubbing/recordings/{take.Id}", take);
    }
    catch (MediaValidationException ex) { return Results.BadRequest(new { error = ex.ErrorCode }); }
});
dubbingMedia.MapGet("/{id:guid}", async (string code, Guid id, HttpContext http, GuestIdentityService identities, DubbingRecordingService recordings, CancellationToken ct) =>
{
    var identity = await identities.ResolveAsync(http, ct);
    if (identity is null) return Results.Unauthorized();
    var file = await recordings.OpenAsync(code, id, identity, ct);
    if (file is null) return Results.NotFound();
    http.Response.Headers.CacheControl = "private, no-store";
    return Results.File(file.Content, file.ContentType, enableRangeProcessing: true);
});


var dubbingRenders = app.MapGroup("/api/v1/rooms/{code}/dubbing/renders");
dubbingRenders.MapPost("/{sceneIndex:int}", async (string code, int sceneIndex, HttpContext http, GuestIdentityService identities, DubbingCompositionService composition, CancellationToken ct) =>
{
    var identity = await identities.ResolveAsync(http, ct);
    if (identity is null) return Results.Unauthorized();
    try { return Results.Ok(await composition.ComposeSceneAsync(code, identity, sceneIndex, ct)); }
    catch (MediaValidationException ex) { return Results.BadRequest(new { error = ex.ErrorCode }); }
});
dubbingRenders.MapGet("/{sceneIndex:int}", async (string code, int sceneIndex, HttpContext http, GuestIdentityService identities, DubbingCompositionService composition, CancellationToken ct) =>
{
    var identity = await identities.ResolveAsync(http, ct);
    if (identity is null) return Results.Unauthorized();
    var file = await composition.OpenRenderAsync(code, sceneIndex, identity, ct);
    if (file is null) return Results.NotFound();
    http.Response.Headers.CacheControl = "private, no-store";
    return Results.File(file.Content, file.ContentType, enableRangeProcessing: true);
});

static async Task<int> GetRoomPlayerLimitAsync(EntitlementService entitlements, string? ownerIdentityId, CancellationToken ct)
{
    if (ownerIdentityId is null) return 6;
    var snapshot = await entitlements.ResolveForIdentityAsync(ownerIdentityId, ct);
    return snapshot.Entitlements.TryGetValue("room.max_players", out var value) && value.TryGetInt32(out var limit)
        ? Math.Clamp(limit, 1, 99)
        : 6;
}

var rooms = app.MapGroup("/api/v1/rooms");
rooms.MapPost("/", async (CreateRoomRequest request, RoomService service, GuestIdentityService identities, HttpContext http, CancellationToken ct) =>
{
    try
    {
        var identity = await identities.GetOrCreateAsync(http, ct);
        var room = await service.CreateAsync(request, identity, AccountService.GetUserId(http.User), ct);
        var baseUrl = $"{http.Request.Scheme}://{http.Request.Host}";
        return Results.Created($"/api/v1/rooms/{room.Code}", new { room = RoomService.ToResponse(room, baseUrl) });
    }
    catch (ArgumentException ex) { return Results.BadRequest(new { error = ex.Message }); }
});
rooms.MapGet("/{code}", async (string code, IRoomRepository repository, HttpContext http, CancellationToken ct) =>
{
    var room = await repository.GetByCodeAsync(code, ct);
    return room is null ? Results.NotFound() :
        Results.Ok(RoomService.ToResponse(room, $"{http.Request.Scheme}://{http.Request.Host}"));
});
rooms.MapGet("/{code}/capacity", async (string code, IRoomRepository repository, EntitlementService entitlements, CancellationToken ct) =>
{
    var room = await repository.GetByCodeAsync(code, ct);
    if (room is null) return Results.NotFound();
    var hostIdentityId = room.Members.SingleOrDefault(x => x.MemberId == room.HostMemberId)?.IdentityId;
    var snapshot = await entitlements.ResolveForIdentityAsync(hostIdentityId ?? string.Empty, ct);
    var planPlayerLimit = snapshot.Entitlements.TryGetValue("room.max_players", out var value) && value.TryGetInt32(out var limit)
        ? Math.Clamp(limit, 1, 99)
        : 6;
    return Results.Ok(new { planPlayerLimit });
});
rooms.MapGet("/{code}/me", async (string code, IRoomRepository repository, GuestIdentityService identities, HttpContext http, CancellationToken ct) =>
{
    var identity = await identities.ResolveAsync(http, ct);
    if (identity is null) return Results.Unauthorized();
    var room = await repository.GetByCodeAsync(code, ct);
    if (room is null) return Results.NotFound();
    var member = room.Members.SingleOrDefault(x => x.IdentityId == identity.Id);
    if (member is null) return Results.NotFound();
    var response = new RoomMemberResponse(member.MemberId, member.DisplayName, member.Role.ToString(), member.IsConnected, member.IsBigScreen, member.TeamId, member.GameRole);
    return Results.Ok(new { member = response, room = RoomService.ToResponse(room, $"{http.Request.Scheme}://{http.Request.Host}") });
});
rooms.MapPost("/{code}/members", async (string code, JoinRoomRequest request, IRoomRepository repository, IRoomLock roomLock, GuestIdentityService identities, EntitlementService entitlements, HttpContext http, CancellationToken ct) =>
{
    var identity = await identities.GetOrCreateAsync(http, ct);
    var initial = await repository.GetByCodeAsync(code, ct);
    if (initial is null) return Results.NotFound();
    await using var lease = await roomLock.AcquireAsync(initial.Id, ct);
    var room = await repository.GetByIdAsync(initial.Id, ct);
    if (room is null) return Results.NotFound();
    var hostIdentityId = room.Members.Single(x => x.MemberId == room.HostMemberId).IdentityId;
    var playerLimit = await GetRoomPlayerLimitAsync(entitlements, hostIdentityId, ct);
    try
    {
        var member = room.AddMember(Guid.NewGuid().ToString("N"), request.DisplayName,
            RoomRole.Player, DateTimeOffset.UtcNow, identity.Id, isBigScreen: false, platformMaximumPlayers: playerLimit);
        await repository.SaveAsync(room, ct);
        return Results.Ok(new { member = new RoomMemberResponse(member.MemberId, member.DisplayName, member.Role.ToString(), member.IsConnected, member.IsBigScreen, member.TeamId, member.GameRole), room = RoomService.ToResponse(room, $"{http.Request.Scheme}://{http.Request.Host}") });
    }
    catch (InvalidOperationException ex) { return Results.Conflict(new { error = ex.Message }); }
});
rooms.MapPost("/{code}/me/display-mode", async (string code, SetDisplayModeRequest request, IRoomRepository repository, IRoomLock roomLock, GuestIdentityService identities, EntitlementService entitlements, HttpContext http, CancellationToken ct) =>
{
    var identity = await identities.ResolveAsync(http, ct);
    if (identity is null) return Results.Unauthorized();
    var initial = await repository.GetByCodeAsync(code, ct);
    if (initial is null) return Results.NotFound();
    var member = initial.Members.SingleOrDefault(x => x.IdentityId == identity.Id);
    if (member?.Role != RoomRole.Host) return Results.Forbid();
    await using var lease = await roomLock.AcquireAsync(initial.Id, ct);
    var room = await repository.GetByIdAsync(initial.Id, ct);
    if (room is null) return Results.NotFound();
    var playerLimit = await GetRoomPlayerLimitAsync(entitlements, identity.Id, ct);
    try
    {
        room.SetBigScreen(member.MemberId, request.IsBigScreen, playerLimit);
        await repository.SaveAsync(room, ct);
        var updatedMember = room.Members.Single(x => x.MemberId == member.MemberId);
        return Results.Ok(new
        {
            member = new RoomMemberResponse(updatedMember.MemberId, updatedMember.DisplayName,
                updatedMember.Role.ToString(), updatedMember.IsConnected, updatedMember.IsBigScreen, updatedMember.TeamId, updatedMember.GameRole),
            room = RoomService.ToResponse(room, $"{http.Request.Scheme}://{http.Request.Host}")
        });
    }
    catch (InvalidOperationException ex) { return Results.Conflict(new { error = ex.Message }); }
});
rooms.MapPost("/{code}/me/team", async (string code, SetMemberTeamRequest request, IRoomRepository repository, IRoomLock roomLock, GuestIdentityService identities, HttpContext http, GameCatalog games, CancellationToken ct) =>
{
    var identity = await identities.ResolveAsync(http, ct);
    if (identity is null) return Results.Unauthorized();
    var initial = await repository.GetByCodeAsync(code, ct);
    if (initial is null) return Results.NotFound();
    var member = initial.Members.SingleOrDefault(x => x.IdentityId == identity.Id);
    if (member is null) return Results.Forbid();
    await using var lease = await roomLock.AcquireAsync(initial.Id, ct);
    var room = await repository.GetByIdAsync(initial.Id, ct);
    if (room is null) return Results.NotFound();
    var selectedGame = games.Find(room.GameSetup.GameId);
    if (selectedGame is null || !selectedGame.Definition.Capabilities.HasFlag(GameCapability.Teams))
        return Results.BadRequest(new { error = "room.teams_not_supported" });
    try
    {
        room.SetOwnTeam(member.MemberId, request.TeamId);
        await repository.SaveAsync(room, ct);
        return Results.Ok(RoomService.ToResponse(room, $"{http.Request.Scheme}://{http.Request.Host}"));
    }
    catch (InvalidOperationException ex) { return Results.Conflict(new { error = ex.Message }); }
});
rooms.MapPost("/{code}/members/{memberId}/team", async (string code, string memberId, SetMemberTeamRequest request, IRoomRepository repository, IRoomLock roomLock, GuestIdentityService identities, HttpContext http, GameCatalog games, CancellationToken ct) =>
{
    var identity = await identities.ResolveAsync(http, ct);
    if (identity is null) return Results.Unauthorized();
    var initial = await repository.GetByCodeAsync(code, ct);
    if (initial is null) return Results.NotFound();
    var host = initial.Members.SingleOrDefault(x => x.IdentityId == identity.Id);
    if (host?.Role != RoomRole.Host) return Results.Forbid();
    await using var lease = await roomLock.AcquireAsync(initial.Id, ct);
    var room = await repository.GetByIdAsync(initial.Id, ct);
    if (room is null) return Results.NotFound();
    var selectedGame = games.Find(room.GameSetup.GameId);
    if (selectedGame is null || !selectedGame.Definition.Capabilities.HasFlag(GameCapability.Teams))
        return Results.BadRequest(new { error = "room.teams_not_supported" });
    try
    {
        room.SetTeam(host.MemberId, memberId, request.TeamId);
        await repository.SaveAsync(room, ct);
        return Results.Ok(RoomService.ToResponse(room, $"{http.Request.Scheme}://{http.Request.Host}"));
    }
    catch (InvalidOperationException ex) { return Results.Conflict(new { error = ex.Message }); }
});
rooms.MapPost("/{code}/me/game-role", async (string code, SetGameRoleRequest request, IRoomRepository repository, IRoomLock roomLock, GuestIdentityService identities, HttpContext http, CancellationToken ct) =>
{
    var identity = await identities.ResolveAsync(http, ct);
    if (identity is null) return Results.Unauthorized();
    var initial = await repository.GetByCodeAsync(code, ct);
    if (initial is null) return Results.NotFound();
    var member = initial.Members.SingleOrDefault(x => x.IdentityId == identity.Id);
    if (member is null) return Results.Forbid();
    await using var lease = await roomLock.AcquireAsync(initial.Id, ct);
    var room = await repository.GetByIdAsync(initial.Id, ct);
    if (room is null) return Results.NotFound();
    if (!string.Equals(room.GameSetup.GameId, "jeopardy", StringComparison.OrdinalIgnoreCase))
        return Results.BadRequest(new { error = "room.game_roles_not_supported" });
    if (request.GameRole is not null && request.GameRole.ToLowerInvariant() is not ("host" or "player"))
        return Results.BadRequest(new { error = "room.game_role_invalid" });
    try
    {
        room.SetOwnGameRole(member.MemberId, request.GameRole);
        await repository.SaveAsync(room, ct);
        var updated = room.Members.Single(x => x.MemberId == member.MemberId);
        return Results.Ok(new { member = new RoomMemberResponse(updated.MemberId, updated.DisplayName, updated.Role.ToString(), updated.IsConnected, updated.IsBigScreen, updated.TeamId, updated.GameRole), room = RoomService.ToResponse(room, $"{http.Request.Scheme}://{http.Request.Host}") });
    }
    catch (InvalidOperationException ex) { return Results.Conflict(new { error = ex.Message }); }
});
rooms.MapPost("/{code}/members/{memberId}/game-role", async (string code, string memberId, SetGameRoleRequest request, IRoomRepository repository, IRoomLock roomLock, GuestIdentityService identities, HttpContext http, CancellationToken ct) =>
{
    var identity = await identities.ResolveAsync(http, ct);
    if (identity is null) return Results.Unauthorized();
    var initial = await repository.GetByCodeAsync(code, ct);
    if (initial is null) return Results.NotFound();
    var host = initial.Members.SingleOrDefault(x => x.IdentityId == identity.Id);
    if (host?.Role != RoomRole.Host) return Results.Forbid();
    await using var lease = await roomLock.AcquireAsync(initial.Id, ct);
    var room = await repository.GetByIdAsync(initial.Id, ct);
    if (room is null) return Results.NotFound();
    if (!string.Equals(room.GameSetup.GameId, "jeopardy", StringComparison.OrdinalIgnoreCase))
        return Results.BadRequest(new { error = "room.game_roles_not_supported" });
    try
    {
        room.SetGameRole(host.MemberId, memberId, request.GameRole);
        await repository.SaveAsync(room, ct);
        return Results.Ok(RoomService.ToResponse(room, $"{http.Request.Scheme}://{http.Request.Host}"));
    }
    catch (InvalidOperationException ex) { return Results.Conflict(new { error = ex.Message }); }
});
rooms.MapPost("/{code}/members/{memberId}/role", async (string code, string memberId, SetMemberRoleRequest request, IRoomRepository repository, IRoomLock roomLock, GuestIdentityService identities, EntitlementService entitlements, HttpContext http, CancellationToken ct) =>
{
    var identity = await identities.ResolveAsync(http, ct);
    if (identity is null) return Results.Unauthorized();
    var initial = await repository.GetByCodeAsync(code, ct);
    if (initial is null) return Results.NotFound();
    var host = initial.Members.SingleOrDefault(x => x.IdentityId == identity.Id);
    if (host?.Role != RoomRole.Host) return Results.Forbid();
    await using var lease = await roomLock.AcquireAsync(initial.Id, ct);
    var room = await repository.GetByIdAsync(initial.Id, ct);
    if (room is null) return Results.NotFound();
    var playerLimit = await GetRoomPlayerLimitAsync(entitlements, identity.Id, ct);
    try
    {
        room.SetMemberRole(host.MemberId, memberId, request.AsSpectator ? RoomRole.Spectator : RoomRole.Player, playerLimit);
        await repository.SaveAsync(room, ct);
        return Results.Ok(RoomService.ToResponse(room, $"{http.Request.Scheme}://{http.Request.Host}"));
    }
    catch (InvalidOperationException ex) { return Results.Conflict(new { error = ex.Message }); }
});
rooms.MapDelete("/{code}/members/{memberId}", async (string code, string memberId, IRoomRepository repository, IRoomLock roomLock, GuestIdentityService identities, HttpContext http, CancellationToken ct) =>
{
    var identity = await identities.ResolveAsync(http, ct);
    if (identity is null) return Results.Unauthorized();
    var initial = await repository.GetByCodeAsync(code, ct);
    if (initial is null) return Results.NotFound();
    var host = initial.Members.SingleOrDefault(x => x.IdentityId == identity.Id);
    if (host?.Role != RoomRole.Host) return Results.Forbid();
    await using var lease = await roomLock.AcquireAsync(initial.Id, ct);
    var room = await repository.GetByIdAsync(initial.Id, ct);
    if (room is null) return Results.NotFound();
    try
    {
        room.RemoveMember(host.MemberId, memberId);
        await repository.SaveAsync(room, ct);
        return Results.Ok(RoomService.ToResponse(room, $"{http.Request.Scheme}://{http.Request.Host}"));
    }
    catch (InvalidOperationException ex) { return Results.Conflict(new { error = ex.Message }); }
});
rooms.MapPut("/{code}/settings", async (string code, UpdateRoomSettingsRequest request, IRoomRepository repository, IRoomLock roomLock, GuestIdentityService identities, EntitlementService entitlements, HttpContext http, GameCatalog games, CancellationToken ct) =>
{
    var identity = await identities.ResolveAsync(http, ct);
    if (identity is null) return Results.Unauthorized();
    var initial = await repository.GetByCodeAsync(code, ct);
    if (initial is null) return Results.NotFound();
    var host = initial.Members.SingleOrDefault(x => x.IdentityId == identity.Id);
    if (host?.Role != RoomRole.Host) return Results.Forbid();
    await using var lease = await roomLock.AcquireAsync(initial.Id, ct);
    var room = await repository.GetByIdAsync(initial.Id, ct);
    if (room is null) return Results.NotFound();
    var hostParticipates = request.HostParticipatesAsPlayer ?? room.GameSetup.HostParticipatesAsPlayer;
    var allowSpectators = request.AllowSpectators ?? room.GameSetup.AllowSpectators;
    var playerCount = room.Members.Count(x => x.Role == RoomRole.Player && !x.IsBigScreen)
        + (hostParticipates && !room.Members.Single(x => x.MemberId == room.HostMemberId).IsBigScreen ? 1 : 0);
    var playerLimit = await GetRoomPlayerLimitAsync(entitlements, identity.Id, ct);
    var validation = games.ValidateSetup(room.GameSetup.GameId, room.GameSetup.PresetId ?? string.Empty,
        playerCount, hostParticipates, allowSpectators, request.Settings);
    if (!validation.IsValid) return Results.BadRequest(new { error = validation.ErrorCode });
    try
    {
        room.UpdateGameSetup(host.MemberId, room.GameSetup with
        {
            HostParticipatesAsPlayer = hostParticipates,
            AllowSpectators = allowSpectators,
            Settings = validation.NormalizedSettings
        }, playerLimit);
        await repository.SaveAsync(room, ct);
        return Results.Ok(RoomService.ToResponse(room, $"{http.Request.Scheme}://{http.Request.Host}"));
    }
    catch (InvalidOperationException ex) { return Results.Conflict(new { error = ex.Message }); }
});
rooms.MapPut("/{code}/activity", async (
    string code, UpdateRoomActivityRequest request, IRoomRepository repository, IRoomLock roomLock,
    GuestIdentityService identities, HttpContext http, RoomService service, CancellationToken ct) =>
{
    var identity = await identities.ResolveAsync(http, ct);
    if (identity is null) return Results.Unauthorized();
    var initial = await repository.GetByCodeAsync(code, ct);
    if (initial is null) return Results.NotFound();
    var host = initial.Members.SingleOrDefault(x => x.IdentityId == identity.Id);
    if (host?.Role != RoomRole.Host) return Results.Forbid();
    await using var lease = await roomLock.AcquireAsync(initial.Id, ct);
    var room = await repository.GetByIdAsync(initial.Id, ct);
    if (room is null) return Results.NotFound();
    try
    {
        await service.UpdateActivityAsync(room, host.MemberId, request, identity.Id, ct);
        await repository.SaveAsync(room, ct);
        return Results.Ok(RoomService.ToResponse(room, $"{http.Request.Scheme}://{http.Request.Host}"));
    }
    catch (ArgumentException ex) { return Results.BadRequest(new { error = ex.Message }); }
    catch (InvalidOperationException ex) { return Results.Conflict(new { error = ex.Message }); }
});
rooms.MapPost("/{code}/start", async (string code, IRoomRepository repository, GuestIdentityService identities, HttpContext http, RoomLaunchService launcher, CancellationToken ct) =>
{
    var identity = await identities.ResolveAsync(http, ct);
    if (identity is null) return Results.Unauthorized();
    var room = await repository.GetByCodeAsync(code, ct);
    var member = room?.Members.SingleOrDefault(x => x.IdentityId == identity.Id);
    if (member is null) return Results.Forbid();
    var result = await launcher.StartAsync(code, member.MemberId, ct);
    if (result.Success)
        return Results.Ok(new { status = "InGame", gameId = result.Session!.GameId, version = result.Session.Version });
    return Results.Problem(statusCode: result.StatusCode, title: result.ErrorCode);
});
rooms.MapGet("/{code}/game", async (string code, IRoomRepository repository, GuestIdentityService identities, HttpContext http, RoomLaunchService launcher, CancellationToken ct) =>
{
    var identity = await identities.ResolveAsync(http, ct);
    if (identity is null) return Results.Unauthorized();
    var room = await repository.GetByCodeAsync(code, ct);
    var member = room?.Members.SingleOrDefault(x => x.IdentityId == identity.Id);
    if (member is null) return Results.Forbid();
    var session = await launcher.GetSessionAsync(code, member.MemberId, ct);
    return session is null ? Results.NotFound() : Results.Ok(session);
});
rooms.MapPost("/{code}/commands", async (string code, SubmitGameCommandRequest request, IRoomRepository repository, GuestIdentityService identities, HttpContext http, GameCommandService commands, CancellationToken ct) =>
{
    var identity = await identities.ResolveAsync(http, ct);
    if (identity is null) return Results.Unauthorized();
    var room = await repository.GetByCodeAsync(code, ct);
    var member = room?.Members.SingleOrDefault(x => x.IdentityId == identity.Id);
    if (member is null) return Results.Forbid();
    var result = await commands.SubmitAsync(code, member.MemberId, request, ct);
    if (result.Accepted) return Results.Ok(result);
    var status = result.ErrorCode switch
    {
        "room.not_found" => 404,
        "room.not_a_player" => 403,
        "game.version_conflict" => 409,
        _ => 400
    };
    return Results.Problem(statusCode: status, title: result.ErrorCode,
        extensions: new Dictionary<string, object?> { ["currentVersion"] = result.Version });
});
rooms.MapPost("/{code}/return-to-lobby", async (string code, IRoomRepository repository, IRoomLock roomLock, GuestIdentityService identities, HttpContext http, IGameSessionRepository sessions, IGameTimerQueue timers, CancellationToken ct) =>
{
    var identity = await identities.ResolveAsync(http, ct);
    if (identity is null) return Results.Unauthorized();
    var initial = await repository.GetByCodeAsync(code, ct);
    if (initial is null) return Results.NotFound();
    var member = initial.Members.SingleOrDefault(x => x.IdentityId == identity.Id);
    if (member?.Role != RoomRole.Host) return Results.Forbid();
    var session = await sessions.GetByRoomIdAsync(initial.Id, ct);
    if (session is null)
        return Results.Conflict(new { error = "game.not_active" });
    await using var lease = await roomLock.AcquireAsync(initial.Id, ct);
    var room = await repository.GetByIdAsync(initial.Id, ct);
    if (room is null) return Results.NotFound();
    try
    {
        room.ReturnToWaiting(member.MemberId);
        await repository.SaveAsync(room, ct);
        await sessions.DeleteAsync(room.Id, ct);
        await timers.RemoveAsync(room.Id, ct);
        return Results.Ok(RoomService.ToResponse(room, $"{http.Request.Scheme}://{http.Request.Host}"));
    }
    catch (InvalidOperationException ex) { return Results.Conflict(new { error = ex.Message }); }
});
rooms.MapPost("/{code}/leave", async (string code, IRoomRepository repository, IRoomLock roomLock, GuestIdentityService identities, IGameSessionRepository sessions, IGameTimerQueue timers, IEmptyRoomCleanupQueue cleanup, IHubContext<RoomHub> hub, HttpContext http, CancellationToken ct) =>
{
    var identity = await identities.ResolveAsync(http, ct);
    if (identity is null) return Results.Unauthorized();
    var initial = await repository.GetByCodeAsync(code, ct);
    if (initial is null) return Results.NotFound();
    var initialMember = initial.Members.SingleOrDefault(x => x.IdentityId == identity.Id);
    if (initialMember is null) return Results.Forbid();

    await using var lease = await roomLock.AcquireAsync(initial.Id, ct);
    var room = await repository.GetByIdAsync(initial.Id, ct);
    if (room is null) return Results.NotFound();
    var member = room.Members.SingleOrDefault(x => x.IdentityId == identity.Id);
    if (member is null) return Results.NotFound();

    try
    {
        if (member.MemberId == room.HostMemberId)
        {
            room.Close(member.MemberId);
            await sessions.DeleteAsync(room.Id, ct);
            await timers.RemoveAsync(room.Id, ct);
            await cleanup.RemoveAsync(room.Id, ct);
            await repository.DeleteAsync(room, ct);
            await hub.Clients.Group($"room:{room.Id}").SendAsync("RoomClosed", cancellationToken: ct);
            return Results.Ok(new { closed = true });
        }

        room.Leave(member.MemberId);
        await repository.SaveAsync(room, ct);
        if (!room.Members.Any(x => x.IsConnected))
            await cleanup.ScheduleAsync(room.Id, DateTimeOffset.UtcNow.AddMinutes(1), ct);
        return Results.Ok(new { left = true });
    }
    catch (InvalidOperationException ex) { return Results.Conflict(new { error = ex.Message }); }
});

rooms.MapPost("/{code}/close", async (string code, IRoomRepository repository, IRoomLock roomLock, GuestIdentityService identities, IGameSessionRepository sessions, IGameTimerQueue timers, IEmptyRoomCleanupQueue cleanup, IHubContext<RoomHub> hub, HttpContext http, CancellationToken ct) =>
{
    var identity = await identities.ResolveAsync(http, ct);
    if (identity is null) return Results.Unauthorized();
    var initial = await repository.GetByCodeAsync(code, ct);
    if (initial is null) return Results.NotFound();
    var member = initial.Members.SingleOrDefault(x => x.IdentityId == identity.Id);
    if (member is null) return Results.Forbid();
    await using var lease = await roomLock.AcquireAsync(initial.Id, ct);
    var room = await repository.GetByIdAsync(initial.Id, ct);
    if (room is null) return Results.NotFound();
    try
    {
        room.Close(member.MemberId);
        await sessions.DeleteAsync(room.Id, ct);
        await timers.RemoveAsync(room.Id, ct);
        await cleanup.RemoveAsync(room.Id, ct);
        await repository.DeleteAsync(room, ct);
        await hub.Clients.Group($"room:{room.Id}").SendAsync("RoomClosed", cancellationToken: ct);
        return Results.Ok(new { closed = true });
    }
    catch (InvalidOperationException ex) { return Results.Conflict(new { error = ex.Message }); }
});
app.MapHub<RoomHub>("/hubs/rooms");
app.Run();

public sealed record DevBillingPlanRequest(string? PlanCode);
