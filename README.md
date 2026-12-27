# YouTube ASCII Studio (.NET Aspire + Blazor Server)

A real-time **.NET Aspire** + **Blazor Server** studio that streams YouTube videos, direct video URLs, and built-in procedural `ffmpeg` demos directly into crisp, live **20–30 FPS ASCII art** in the browser — complete with synchronized YouTube/direct audio playback, True Color RGB canvas rendering, retro CRT themes, Aspire Dashboard OpenTelemetry metrics, health checks, and interactive controls.

## Features

- **Live 20–30 FPS ASCII Streaming**: Real-time `ffmpeg` frame decoding piped straight into a low-allocation `Span<byte>` Rec.709 luminance converter (`ArrayPool<byte>` buffers + busy-guard frame dropping so latency never piles up).
- **Synchronized Live Audio Playback**: Streams YouTube and direct-URL audio in sync with ASCII video via a dedicated `/api/audio/{token}` server-side `ffmpeg` MP3 proxy (`audio/mpeg`), complete with live Mute/Unmute toggle, `0–100%` volume slider, `M` keyboard shortcut, seek/resume offset synchronization, and automatic browser autoplay-block recovery.
- **Zero-Diff Direct Browser Rendering**: Pushes ASCII frames over SignalR directly into `window.asciiRenderer` (`<pre>` text node for monochrome phosphor themes, DPI-scaled HTML5 `<canvas>` for True Color RGB) — bypassing Blazor DOM diffing per frame.
- **Clean `.razor` + `.razor.cs` Code-Behind Architecture**: Every Blazor page and studio component separates declarative Razor markup (`.razor`) from C# logic in partial code-behind classes (`.razor.cs`).
- **YouTube Search, Direct URL & Instant Demo Modes**:
  - Type any YouTube search query directly in the omnibox (e.g., `synthwave mix`, `bad apple`, or explicit `ytsearch:` / `search:` / `? ` prefix) to search via the Aspire `searchapi` sidecar (`YoutubeExplode`) and auto-play the top playable result (with full structured search results preserved in the API & ViewModel for a future results list UI).
  - Paste any YouTube URL (`watch?v=`, `youtu.be/`, `shorts/`, `embed/`, `live/`, `m.youtube.com`) or 11-character video ID (resolved via `YoutubeExplode`, with automatic containerized `yt-dlp` fallback via the Aspire `mediaworker` sidecar).
  - Paste any direct HTTP/HTTPS video stream URL.
  - One-click built-in `ffmpeg` `lavfi` demos (`SMPTE Motion Test`, `Mandelbrot Zoom`, `Game of Life`, `RGB Color Waves`) that work offline with zero setup.
- **5 Character Ramps**: `Standard` (` .:-=+*#%@`), `Detailed` (70-character classic ramp), `Blocks` (` ░▒▓█`), `Matrix` (` .:01`), and `Minimal` (` .+*#`).
- **5 Themes & 4 Background Modes**: `Phosphor Green`, `Amber CRT`, `Classic White`, `Light Paper` (dark ink on warm cream), and `True Color RGB` (`<canvas>`), plus live **Background Mode** switching (`Backlight` smooth glow, `Cell Tint` ANSI blocks, `Ambient` EMA scene hue, or `Terminal` dark), tunable `Backlight` strength (`0–100%`), perceptual gamma/chroma lift, opt-in CRT scanlines, live contrast (`0.5–2.5`), invert, column width (`40–200`), and target FPS (`5–30`).
- **Live Telemetry HUD & Export**: Real-time Actual vs Target FPS, grid resolution, conversion latency (ms), frames rendered/dropped, seek bar (for VODs with duration), copy-frame to clipboard, and `.txt` frame download.
- **Zero-Leak Process Lifecycle**: Pausing stops both video and audio `ffmpeg` processes immediately (0% CPU) while preserving playback position; seeking, stopping, or disconnecting guarantees process-tree termination.

## Prerequisites

