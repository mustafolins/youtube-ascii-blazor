var builder = DistributedApplication.CreateBuilder(args);

var mediaWorker = builder.AddDockerfile("mediaworker", "..", "YoutubeAsciiBlazor.MediaWorker/Dockerfile")
    .WithHttpEndpoint(targetPort: 8080, env: "ASPNETCORE_HTTP_PORTS")
    .WithHttpHealthCheck("/health")
    .WithOtlpExporter()
    .WithLifetime(ContainerLifetime.Persistent);

builder.AddProject<Projects.YoutubeAsciiBlazor>("webfrontend")
    .WithExternalHttpEndpoints()
    .WithHttpHealthCheck("/health")
    .WithReference(mediaWorker.GetEndpoint("http"))
    .WaitFor(mediaWorker);

builder.Build().Run();
