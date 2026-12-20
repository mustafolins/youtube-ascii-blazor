using YoutubeAsciiBlazor.SearchApi.Services;

var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();
builder.Services.AddControllers();
builder.Services.AddProblemDetails();
builder.Services.AddMemoryCache();
builder.Services.AddSingleton<ISearchService, YoutubeExplodeSearchService>();

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.MapDefaultEndpoints();
}
else
{
    app.MapHealthChecks("/health");
}

app.MapControllers();

app.Run();