- **[.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)**
- **[Aspire CLI](https://aspire.dev/)** (`dotnet tool install -g Aspire.Cli` or `curl -sSL https://aspire.dev/install.sh | bash`)
- **[Docker](https://www.docker.com/) or [Podman](https://podman.io/)** — Aspire builds and runs the containerized `mediaworker` sidecar with `ffmpeg` and `yt-dlp` pre-installed, so **no local `ffmpeg` or `yt-dlp` install is required**.
- **[Node.js](https://nodejs.org/)** *(optional, for JavaScript unit tests)* — required to run the Jest test suite via `npm test`.

Verify tools are available:

```bash
dotnet --version
aspire --version
```

## Quick Start (Aspire)

This application is strictly Aspire-orchestrated (`webfrontend` delegates media transcoding to the containerized `mediaworker` sidecar and YouTube search to the `searchapi` sidecar). Launch the full Aspire AppHost + Dashboard + services:

```bash
aspire run
```

Or manage it in the background with the Aspire CLI:

```bash
aspire start
aspire wait webfrontend
aspire describe
aspire stop
```

Open the Aspire Dashboard URL printed in the terminal to view live logs, `/health` status (including `mediaworker` FFmpeg and `searchapi` availability), and real-time OpenTelemetry ASCII metrics (`ascii.frames.rendered`, `ascii.frames.dropped`, `ascii.frame.conversion_ms`), and click the `webfrontend` endpoint to open the ASCII Studio.

### Running Tests

Run the .NET xUnit test suite:

```bash
dotnet test
```

Run the JavaScript Jest unit test suite from the repository root:

```bash
npm install
npm test
```

Or run with coverage reporting:

```bash
npm run test:coverage
```

## Keyboard Shortcuts

Shortcuts work whenever focus is outside text inputs/selects:

| Key | Action |
| --- | --- |
| `Space` | Play / Pause stream (video + audio) |
| `M` | Mute / Unmute audio |
| `F` | Toggle fullscreen viewport |
| `C` | Copy current ASCII frame to clipboard |

## Architecture Overview

```text
YouTube URL / Direct URL / demo://*
        │
        ▼
YouTubeVideoSourceResolver   (YoutubeExplode -> mediaworker yt-dlp -> DirectUrl / DemoLavfi)
        │  VideoInfo (video stream + optional audio stream URL)
        ├──────────────────────────────────────────────────────┐
        ▼                                                      ▼
RemoteMediaFrameStream       (mediaworker /frames rgb24)  AudioStreamRegistry + GET /api/audio/{token}
        │  IAsyncEnumerable<RawVideoFrame>                     │  RemoteAudioTranscoder -> mediaworker /audio (MP3)
        ▼                                                      ▼
AsciiConverter               (Span Rec.709 luma, 5 ramps) window.asciiAudio (<audio> volume/mute/seek sync)
        │  AsciiFrame
        ▼
AsciiPlaybackSession         (Scoped per Blazor circuit, non-blocking busy-guard, 250ms HUD telemetry)
        │  SignalR JS Interop (zero per-frame StateHasChanged)
        ▼
window.asciiRenderer         (<pre> direct textContent for Mono | <canvas> DPR grid for True Color RGB)
```

### Project Layout

- `aspire.config.json` — Aspire CLI AppHost configuration pointing to `src/YoutubeAsciiBlazor.AppHost`
- `src/YoutubeAsciiBlazor.AppHost/` — .NET Aspire AppHost (`Aspire.AppHost.Sdk`) orchestrating the containerized `mediaworker` sidecar (`AddDockerfile`), the .NET `searchapi` sidecar (`AddProject`), and `webfrontend` with service discovery, `/health` checks, and OTLP telemetry
- `src/YoutubeAsciiBlazor.MediaWorker/` — Alpine .NET 10 container microservice with `ffmpeg` and `yt-dlp` baked in (`POST /frames`, `POST /audio`, `POST /resolve/ytdlp`, `GET /health`)
- `src/YoutubeAsciiBlazor.SearchApi/` — pure .NET 10 Aspire search sidecar powered by `YoutubeExplode` (`GET /api/v1/search`, `GET /health`) returning normalized, future-proof search result payloads with caching, concurrency throttling, and RFC 9457 `ProblemDetails` errors
- `src/YoutubeAsciiBlazor.ServiceDefaults/` — shared Aspire defaults (OpenTelemetry tracing/metrics/logging, health checks, service discovery, HTTP resilience)
- `src/YoutubeAsciiBlazor/Models/AsciiModels.cs` — immutable records & enums (`AsciiRenderOptions`, `VideoInfo` with `AudioStreamUrl`/`HasAudio`, `AsciiFrame`, `StreamTelemetry`, `DemoPreset`)
- `src/YoutubeAsciiBlazor/Services/` — `AsciiConverter`, `YouTubeVideoSourceResolver`, `RemoteMediaFrameStream`/`RemoteAudioTranscoder` (Aspire `mediaworker` sidecar clients), `RemoteYouTubeSearchClient` (Aspire `searchapi` sidecar client), `SourceInputClassifier`, `AudioStreamRegistry`, `AsciiPlaybackSession`, `YouTubeSampleCatalog`, `IStudioBrowserInterop`/`StudioBrowserInterop`
- `src/YoutubeAsciiBlazor/ViewModels/` — MVVM presentation layer (`ViewModelBase`, scoped `StudioViewModel`, `SourceBarViewModel`, `ViewportViewModel`, `StreamHudViewModel`, `ControlDeckViewModel`) decoupling UI state, derived display properties, audio-generation sync, and commands from Razor views
- `src/YoutubeAsciiBlazor/Program.cs` — Blazor Server host, Aspire service discovery & DI registration, health checks, and `GET /api/audio/{token}` streaming proxy endpoint
- `src/YoutubeAsciiBlazor/Components/Pages/` — thin `Home.razor` + `Home.razor.cs` view binding to `StudioViewModel`
- `src/YoutubeAsciiBlazor/Components/Studio/` — thin `.razor` + `.razor.cs` views (`UrlSourceBar`, `AsciiViewport`, `StreamHud`, `ControlDeck`) bound to their respective child ViewModels
- `src/YoutubeAsciiBlazor/wwwroot/js/` — modular browser rendering, audio, and shortcut scripts (`asciiCore.js`, `asciiGlyphAtlas.js`, `asciiWebGLRenderer.js`, `asciiCanvas2DRenderer.js`, `asciiMonoRenderer.js`, `asciiBrowserUtils.js`, `asciiAudio.js`, `asciiRenderer.js`)
- `tests/YoutubeAsciiBlazor.Tests/` — xUnit unit tests (`StudioViewModelsTests`, `AudioStreamRegistryTests`, `VideoSourceResolverTests`, `AsciiConverterTests`, `YouTubeSampleCatalogTests`, `SourceInputClassifierTests`, `RemoteMediaWorkerClientTests`, `RemoteYouTubeSearchClientTests`, `MediaWorkerTests`, `SearchApiTests`)
- `tests/js/` — Jest unit tests covering all browser JavaScript modules under `src/YoutubeAsciiBlazor/wwwroot/js/`

## License

This project is licensed under the [MIT License](LICENSE).
