using Api.Persistence;
using Microsoft.EntityFrameworkCore;
using ServiceDefaults;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults();
builder.Services.AddOpenApi();
builder.Services.AddDbContext<InterlineaDbContext>(options =>
    options.UseNpgsql(builder.Configuration.GetConnectionString("interlinea")));

WebApplication app = builder.Build();

// One Api instance owns the schema: it brings the base up to date before serving.
await using (AsyncServiceScope scope = app.Services.CreateAsyncScope())
    await scope.ServiceProvider.GetRequiredService<InterlineaDbContext>().Database.MigrateAsync();

app.MapOpenApi();
app.UseSwaggerUI(options => options.SwaggerEndpoint("/openapi/v1.json", "Interlinea"));
app.MapDefaultEndpoints();

await app.RunAsync();
