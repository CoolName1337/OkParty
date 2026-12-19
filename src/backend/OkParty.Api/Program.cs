using Npgsql;
using OkParty.Api.Games;
using OkParty.Api.Identity;
using OkParty.Api.Infrastructure;
using OkParty.Api.Rooms;
using OkParty.Contracts.Games;
using OkParty.Domain.Rooms;
using OkParty.Games.Alias;
using Prometheus;
using StackExchange.Redis;

var builder = WebApplication.CreateBuilder(args);
var redisConnection = builder.Configuration.GetConnectionString("Redis") ?? "localhost:6379,abortConnect=false";
var postgresConnection = builder.Configuration.GetConnectionString("Postgres")
    ?? "Host=localhost;Port=5432;Database=okparty;Username=okparty;Password=okparty";

builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgresConnection));
builder.Services.AddSingleton<IConnectionMultiplexer>(_ => ConnectionMultiplexer.Connect(redisConnection));
builder.Services.AddHealthChecks()
    .AddCheck<RedisHealthCheck>("redis")
    .AddCheck<PostgresHealthCheck>("postgres");
builder.Services.AddSignalR().AddStackExchangeRedis(redisConnection);
builder.Services.AddSingleton<AliasGameModule>();
builder.Services.AddSingleton<IGameModule>(sp => sp.GetRequiredService<AliasGameModule>());
builder.Services.AddSingleton<IGameDefinition>(sp => sp.GetRequiredService<AliasGameModule>());
builder.Services.AddSingleton<IGamePresetProvider>(sp => sp.GetRequiredService<AliasGameModule>());
builder.Services.AddSingleton<GameCatalog>();
builder.Services.AddSingleton<IRoomRepository, PostgresRoomRepository>();
builder.Services.AddSingleton<IGameSessionRepository, PostgresGameSessionRepository>();
builder.Services.AddSingleton<IGameTimerQueue, RedisGameTimerQueue>();
builder.Services.AddSingleton<IRoomLock, RedisRoomLock>();
builder.Services.AddSingleton<IRoomLaunchCommitter, PostgresRoomLaunchCommitter>();
builder.Services.AddSingleton<GuestIdentityService>();
builder.Services.AddSingleton<RoomService>();
builder.Services.AddSingleton<RoomLaunchService>();
builder.Services.AddSingleton<GameCommandService>();
builder.Services.AddHostedService<PostgresOutboxRelayWorker>();
builder.Services.AddHostedService<GameEventOutboxWorker>();
builder.Services.AddHostedService<GameTimerWorker>();

var app = builder.Build();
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

var rooms = app.MapGroup("/api/v1/rooms");
rooms.MapPost("/", async (CreateRoomRequest request, RoomService service, GuestIdentityService identities, HttpContext http, CancellationToken ct) =>
{
    try
    {
        var identity = await identities.GetOrCreateAsync(http, ct);
        var room = await service.CreateAsync(request, identity, ct);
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
rooms.MapGet("/{code}/me", async (string code, IRoomRepository repository, GuestIdentityService identities, HttpContext http, CancellationToken ct) =>
{
    var identity = await identities.ResolveAsync(http, ct);
    if (identity is null) return Results.Unauthorized();
    var room = await repository.GetByCodeAsync(code, ct);
    if (room is null) return Results.NotFound();
    var member = room.Members.SingleOrDefault(x => x.IdentityId == identity.Id);
    if (member is null) return Results.NotFound();
    var response = new RoomMemberResponse(member.MemberId, member.DisplayName, member.Role.ToString(), member.IsConnected);
    return Results.Ok(new { member = response, room = RoomService.ToResponse(room, $"{http.Request.Scheme}://{http.Request.Host}") });
});
rooms.MapPost("/{code}/members", async (string code, JoinRoomRequest request, IRoomRepository repository, IRoomLock roomLock, GuestIdentityService identities, HttpContext http, CancellationToken ct) =>
{
    var identity = await identities.GetOrCreateAsync(http, ct);
    var initial = await repository.GetByCodeAsync(code, ct);
    if (initial is null) return Results.NotFound();
    await using var lease = await roomLock.AcquireAsync(initial.Id, ct);
    var room = await repository.GetByIdAsync(initial.Id, ct);
    if (room is null) return Results.NotFound();
    try
    {
        var member = room.AddMember(Guid.NewGuid().ToString("N"), request.DisplayName,
            request.AsSpectator ? RoomRole.Spectator : RoomRole.Player, DateTimeOffset.UtcNow, identity.Id);
        await repository.SaveAsync(room, ct);
        return Results.Ok(new { member = new RoomMemberResponse(member.MemberId, member.DisplayName, member.Role.ToString(), member.IsConnected), room = RoomService.ToResponse(room, $"{http.Request.Scheme}://{http.Request.Host}") });
    }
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
rooms.MapPost("/{code}/close", async (string code, IRoomRepository repository, IRoomLock roomLock, GuestIdentityService identities, HttpContext http, CancellationToken ct) =>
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
        await repository.SaveAsync(room, ct);
        return Results.Ok(new { status = room.Status.ToString() });
    }
    catch (InvalidOperationException ex) { return Results.Conflict(new { error = ex.Message }); }
});
app.MapHub<RoomHub>("/hubs/rooms");
app.Run();
