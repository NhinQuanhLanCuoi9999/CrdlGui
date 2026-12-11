# CrdlGui

A dark, sharp-edged (`0px` corner radius) WPF desktop GUI for Windows built on **.NET 10** that wraps `crdl.exe` from [`crunchyroll-downloader`](https://github.com/CuteTenshii/crunchyroll-downloader).

Designed with a Blend for Visual Studio–inspired dark graphite interface, zero third-party NuGet dependencies, and a live **English / Vietnamese (`EN | VI`)** language switcher.

> **Backend compatibility:** `CrdlGui` targets a `crdl.exe` build exposing `--json-progress`, `--check`, `--check-auth`, `--check-license`, `--search`, `--list`, `--file`, and `--wvd` (such as a build based on `CuteTenshii/crunchyroll-downloader` [PR #86](https://github.com/CuteTenshii/crunchyroll-downloader/pull/86) or another compatible fork exposing the same CLI flags and JSON line events).

<details>
<summary><strong>Tiếng Việt (Tóm tắt)</strong></summary>

**CrdlGui** là giao diện desktop WPF (Windows, **.NET 10**, không dùng gói NuGet ngoài) bọc công cụ dòng lệnh `crdl.exe` của `crunchyroll-downloader`, theo phong cách tối góc vuông `0px` (Blend for Visual Studio) và hỗ trợ chuyển đổi ngôn ngữ trực tiếp **EN | VI** ngay trên thanh tiêu đề (mặc định Tiếng Anh, tự lưu vào cấu hình).

**Tính năng chính:**
- Lưu cookie `etp_rt` mã hoá bằng **Windows DPAPI** (`%LocalAppData%\CrdlGui\cookie.bin`), kiểm tra trạng thái tài khoản & gói Premium và ẩn cookie (`--etp-rt ***`) trong log.
- Kiểm tra thiết bị Widevine `.wvd` ngoại tuyến (không gửi request mạng) và tuỳ chọn kiểm tra license thật theo yêu cầu.
- Tìm kiếm series trực tiếp hoặc dán URL `/series/<id>`, `/watch/<id>`.
- Chọn tập linh hoạt theo từng season (`Tất cả` / `Chưa tải` / `Bỏ chọn` / `Tải lại`), tự nhận diện tập đã có trên đĩa theo đúng quy tắc đặt tên của `crdl`, và chạy hàng đợi tuần tự nhiều season với khoảng nghỉ tuỳ chỉnh.
- Chọn track theo tab (`Audio` / `Phụ đề` / `CC`), cảnh báo khi chọn từ 3 dub trở lên (`TOO_MANY_ACTIVE_STREAMS`), và tự dừng toàn bộ hàng đợi nếu tài khoản không có quyền Premium.
- Khung console kéo giãn được, giữ vị trí cuộn, nút dọn tệp tạm trong `%TEMP%` và ghi log lỗi ngoài ý muốn tại `%LocalAppData%\CrdlGui\crash.log`.

**Yêu cầu:** Windows 10/11, [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0), bản build `crdl.exe` hỗ trợ `--json-progress`, `--check`, `--check-auth`, `--search`, `--list`, `--wvd`, `ffmpeg`, tệp `.wvd` của riêng bạn và cookie `etp_rt` từ tài khoản Crunchyroll Premium.

</details>

## Screenshots

![CrdlGui English UI](docs/screenshot-en.png)

<details>
<summary>Vietnamese UI Preview (Giao diện Tiếng Việt)</summary>

![CrdlGui Vietnamese UI](docs/screenshot-vi.png)

</details>

## Features

- **Live `EN | VI` UI Switcher:** Compact segmented toggle in the top header bar switches every label, status indicator, warning banner, and episode status between English (default) and Vietnamese immediately without restarting. The preference is saved in `%LocalAppData%\CrdlGui\settings.json`.
- **Encrypted Cookie Storage & Account Check:** Encrypts your `etp_rt` cookie using Windows DPAPI (`DataProtectionScope.CurrentUser`) at `%LocalAppData%\CrdlGui\cookie.bin`. Runs `crdl.exe --check-auth` to display country and Premium entitlement status, and warns upfront when a cookie is valid for catalog browsing but cannot play Premium streams.
- **Widevine `.wvd` Diagnostics:** Performs offline device inspection (`--check --wvd`) showing device type, security level, system ID, and certificate date without making network requests, plus an explicit on-demand live license check (`--check --check-license`).
- **Search & Direct URL Paste:** Search Crunchyroll series (`--search`, up to 25 hits) or paste a `/series/<id>` or `/watch/<id>` URL directly.
- **Per-Season Selection & Multi-Season Queue:** Select individual episodes or use quick actions (`All`, `Missing`, `None`, `Refresh`, `Clear queue`). Selections are cached per season and executed sequentially across seasons using `--file` with configurable delay (default `3` minutes; displays a rate-limit warning at `0` minutes).
- **On-Disk Episode Detection:** Reproduces `crdl`'s filename sanitization (`<OutputDir>\<Series>\<Series> S##E## - <Title> [<VideoQuality>].mkv`) so episodes already present on disk are marked automatically and skipped by `Missing`.
- **Tabbed Track Picker & Safety Guards:** Separate `Audio`, `Subtitles`, and `CC` inspector tabs populated from loaded episode metadata (defaulting to `ja-JP` audio and `en-US` subtitles when available), video (`1080p`, `720p`, `480p`, `360p`) and audio (`192k`, `128k`, `96k`) quality selectors, a warning when 3 or more audio dubs are checked (`TOO_MANY_ACTIVE_STREAMS`), and automatic queue halt on non-Premium entitlement refusals (`does not have access`).
- **Console Dock, Temp Cleanup & Crash Logging:** Resizable output panel with ANSI stripping, tail-follow scroll preservation, process-tree cancellation, a `Clean temp` action (also triggered automatically after failed or cancelled downloads) for `%TEMP%` leftovers (`crdl-video-*`, `crdl-audio-*`, `crdl-subs-*`, `crdl-body-*`, `crdlgui-*.txt`), and unhandled exception logging to `%LocalAppData%\CrdlGui\crash.log`.

## Prerequisites & Binary Lookup

### Requirements

- **OS:** Windows 10 or Windows 11
- **SDK / Runtime:** [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) (`net10.0-windows`)
- **`crdl.exe`:** A compatible build exposing `--json-progress`, `--check`, `--check-auth`, `--check-license`, `--search`, `--list`, `--file`, and `--wvd`
- **`ffmpeg`:** Required by `crdl.exe` for muxing
- **Widevine device:** Your own `.wvd` file (or `client_id.bin` / `private_key.pem`)
- **Crunchyroll account:** An active Crunchyroll Premium `etp_rt` cookie

### Automatic Lookup (`CrdlLocator`)

At startup, `Services/CrdlLocator.cs` walks upward from `AppContext.BaseDirectory` through **up to 6 directories** (the executable directory plus up to 5 parent directories) to locate:

| Target | Path Checked Per Directory | Notes |
| --- | --- | --- |
| `crdl.exe` | `<dir>\crdl.exe` | Launched with its working directory set to the folder containing `crdl.exe`. |
| `ffmpeg` (UI chip) | `<dir>\.toolchain\ffmpeg\bin\ffmpeg.exe` | Drives the `ffmpeg` status chip in the header bar; `crdl.exe` itself resolves `ffmpeg` from your system `PATH` or local toolchain. |
| Default `.wvd` | First `<dir>\*.wvd` | Used only to prefill the device field when no path is saved in `settings.json`. |

Place `crdl.exe` next to `CrdlGui.exe`, in the repository root, or in a parent workspace folder so `CrdlGui` detects it automatically.

## Build & Run

```powershell
# Build (Debug or Release)
dotnet build CrdlGui.csproj -c Debug
dotnet build CrdlGui.csproj -c Release

# Run
dotnet run --project CrdlGui.csproj

# Publish (framework-dependent, requires .NET 10 Desktop Runtime)
dotnet publish CrdlGui.csproj -c Release -r win-x64 --self-contained false

# Publish (self-contained)
dotnet publish CrdlGui.csproj -c Release -r win-x64 --self-contained true
```

`CrdlGui.csproj` excludes `_harness/**` and `_render/**` from compilation via `DefaultItemExcludes`, so normal builds only compile the desktop application.

## Project Structure & Dev Tools

```text
CrdlGui/
├── App.xaml / App.xaml.cs          # Application startup & unhandled crash logging
├── MainWindow.xaml / .xaml.cs      # Blend-style dark UI, pickers & log scroll tracking
├── CrdlGui.csproj                  # Main WPF project (net10.0-windows, 0 NuGet deps)
├── Converters/
│   └── OkFailBrushConverter.cs     # Green/red indicator brush converter
├── Models/
│   ├── CrdlModels.cs               # SearchHit, SeasonEntry, EpisodeEntry, CheckEvent
│   └── RunState.cs                 # ObservableObject, CheckState, EpisodeRow, LocaleOption
├── Services/
│   ├── CrdlCommands.cs             # crdl.exe CLI argument builders & temp URL list writer
│   ├── CrdlLocator.cs              # Upward binary/.wvd lookup & OutputNaming matching crdl
│   ├── CrdlRunner.cs               # Subprocess runner, JSON event parser, ANSI strip, tree kill
│   ├── Loc.cs                      # WPF-free EN/VI runtime localization service
│   ├── SecureStore.cs              # DPAPI cookie store (cookie.bin) & AppSettings (settings.json)
│   └── TempCleaner.cs              # %TEMP% cleanup for interrupted crdl runs
├── Themes/
│   └── Studio.xaml                 # Zero-radius dark graphite WPF styles & templates
├── ViewModels/
│   ├── MainViewModel.cs            # Verification, search, season cache & sequential queue
│   └── RelayCommand.cs             # RelayCommand, LocaleList & locale display names
├── docs/
│   ├── screenshot-en.png           # Sanitized English UI screenshot (1160×760)
│   └── screenshot-vi.png           # Sanitized Vietnamese UI screenshot (1160×760)
├── _harness/                       # CLI service-layer test harness
│   ├── CrdlHarness.csproj
│   └── Program.cs
└── _render/                        # Offscreen WPF layout & screenshot renderer
    ├── CrdlRender.csproj
    ├── Program.cs
    └── DemoData.cs
```

### `_harness` — Service-Layer CLI Harness

Exercises `CrdlLocator`, `OutputNaming`, `CrdlCommands`, and `CrdlRunner` from the command line without launching WPF (requires `crdl.exe` to be discoverable via `CrdlLocator`):

```powershell
dotnet build _harness/CrdlHarness.csproj

# Offline naming & sanitization checks
dotnet run --project _harness/CrdlHarness.csproj -- naming

# Offline Widevine .wvd check
dotnet run --project _harness/CrdlHarness.csproj -- device path\to\device.wvd

# Live auth / search / list checks (reads CR_COOKIE from environment)
$env:CR_COOKIE = "<your_etp_rt_cookie>"
dotnet run --project _harness/CrdlHarness.csproj -- auth
dotnet run --project _harness/CrdlHarness.csproj -- search "frieren"
dotnet run --project _harness/CrdlHarness.csproj -- list series/<series_id>
```

### `_render` — Offscreen UI Screenshot Renderer

Renders `MainWindow` offscreen to a PNG via `RenderTargetBitmap` and reports layout overflow warnings if desired content exceeds the requested frame size. Before rendering, `_render` always replaces `WvdPath` (`C:\widevine\device.wvd`), `OutputDirectory` (`C:\Videos\Crunchyroll`), and clears any locally saved DPAPI cookie so machine-specific paths and credentials are never captured.

```powershell
dotnet build _render/CrdlRender.csproj

# Generate sanitized EN and VI demo screenshots
dotnet run --project _render/CrdlRender.csproj -- docs/screenshot-en.png 1160 760 --demo --lang en
dotnet run --project _render/CrdlRender.csproj -- docs/screenshot-vi.png 1160 760 --demo --lang vi

# Optional flags: --nonpremium (free-account banner preview), --out <path>
```

## Data & Privacy

All runtime state is stored locally under `%LocalAppData%\CrdlGui\`:

- **`cookie.bin`** — `etp_rt` cookie encrypted via Windows DPAPI (`DataProtectionScope.CurrentUser`). Never written in plaintext; deleted if cleared or rejected by `--check-auth`.
- **`settings.json`** — Non-secret UI preferences (`WvdPath`, `OutputDirectory`, `VideoQuality`, `AudioQuality`, `DelayMinutes`, `Language`).
- **`crash.log`** — Unhandled exception stack traces from the UI dispatcher, `AppDomain`, or unobserved tasks.

When commands are logged to the output console, the value immediately following `--etp-rt` is automatically replaced with `***`. Temporary episode URL list files (`crdlgui-*.txt`) are written to `%TEMP%` during downloads and deleted on completion.

## Disclaimer

This software is provided for personal and educational use only. Users are solely responsible for complying with Crunchyroll's Terms of Service and all applicable local laws and copyright regulations. This repository does **not** bundle or distribute Widevine keys (`.wvd`), `crdl.exe`, `ffmpeg`, account credentials, or copyrighted media.
