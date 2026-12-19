# YouTube ASCII Studio (.NET Aspire + Blazor Server)

A real-time **.NET Aspire** + **Blazor Server** studio that streams YouTube videos, direct video URLs, and built-in procedural `ffmpeg` demos directly into crisp, live **20–30 FPS ASCII art** in the browser — complete with synchronized YouTube/direct audio playback, True Color RGB canvas rendering, retro CRT themes, Aspire Dashboard OpenTelemetry metrics, health checks, and interactive controls.

## Features

- **Live 20–30 FPS ASCII Streaming**: Real-time `ffmpeg` frame decoding piped straight into a low-allocation `Span<byte>` Rec.709 luminance converter (`ArrayPool<byte>` buffers + busy-guard frame dropping so latency never piles up).
- **Synchronized Live Audio Playback**: Streams YouTube and direct-URL audio in sync with ASCII video via a dedicated `/api/audio/{token}` server-side `ffmpeg` MP3 proxy (`audio/mpeg`), complete with live Mute/Unmute toggle, `0–100%` volume slider, `M` keyboard shortcut, seek/resume offset synchronization, and automatic browser autoplay-block recovery.
- **Zero-Diff Direct Browser Rendering**: Pushes ASCII frames over SignalR directly into `window.asciiRenderer` (`<pre>` text node for monochrome phosphor themes, DPI-scaled HTML5 `<canvas>` for True Color RGB) — bypassing Blazor DOM diffing per frame.
- **Clean `.razor` + `.razor.cs` Code-Behind Architecture**: Every Blazor page and studio component separates declarative Razor markup (`.razor`) from C# logic in partial code-behind classes (`.razor.cs`).
- **YouTube, Direct URL & Instant Demo Modes**:
  - Paste any YouTube URL (`watch?v=`, `youtu.be/`, `shorts/`, `embed/`, `live/`, `m.youtube.com`) or 11-character video ID (resolved via `YoutubeExplode`, with automatic `yt-dlp` fallback when installed).
  - Paste any direct HTTP/HTTPS video stream URL.
  - One-click built-in `ffmpeg` `lavfi` demos (`SMPTE Motion Test`, `Mandelbrot Zoom`, `Game of Life`, `RGB Color Waves`) that work offline with zero setup.
- **5 Character Ramps**: `Standard` (` .:-=+*#%@`), `Detailed` (70-character classic ramp), `Blocks` (` ░▒▓█`), `Matrix` (` .:01`), and `Minimal` (` .+*#`).
- **5 Themes & 4 Background Modes**: `Phosphor Green`, `Amber CRT`, `Classic White`, `Light Paper` (dark ink on warm cream), and `True Color RGB` (`<canvas>`), plus live **Background Mode** switching (`Backlight` smooth glow, `Cell Tint` ANSI blocks, `Ambient` EMA scene hue, or `Terminal` dark), tunable `Backlight` strength (`0–100%`), perceptual gamma/chroma lift, opt-in CRT scanlines, live contrast (`0.5–2.5`), invert, column width (`40–200`), and target FPS (`5–30`).
- **Live Telemetry HUD & Export**: Real-time Actual vs Target FPS, grid resolution, conversion latency (ms), frames rendered/dropped, seek bar (for VODs with duration), copy-frame to clipboard, and `.txt` frame download.
- **Zero-Leak Process Lifecycle**: Pausing stops both video and audio `ffmpeg` processes immediately (0% CPU) while preserving playback position; seeking, stopping, or disconnecting guarantees process-tree termination.

## Prerequisites

