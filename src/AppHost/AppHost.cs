// Dev only: the Api and its PostgreSQL, started together.
IDistributedApplicationBuilder builder = DistributedApplication.CreateBuilder(args);

IResourceBuilder<PostgresDatabaseResource> database = builder.AddPostgres("postgres").AddDatabase("interlinea");

builder.AddProject<Projects.Api>("api")
    .WithReference(database)
    .WaitFor(database);

await builder.Build().RunAsync();
