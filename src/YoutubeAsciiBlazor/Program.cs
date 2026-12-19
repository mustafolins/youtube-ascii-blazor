using YoutubeAsciiBlazor.Components;
using YoutubeAsciiBlazor.Services;

var builder = WebApplication.CreateBuilder(args);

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

var app = builder.Build();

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