- **[.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)**
- **[Aspire CLI](https://aspire.dev/)** (`dotnet tool install -g Aspire.Cli` or `curl -sSL https://aspire.dev/install.sh | bash`)
- **[ffmpeg](https://ffmpeg.org/)** installed and available on `PATH`
- **Optional: [yt-dlp](https://github.com/yt-dlp/yt-dlp)** on `PATH` as an automatic fallback if YouTube changes stream signatures

Verify tools are available:

```bash
dotnet --version
aspire --version
ffmpeg -version
```

## Quick Start (Aspire)

Launch the full Aspire AppHost + Dashboard + Blazor Server app:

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

Open the Aspire Dashboard URL printed in the terminal to view live logs, `/health` status (including `ffmpeg` availability), and real-time OpenTelemetry ASCII metrics (`ascii.frames.rendered`, `ascii.frames.dropped`, `ascii.frame.conversion_ms`), and click the `webfrontend` endpoint to open the ASCII Studio.

You can also run the Blazor Server project standalone:

```bash
dotnet run --project src/YoutubeAsciiBlazor
```

Run the automated unit & real `ffmpeg` integration test suite:

```bash
dotnet test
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
YouTubeVideoSourceResolver   (YoutubeExplode -> yt-dlp fallback -> DirectUrl / DemoLavfi)
        │  VideoInfo (video stream + optional audio stream URL)
        ├──────────────────────────────────────────────────────┐
        ▼                                                      ▼
FfmpegFrameStream            (ffmpeg -re raw rgb24 pipe)  AudioStreamRegistry + GET /api/audio/{token}
        │  IAsyncEnumerable<RawVideoFrame>                     │  ffmpeg MP3 pipe (audio/mpeg, ?t=offset)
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
- `src/YoutubeAsciiBlazor.AppHost/` — .NET Aspire AppHost (`Aspire.AppHost.Sdk`) orchestrating `webfrontend` with external HTTP endpoints and `/health` checks
- `src/YoutubeAsciiBlazor.ServiceDefaults/` — shared Aspire defaults (OpenTelemetry tracing/metrics/logging, health checks, service discovery, HTTP resilience)
- `src/YoutubeAsciiBlazor/Models/AsciiModels.cs` — immutable records & enums (`AsciiRenderOptions`, `VideoInfo` with `AudioStreamUrl`/`HasAudio`, `AsciiFrame`, `StreamTelemetry`, `DemoPreset`)
- `src/YoutubeAsciiBlazor/Services/` — `AsciiConverter`, `YouTubeVideoSourceResolver`, `FfmpegFrameStream`, `AudioStreamRegistry`, `AsciiPlaybackSession` (with `YoutubeAsciiBlazor` OTel metrics)
- `src/YoutubeAsciiBlazor/Program.cs` — Blazor Server host, DI registration, Aspire health checks, and `GET /api/audio/{token}` streaming proxy endpoint
- `src/YoutubeAsciiBlazor/Components/Pages/` — `Home.razor` + `Home.razor.cs` code-behind orchestrating playback, HUD updates, and audio sync
- `src/YoutubeAsciiBlazor/Components/Studio/` — `.razor` + `.razor.cs` code-behind component pairs (`UrlSourceBar`, `AsciiViewport`, `StreamHud`, `ControlDeck`)
- `src/YoutubeAsciiBlazor/wwwroot/js/asciiRenderer.js` — high-FPS `<pre>` & `<canvas>` renderer, `window.asciiAudio` controller, and keyboard shortcuts (`Space`, `M`, `F`, `C`)
- `tests/YoutubeAsciiBlazor.Tests/` — xUnit unit tests (`AudioStreamRegistryTests`, `VideoSourceResolverTests`, `AsciiConverterTests`) and live `ffmpeg` integration tests

## Pushing to a Fresh GitHub Repository

From inside the `youtube-ascii-blazor` directory:

```bash
cd /home/mustafolins/Documents/GitHub/youtube-ascii-blazor
git add .
git commit -m "Initial commit: YouTube ASCII Studio in Blazor Server"
git branch -M main
git remote add origin https://github.com/<your-username>/youtube-ascii-blazor.git
git push -u origin main
```

*(If you use the GitHub CLI, you can create and push in one step after committing: `gh repo create youtube-ascii-blazor --public --source=. --remote=origin --push`.)*
