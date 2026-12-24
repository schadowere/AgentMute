<div align="center">

# AgentMute

**Native Windows 11 taskbar control bar for AI coding agents.**  
1-click per-app mute, live 5h/7d quota hairlines, Call Auto-Mute, agent activity dots & burn-rate forecasting — packed into a **~423 KB** standalone `.exe` with **zero dependencies**.

[![Windows 11](https://img.shields.io/badge/Windows-11%20(x64)-0078D4?style=flat-square&logo=windows11&logoColor=white)](https://github.com/schadowere/AgentMute/releases/latest)
[![.NET 4.8 Native](https://img.shields.io/badge/.NET%204.8-Native%20Win32-512BD4?style=flat-square)](#under-the-hood)
[![Size](https://img.shields.io/badge/Binary-~423%20KB-10B981?style=flat-square)](#build-from-source)
[![License: MIT](https://img.shields.io/badge/License-MIT-3B82F6?style=flat-square)](LICENSE)
[![Download Latest](https://img.shields.io/github/v/release/schadowere/AgentMute?style=flat-square&label=Download&color=10B981)](https://github.com/schadowere/AgentMute/releases/latest)
[![Support on Ko-fi](https://img.shields.io/badge/Support_on-Ko--fi-FF5E5B?style=flat-square&logo=kofi&logoColor=white)](https://ko-fi.com/schadowere)

<br />

<img src="docs/screenshots/hero-taskbar.png" alt="AgentMute docked seamlessly inside Windows 11 Dark, Accent/Mica, and Light taskbars" width="840" />

*Renders with true per-pixel alpha directly inside your Windows 11 taskbar — automatically adapting to Dark, Accent/Mica, and Light themes.*

</div>

---

## Why AgentMute?

If you run **Claude**, **Antigravity**, and **Codex** side by side all day, two things get old fast:
1. Completion chimes and voice notifications blasting right in the middle of a **Discord / Teams / Zoom** call.
2. Constantly tab-switching across three dashboards just to check which agent still has 5-hour or 7-day quota left.

**AgentMute** docks a sleek, borderless control strip permanently beside your Windows 11 system tray — no Electron, no background browser, no telemetry, and ~15 MB RAM.

<br />

<table align="center">
  <tr>
    <td align="center" width="52%">
      <img src="docs/screenshots/flyout-mixer.png" alt="AgentMute Quick Mixer Flyout" width="380" />
      <br />
      <sub><b>Bento Quick Mixer</b> — Per-app WASAPI sliders, Call Auto-Mute &amp; split 5h/7d metric cards</sub>
    </td>
    <td align="center" width="48%">
      <img src="docs/screenshots/hover-card.png" alt="AgentMute Hover Telemetry Card" width="260" />
      <br />
      <sub><b>Hover Telemetry Card</b> — 5h/7d reset timers, burn-rate ETA, sparkline &amp; switcher tip</sub>
    </td>
  </tr>
</table>

---

## Features

- **Borderless Fintech Micro-Hairline Strip** — Uses native `WS_EX_LAYERED` + `UpdateLayeredWindow` (`Format32bppPArgb`) with crisp tabular percentages, `5H`/`7D` labels, and thin AI-colored hairline meters directly inside your Windows 11 taskbar. Automatically adapts to Dark, Accent/Mica, and Light themes and hides on fullscreen games, auto-hidden taskbars, and `Win+Shift+S` Snipping Tool overlays.
- **Obsidian Equalizer Tray Icon** — Minimal dark-squircle icon with 3 vertical AI-colored bars that dynamically dim with a coral indicator dot for each individually muted agent (or a clean slash when all are silenced).
- **1-Click Split Controls (Zero Focus Steal)**
  - **Left (Real App Icon + Speaker):** Instant Mute / Unmute with cross-device WASAPI **Sticky Mute** (re-mutes automatically if the app spawns a new audio session).
  - **Right (5H / 7D Hairlines):** 1-click **Window Focus Jump** straight to that agent (restores minimized windows and clears the done dot).
  - **Mouse Wheel:** Fine-tune volume in ±5% steps · **Alt + Drag:** Slide anywhere along the taskbar · **`Ctrl + Alt + M`:** Global mute-all hotkey.
- **Theme-Adaptive Real App Icons** — Extracts crisp native icons at runtime from the MSIX packages or `.exe` files already installed on your PC (e.g., white Codex rosette on dark taskbars, dark rosette on light taskbars) with clean monogram fallbacks. Zero third-party artwork bundled in the repo.
- **Bento Metric Mixer & Obsidian Sidebar Settings** — Modern dark-obsidian Bento flyout with split 5h/7d metric tiles in each agent's brand color, plus a clean sidebar Settings window with monochrome toggle switches and custom segmented controls.
- **Call Auto-Mute** — Monitors Windows WASAPI microphone capture sessions (Discord, Teams, Zoom, OBS, Slack, Webex, WhatsApp, and browser Meet/Zoom tabs). Silences your AI agents automatically when you join a call and restores sound when you hang up.
- **Live Agent Activity Dot** — Subtle pulsing green (**Working**) and amber (**Done / Waiting**) dot beside each icon, plus an optional synthesized completion chime.
- **Burn-Rate Forecast & Smart Recommender** — Tracks quota velocity (`%/h`), predicts if you'll hit the limit before reset, renders a trend sparkline, and suggests switching to another agent with higher remaining quota.
- **Custom Presets & Bilingual UI** — Built-in presets for **Cursor**, **Windsurf**, **ChatGPT**, **VS Code**, **Windows Terminal**, and **Perplexity**. Auto-detects **English / German**, supports **Windows Autostart**, JSON config export/import, and optional GitHub release update checks.

---

## Quick Start

### Option 1: Download Prebuilt Binary (Recommended)

1. Grab **`AgentMute.exe`** from the [**Latest Release**](https://github.com/schadowere/AgentMute/releases/latest) (single portable executable, no installer needed).
2. Double-click `AgentMute.exe` — the control strip appears immediately in your Windows 11 taskbar.
3. Right-click any module (or the tray icon) → **Settings** to toggle **Autostart**, **Call Auto-Mute**, or **Live cloud quota sync**.

> **Note on Windows SmartScreen:** AgentMute is a free indie open-source tool without a paid EV code-signing certificate. On first launch, Windows SmartScreen may show *"Windows protected your PC"*. You can click **More info → Run anyway**, verify the release binary against `SHA256SUMS.txt` (built automatically by [GitHub Actions](.github/workflows/release.yml)), or compile it locally from source in 2 seconds below.

### Option 2: Build From Source (2 Seconds, Zero SDKs)

AgentMute compiles with the built-in Windows `.NET Framework 4.8` C# compiler (`csc.exe`) that ships with every Windows 11 PC — no Visual Studio, no .NET SDK, no NuGet, no Node.js required:

```powershell
git clone https://github.com/schadowere/AgentMute.git
cd AgentMute
.\build.ps1
.\dist\AgentMute.exe --self-test
```

This builds `dist\AgentMute.exe` (~423 KB), writes `dist\SHA256SUMS.txt`, and runs all 19 built-in self-tests.

*(Optional)* To build a bilingual Windows setup wizard via [Inno Setup 6](https://jrsoftware.org/isinfo.php):

```powershell
iscc .\installer\AgentMute.iss
```

---

## How Quota Sync Works (100% Local-First)

Live cloud quota fetching is **strictly opt-in** (disabled until you enable it in Onboarding or Settings) and always communicates directly between your PC and the official provider — **zero proxy servers, zero telemetry**.

| Agent | Data Source | Notes |
| :--- | :--- | :--- |
| **Claude** | `~/.claude/.credentials.json` OAuth (with race-free auto-refresh) or Claude Code statusline hook (`--ingest-claude-statusline`) | Falls back to local `~/.claude/projects` session stats if offline |
| **Antigravity** | Local `agy --no-server usage --json` CLI | Executed inside a hidden Win32 Job Object (`CREATE_NO_WINDOW`, `ActiveProcessLimit = 1`) — **zero flashing terminal popups** |
| **Codex** | Local `~/.codex/sessions` (zero network) + optional live usage sync | Automatically adapts to single-window plans (`prolite`) or dual 5h/7d windows |
| **Custom Apps** | Optional local CLI command (explicitly opt-in) | Works out-of-the-box as 1-click mute + focus + activity strip without any quota provider |

---

## Under the Hood

- **Pure C# (.NET Framework 4.8) + Raw Win32 / COM P/Invoke** — No Electron, no WebView2, no external DLLs.
- **Per-Pixel Alpha Taskbar Overlay** — `UpdateLayeredWindow` with `AC_SRC_ALPHA`, dynamic Z-order placement strictly above `Shell_TrayWnd` and strictly below Start Menu / Quick Settings / Snipping Tool (`ScreenClippingHost` / `SnippingTool`).
- **WASAPI Render & Capture Mixer** — Direct `IMMDeviceEnumerator` & `IAudioSessionManager2` COM interop across all active playback and microphone endpoints, with process-tree ancestor matching (catches Electron helper/audio sub-processes).
- **Popup-Free Subprocess Isolation** — Native `CreateProcessW` (`CREATE_NO_WINDOW | CREATE_SUSPENDED`, inheritable `NUL` stdin) bound to a Win32 Kernel Job Object (`KILL_ON_JOB_CLOSE | ACTIVE_PROCESS`) so background CLI checks can never spawn stray console windows or orphan MCP servers.
- **Automated Verification** — Ships with a 19-test `--self-test` suite run on every push via [GitHub Actions](.github/workflows/ci.yml).

---

## Roadmap (macOS & Linux)

AgentMute currently targets **Windows 11 (x64)**. Native ports for macOS and Linux are on the roadmap — leave a 👍 on the tracking issue for your platform so I know what to prioritize next:

- **macOS (Menu Bar, macOS 14.2+ CoreAudio Process Taps):** [Vote / Beta-Test in Issue #1](https://github.com/schadowere/AgentMute/issues/1)
- **Linux (PipeWire / PulseAudio + System Tray & Waybar):** [Vote / Share your DE in Issue #2](https://github.com/schadowere/AgentMute/issues/2)

---

## Support the Project

AgentMute is free and open-source under the MIT License. If it saves you a few awkward meeting pings or quota surprises, a small tip is always appreciated:

<a href="https://ko-fi.com/schadowere">
  <img src="https://img.shields.io/badge/Support_AgentMute_on-Ko--fi-FF5E5B?style=for-the-badge&logo=kofi&logoColor=white" alt="Support AgentMute on Ko-fi" />
</a>

---

## Privacy & Disclaimer

- **Zero Telemetry:** AgentMute never phones home, never collects analytics, and never transmits tokens or process names to any developer server. All settings live locally in `%APPDATA%\AgentMute\`. See [`legal/PRIVACY.txt`](legal/PRIVACY.txt).
- **Non-Affiliation:** Independent open-source utility — not affiliated with or endorsed by Anthropic, Google, OpenAI, Anysphere, Codeium, Perplexity, or Microsoft. See [`legal/THIRD_PARTY_NOTICES.txt`](legal/THIRD_PARTY_NOTICES.txt).

## License

Released under the [MIT License](LICENSE) © 2026 [schadowere](https://github.com/schadowere).
