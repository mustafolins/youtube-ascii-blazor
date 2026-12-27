using YoutubeAsciiBlazor.MediaWorker.Services;

var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();
builder.Services.AddControllers();

builder.Services.Configure<FfmpegWorkerOptions>(
    builder.Configuration.GetSection(FfmpegWorkerOptions.SectionName));

builder.Services.AddSingleton<IExecutableProbe, ExecutableProbe>();
builder.Services.AddSingleton<IFfmpegMediaService, FfmpegMediaService>();
builder.Services.AddSingleton<IYtDlpResolverService, YtDlpResolverService>();

builder.Services.AddHealthChecks()
    .AddCheck<FfmpegHealthCheck>("ffmpeg");

var app = builder.Build();

if (!app.Environment.IsDevelopment())
{
    app.MapHealthChecks("/health");
}

app.MapDefaultEndpoints();
app.MapControllers();

app.Run();
