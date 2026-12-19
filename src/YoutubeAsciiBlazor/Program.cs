using Microsoft.Extensions.Diagnostics.HealthChecks;
using YoutubeAsciiBlazor.Components;
using YoutubeAsciiBlazor.Services;

var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

builder.Services.AddSignalR(options =>
{
    options.MaximumReceiveMessageSize = 512 * 1024;
});

builder.Services.AddSingleton<IAsciiConverter, AsciiConverter>();
builder.Services.AddSingleton<IVideoSourceResolver, YouTubeVideoSourceResolver>();
builder.Services.AddSingleton<IFfmpegFrameStream, FfmpegFrameStream>();
builder.Services.AddScoped<IAsciiPlaybackSession, AsciiPlaybackSession>();

builder.Services.AddHealthChecks()
    .AddAsyncCheck("ffmpeg", async ct =>
    {
        var ffmpeg = new FfmpegFrameStream();
        return await ffmpeg.IsFfmpegAvailableAsync(ct)
            ? HealthCheckResult.Healthy("ffmpeg is available on PATH.")
            : HealthCheckResult.Degraded("ffmpeg was not found on PATH.");
    });

var app = builder.Build();

app.MapDefaultEndpoints();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    app.UseHsts();
}

app.UseAntiforgery();

app.MapStaticAssets();
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.Run();
