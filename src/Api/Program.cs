using Api;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);
builder.AddInterlineaApi();

WebApplication app = builder.Build();
await app.MigrateAsync();
app.UseInterlineaApi();

await app.RunAsync();
