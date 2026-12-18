using OkParty.Games.Alias;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddHealthChecks();
builder.Services.AddSignalR();
builder.Services.AddSingleton<AliasGameModule>();

var app = builder.Build();

app.MapGet("/", () => Results.Ok(new { name = "OkParty API", status = "running", apiVersion = "v1" }));
app.MapHealthChecks("/health/live");
app.MapHealthChecks("/health/ready");
app.MapGet("/api/v1/games", (AliasGameModule alias) => Results.Ok(new[]
{
    new { id = alias.GameId, contractVersion = alias.ContractVersion, status = "available" }
}));

app.Run();
