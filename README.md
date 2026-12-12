# CrdlGui

A Windows desktop GUI (WPF, .NET 10) for [`crunchyroll-downloader`](https://github.com/CuteTenshii/crunchyroll-downloader), with built-in **English** and **Vietnamese (`EN | VI`)** language switching.

`CrdlGui` uses a **Hybrid architecture** and works out-of-the-box with **both** stock [`CuteTenshii/crunchyroll-downloader`](https://github.com/CuteTenshii/crunchyroll-downloader) releases (`1.6.0` and `master`) **and** the [`pr/cli-support` fork](https://github.com/NhinQuanhLanCuoi9999/crunchyroll-downloader/tree/pr/cli-support) ([PR #86](https://github.com/CuteTenshii/crunchyroll-downloader/pull/86), recommended).

<details>
<summary><strong>Tiếng Việt</strong></summary>

**CrdlGui** là giao diện desktop Windows (WPF, .NET 10) dành cho [`crunchyroll-downloader`](https://github.com/CuteTenshii/crunchyroll-downloader), hỗ trợ chuyển đổi trực tiếp giữa **Tiếng Anh** và **Tiếng Việt** (`EN | VI`).

> **Kiến trúc Hybrid — ưu tiên CLI PR #86 và hỗ trợ bản gốc qua URL trực tiếp:**
> - **Nhánh fork [`pr/cli-support`](https://github.com/NhinQuanhLanCuoi9999/crunchyroll-downloader/tree/pr/cli-support) ([PR #86](https://github.com/CuteTenshii/crunchyroll-downloader/pull/86)) *(Khuyến nghị)*:** Khi phát hiện cờ `--check-auth`, `--search`, `--list`, `--json-progress`, `CrdlGui` ưu tiên gọi trực tiếp `crdl.exe` cho xác thực cookie, tìm kiếm, liệt kê season/tập, tiến trình JSON, truyền thẳng `--wvd`, `--output-dir` và kiểm tra license thật qua `--check-license`.
> - **Bản gốc [`CuteTenshii/crunchyroll-downloader`](https://github.com/CuteTenshii/crunchyroll-downloader) (`1.6.0` và `master`):** Tệp `.wvd` được kiểm tra ngoại tuyến bằng C# thuần (`WvdInspector`). Cookie/tìm kiếm/liệt kê sẽ thử qua C# HTTP trước; nếu Cloudflare chặn kết nối HTTP trực tiếp từ .NET, cookie đã lưu vẫn được giữ nguyên và bạn có thể **dán thẳng URL `/series/` hoặc `/watch/`** để xếp hàng tải ngay qua chế độ tương thích bản gốc (bỏ cờ không hỗ trợ, cách ly `.wvd` vào thư mục tạm riêng, tự di chuyển tệp `.mkv` trên `1.6.0` khi thiếu `--output-dir`, phân tích log chữ và xác minh tệp đầu ra trên đĩa). Lưu ý: kiểm tra license trực tiếp (`--check-license`) sẽ bị vô hiệu hóa ở chế độ bản gốc.

- Lưu cookie `etp_rt` mã hoá cục bộ qua Windows DPAPI và kiểm tra trạng thái tài khoản / Premium bằng C# thuần.
- Kiểm tra tệp Widevine `.wvd` (v1/v2 hoặc cặp `client_id.bin` / `private_key.pem`) ngoại tuyến bằng C# thuần và tuỳ chọn kiểm tra license thật khi dùng bản PR #86.
- Tìm kiếm series hoặc dán trực tiếp URL `/series/` và `/watch/` (tự phân giải tập phim về series).
- Chọn từng tập theo từng season, nhận diện tập đã tải trên đĩa và tải tuần tự nhiều season.
- Chọn track Audio, Phụ đề, CC, chất lượng video/audio và thời gian chờ giữa các tập.
- Hiển thị badge trạng thái `crdl.exe` trên thanh tiêu đề (`PR #86`, `master`, `1.6.0`, hoặc `thiếu`), xem log tiến trình trực tiếp và dọn tệp tạm.

</details>

## Screenshots

![CrdlGui English UI](docs/screenshot-en.png)

<details>
<summary>Vietnamese UI (Giao diện Tiếng Việt)</summary>

![CrdlGui Vietnamese UI](docs/screenshot-vi.png)

</details>

## Features

- **Hybrid Backend & Automatic Capability Probing:** Probes `crdl.exe -h` on startup (and on clicking the header chip) to display the active backend mode (`PR #86`, `master`, `1.6.0`, or `missing`):
  - **PR #86 CLI-First Mode (Recommended):** When `crdl.exe` supports `--check-auth`, `--search`, `--list`, and `--json-progress`, `CrdlGui` routes auth, search, and season/episode listing directly through `crdl.exe` (using `crdl.exe`'s HTTP/TLS stack), plus live JSON progress, direct `--wvd`, `--output-dir`, and optional live `--check-license`.
  - **Offline Widevine `.wvd` Inspection:** `.wvd` (`v1`/`v2`) and `client_id.bin` + `private_key.pem` checks always run locally and offline in pure C# (RSA key validation + DRM certificate inspection).
  - **Upstream Compatibility & Direct URL Fallback (`1.6.0` / `master`):** When `crdl.exe` lacks PR #86 CLI query flags, `CrdlGui` attempts native C# auth/search/listing; if Crunchyroll/Cloudflare blocks direct .NET HTTP requests, your saved cookie is preserved and you can paste any `/series/` or `/watch/` URL directly into the URL box to queue a **Direct URL download** through upstream compatibility mode (omits unsupported flags, isolates the chosen `.wvd` in a temporary staging workspace, relocates `.mkv` files on `1.6.0`, parses upstream stdout progress/errors, and verifies `.mkv` files on disk even when upstream exits `0`).
- **English & Vietnamese UI:** Switch between `EN` and `VI` directly in the header bar without restarting; your choice is saved automatically.
- **Account & Cookie Handling:** Stores your `etp_rt` cookie encrypted locally with Windows DPAPI, verifies account/Premium status, and redacts cookies and bearer tokens from console logs.
- **Widevine `.wvd` Checks:** Inspects `.wvd` device metadata offline (RSA key validation + DRM certificate details), with an optional on-demand live license test when `crdl.exe` supports `--check-license`.
- **Series Search & URL Input:** Search Crunchyroll directly or paste a `/series/` or `/watch/` URL.
- **Per-Season Selection & Multi-Season Queue:** Check individual episodes or use `All`, `Missing`, `None`, and `Refresh`. Selections are remembered per season and downloaded sequentially with a configurable delay.
- **Already-Downloaded Detection:** Detects existing `.mkv` files in the output directory matching `crdl`'s naming convention.
- **Track & Quality Controls:** Select video quality (`1080p`–`360p`), audio quality (`192k`–`96k`), and Audio / Subtitle / Closed Caption languages, with warnings for multi-dub stream limits and non-Premium accounts.
- **Live Output & Temp Cleanup:** View live progress output, cancel active runs cleanly, and clean up leftover temporary files and staging folders.

## Requirements

- **OS:** Windows 10 / 11 (x64)
- **Backend (`crdl.exe`):** Either:
  - **Recommended:** [`NhinQuanhLanCuoi9999/crunchyroll-downloader` (`pr/cli-support` branch)](https://github.com/NhinQuanhLanCuoi9999/crunchyroll-downloader/tree/pr/cli-support) / [PR #86](https://github.com/CuteTenshii/crunchyroll-downloader/pull/86) for CLI auth/search/listing, live JSON progress, direct `--wvd`, `--output-dir`, and live `--check-license`.
  - **Stock Upstream:** [`CuteTenshii/crunchyroll-downloader`](https://github.com/CuteTenshii/crunchyroll-downloader) (`1.6.0` release or `master` branch) — works via compatibility mode, including **Direct URL** `/series/` & `/watch/` downloads even if Cloudflare blocks direct .NET C# API calls (live `--check-license` is disabled).
- **FFmpeg:** Required by `crdl.exe` for muxing
- **Widevine device:** Your own `.wvd` file (or `client_id.bin` / `private_key.pem`)
- **Crunchyroll account:** An active Crunchyroll Premium `etp_rt` cookie

To build `crdl.exe` from the recommended `pr/cli-support` fork (requires [Go 1.25+](https://go.dev/dl/)):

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

# Run service-layer console harness (naming, caps, compat, wvd, auth, search, list, resolve)
dotnet run --project _harness\CrdlHarness.csproj -- compat

# Publish standalone executable
dotnet publish CrdlGui.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true
```

## Local Data

All local state is stored under `%LocalAppData%\CrdlGui\`:

- `cookie.bin` — Your `etp_rt` cookie, encrypted for the current Windows user via DPAPI.
- `settings.json` — Saved UI preferences (paths, quality, delay, language).
- `crash.log` — Unhandled exception logs, if an unexpected error occurs.

## Credits

- **[CuteTenshii / crunchyroll-downloader](https://github.com/CuteTenshii/crunchyroll-downloader)** (MIT License) — Original core CLI downloader (`crdl`) that powers media downloading and DRM decryption, supported directly in compatibility mode (`1.6.0` / `master`) as well as via the [`pr/cli-support` fork](https://github.com/NhinQuanhLanCuoi9999/crunchyroll-downloader/tree/pr/cli-support) ([PR #86](https://github.com/CuteTenshii/crunchyroll-downloader/pull/86)).
- **[FFmpeg](https://ffmpeg.org/)** — Media muxing backend used by `crdl`.
- **[.NET & WPF](https://dotnet.microsoft.com/)** — Windows desktop UI framework.

## Disclaimer

This project is intended for personal and educational use only. You are responsible for complying with Crunchyroll's Terms of Service and applicable laws. This repository does **not** include `crdl.exe`, `ffmpeg`, Widevine device files (`.wvd`), credentials, or copyrighted media.
