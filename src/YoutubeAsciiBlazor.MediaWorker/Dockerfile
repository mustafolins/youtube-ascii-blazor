FROM mcr.microsoft.com/dotnet/sdk:10.0-alpine AS build
WORKDIR /src

# Restore using only project files first for optimal layer caching
COPY YoutubeAsciiBlazor.ServiceDefaults/YoutubeAsciiBlazor.ServiceDefaults.csproj YoutubeAsciiBlazor.ServiceDefaults/
COPY YoutubeAsciiBlazor.MediaWorker/YoutubeAsciiBlazor.MediaWorker.csproj YoutubeAsciiBlazor.MediaWorker/
RUN dotnet restore YoutubeAsciiBlazor.MediaWorker/YoutubeAsciiBlazor.MediaWorker.csproj

# Copy source and publish
COPY YoutubeAsciiBlazor.ServiceDefaults/ YoutubeAsciiBlazor.ServiceDefaults/
COPY YoutubeAsciiBlazor.MediaWorker/ YoutubeAsciiBlazor.MediaWorker/
RUN dotnet publish YoutubeAsciiBlazor.MediaWorker/YoutubeAsciiBlazor.MediaWorker.csproj \
    -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0-alpine AS final
WORKDIR /app

# Install FFmpeg (with lavfi + libmp3lame) and yt-dlp inside the worker container
RUN apk add --no-cache ffmpeg yt-dlp

ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080

COPY --from=build /app/publish .
ENTRYPOINT ["dotnet", "YoutubeAsciiBlazor.MediaWorker.dll"]
