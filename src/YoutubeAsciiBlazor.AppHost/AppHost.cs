var builder = DistributedApplication.CreateBuilder(args);

builder.AddProject<Projects.YoutubeAsciiBlazor>("webfrontend")
    .WithExternalHttpEndpoints()
    .WithHttpHealthCheck("/health");

builder.Build().Run();
