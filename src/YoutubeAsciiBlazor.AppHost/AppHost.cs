var builder = DistributedApplication.CreateBuilder(args);

var frameCache = builder.AddRedis("framecache");

var mediaWorker = builder.AddDockerfile("mediaworker", "..", "YoutubeAsciiBlazor.MediaWorker/Dockerfile")
    .WithHttpEndpoint(targetPort: 8080, env: "ASPNETCORE_HTTP_PORTS")
    .WithHttpHealthCheck("/health")
    .WithOtlpExporter();

var searchApi = builder.AddProject<Projects.YoutubeAsciiBlazor_SearchApi>("searchapi")
    .WithHttpHealthCheck("/health");

builder.AddProject<Projects.YoutubeAsciiBlazor>("webfrontend")
    .WithExternalHttpEndpoints()
    .WithHttpHealthCheck("/health")
    .WithReference(frameCache)
    .WithReference(mediaWorker.GetEndpoint("http"))
    .WithReference(searchApi)
    .WaitFor(frameCache)
    .WaitFor(mediaWorker)
    .WaitFor(searchApi);

builder.Build().Run();
