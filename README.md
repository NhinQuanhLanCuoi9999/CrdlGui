# CrdlGui

A Windows desktop GUI (WPF, .NET 10) for the [`pr/cli-support` fork](https://github.com/NhinQuanhLanCuoi9999/crunchyroll-downloader/tree/pr/cli-support) of [`crunchyroll-downloader`](https://github.com/CuteTenshii/crunchyroll-downloader), with built-in **English** and **Vietnamese (`EN | VI`)** language switching.

<details>
<summary><strong>Tiếng Việt</strong></summary>

**CrdlGui** là giao diện desktop Windows (WPF, .NET 10) dành cho nhánh [`pr/cli-support`](https://github.com/NhinQuanhLanCuoi9999/crunchyroll-downloader/tree/pr/cli-support) của bản fork [`crunchyroll-downloader`](https://github.com/NhinQuanhLanCuoi9999/crunchyroll-downloader/tree/pr/cli-support) (gốc từ [`CuteTenshii/crunchyroll-downloader`](https://github.com/CuteTenshii/crunchyroll-downloader)), hỗ trợ chuyển đổi trực tiếp giữa **Tiếng Anh** và **Tiếng Việt** (`EN | VI`).

> **Lưu ý:** Cần dùng `crdl.exe` build từ nhánh [`pr/cli-support`](https://github.com/NhinQuanhLanCuoi9999/crunchyroll-downloader/tree/pr/cli-support) (đang chờ gộp ở [PR #86](https://github.com/CuteTenshii/crunchyroll-downloader/pull/86)); bản phát hành gốc hiện chưa có các cờ CLI này nên sẽ báo lỗi.

- Lưu cookie `etp_rt` mã hoá cục bộ qua Windows DPAPI và kiểm tra trạng thái tài khoản / Premium.
- Kiểm tra tệp Widevine `.wvd` ngoại tuyến và tuỳ chọn kiểm tra license theo yêu cầu.
- Tìm kiếm series hoặc dán trực tiếp URL `/series/` và `/watch/`.
- Chọn từng tập theo từng season, nhận diện tập đã tải trên đĩa và tải tuần tự nhiều season.
- Chọn track Audio, Phụ đề, CC, chất lượng video/audio và thời gian chờ giữa các tập.
- Xem log tiến trình trực tiếp và dọn tệp tạm.

</details>

## Screenshots

![CrdlGui English UI](docs/screenshot-en.png)

<details>
<summary>Vietnamese UI (Giao diện Tiếng Việt)</summary>

![CrdlGui Vietnamese UI](docs/screenshot-vi.png)

</details>

## Features

- **English & Vietnamese UI:** Switch between `EN` and `VI` directly in the header bar without restarting; your choice is saved automatically.
- **Account & Cookie Handling:** Stores your `etp_rt` cookie encrypted locally with Windows DPAPI, verifies account/Premium status, and masks the cookie in console logs.
- **Widevine `.wvd` Checks:** Inspects `.wvd` device metadata offline, with an optional on-demand live license test.
- **Series Search & URL Input:** Search Crunchyroll directly or paste a `/series/` or `/watch/` URL.
- **Per-Season Selection & Multi-Season Queue:** Check individual episodes or use `All`, `Missing`, `None`, and `Refresh`. Selections are remembered per season and downloaded sequentially with a configurable delay.
- **Already-Downloaded Detection:** Detects existing `.mkv` files in the output directory matching `crdl`'s naming convention.
- **Track & Quality Controls:** Select video quality (`1080p`–`360p`), audio quality (`192k`–`96k`), and Audio / Subtitle / Closed Caption languages, with warnings for multi-dub stream limits and non-Premium accounts.
- **Live Output & Temp Cleanup:** View live progress output, cancel active runs cleanly, and clean up leftover temporary files.

## Requirements

- **OS:** Windows 10 / 11 (x64)
- **Backend (`crdl.exe`):** Build from the [`pr/cli-support`](https://github.com/NhinQuanhLanCuoi9999/crunchyroll-downloader/tree/pr/cli-support) branch of [`NhinQuanhLanCuoi9999/crunchyroll-downloader`](https://github.com/NhinQuanhLanCuoi9999/crunchyroll-downloader/tree/pr/cli-support), which adds `--json-progress`, `--check`, `--check-auth`, `--check-license`, `--search`, `--list`, and `--wvd` (proposed upstream in [PR #86](https://github.com/CuteTenshii/crunchyroll-downloader/pull/86)). Stock upstream releases of `CuteTenshii/crunchyroll-downloader` do **not** work until PR #86 is merged.
- **FFmpeg:** Required by `crdl.exe` for muxing
- **Widevine device:** Your own `.wvd` file (or `client_id.bin` / `private_key.pem`)
- **Crunchyroll account:** An active Crunchyroll Premium `etp_rt` cookie

To build a compatible `crdl.exe` from the fork (requires [Go 1.25+](https://go.dev/dl/)):

```powershell
git clone -b pr/cli-support https://github.com/NhinQuanhLanCuoi9999/crunchyroll-downloader.git
cd crunchyroll-downloader
go build -o crdl.exe .
```

Place `crdl.exe` next to `CrdlGui.exe` (or in a parent directory) so `CrdlGui` detects it automatically on startup.

## Download

Prebuilt Windows binaries are available on the [Releases](https://github.com/NhinQuanhLanCuoi9999/CrdlGui/releases) page:

- **`CrdlGui-*-win-x64-standalone.zip`** — Self-contained build (no .NET installation required).
- **`CrdlGui-*-win-x64-net10.zip`** — Lightweight build requiring the [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0).

## Build from Source

Requires the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) on Windows:

```powershell
# Build
dotnet build CrdlGui.csproj -c Release

# Run
dotnet run --project CrdlGui.csproj

# Publish standalone executable
dotnet publish CrdlGui.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true
```

## Local Data

All local state is stored under `%LocalAppData%\CrdlGui\`:

- `cookie.bin` — Your `etp_rt` cookie, encrypted for the current Windows user via DPAPI.
- `settings.json` — Saved UI preferences (paths, quality, delay, language).
- `crash.log` — Unhandled exception logs, if an unexpected error occurs.

## Credits

- **[CuteTenshii / crunchyroll-downloader](https://github.com/CuteTenshii/crunchyroll-downloader)** (MIT License) — Original core CLI downloader (`crdl`) that powers all authentication, catalog lookup, DRM decryption, and downloading. `CrdlGui` targets the [`pr/cli-support` fork](https://github.com/NhinQuanhLanCuoi9999/crunchyroll-downloader/tree/pr/cli-support) ([PR #86](https://github.com/CuteTenshii/crunchyroll-downloader/pull/86)) for structured CLI inspection, search, listing, and JSON progress.
- **[FFmpeg](https://ffmpeg.org/)** — Media muxing backend used by `crdl`.
- **[.NET & WPF](https://dotnet.microsoft.com/)** — Windows desktop UI framework.

## Disclaimer

This project is intended for personal and educational use only. You are responsible for complying with Crunchyroll's Terms of Service and applicable laws. This repository does **not** include `crdl.exe`, `ffmpeg`, Widevine device files (`.wvd`), credentials, or copyrighted media.
