<div align="center">

# AIOverseer

**Native Windows 11 taskbar command center for AI coding agents.** *(formerly AgentMute)*  
1-click per-app mute, compact 4-block 5h/7d quota meters, **1-click AI Handoff & Fresh Chat (Cold Reset)**, encrypted **Cross-PC Project Sync**, **auto sleep / shutdown when your agents are done**, Call Auto-Mute, agent activity dots & burn-rate forecasting — packed into a **~717 KB** standalone `.exe` with **zero dependencies**.

[![Windows 11](https://img.shields.io/badge/Windows-11%20(x64)-0078D4?style=flat-square&logo=windows11&logoColor=white)](https://github.com/schadowere/AIOverseer/releases/latest)
[![.NET 4.8 Native](https://img.shields.io/badge/.NET%204.8-Native%20Win32-512BD4?style=flat-square)](#under-the-hood)
[![Size](https://img.shields.io/badge/Binary-~717%20KB-10D298?style=flat-square)](#build-from-source)
[![Tests](https://img.shields.io/badge/Self--Tests-24%2F24%20Passing-10D298?style=flat-square)](#under-the-hood)
[![License: MIT](https://img.shields.io/badge/License-MIT-4D8FFF?style=flat-square)](LICENSE)
[![Download Latest](https://img.shields.io/github/v/release/schadowere/AIOverseer?style=flat-square&label=Download&color=10D298)](https://github.com/schadowere/AIOverseer/releases/latest)
[![Support on Ko-fi](https://img.shields.io/badge/Support_on-Ko--fi-FF5E5B?style=flat-square&logo=kofi&logoColor=white)](https://ko-fi.com/schadowere)

<br />

<img src="docs/screenshots/hero-taskbar.png" alt="AIOverseer docked seamlessly inside Windows 11 Dark, Accent/Mica, and Light taskbars" width="840" />

*Renders with true per-pixel alpha directly inside your Windows 11 taskbar — automatically adapting to Dark, Accent/Mica, and Light themes.*

</div>

---

## Why AIOverseer?

If you run **Claude**, **Antigravity**, and **Codex** side by side every day, three things slow you down fast:
1. Completion chimes and voice notifications blasting right in the middle of a **Discord / Teams / Zoom** call.
2. Constantly tab-switching across three dashboards just to check remaining 5-hour or 7-day quota.
3. Re-explaining your workspace, Git diff, and current task every time you switch AIs, move from PC to laptop, or start a **fresh chat** when a long thread hits context rot.

**AIOverseer** docks an ultra-compact Obsidian Hairline control bar permanently beside your Windows 11 system tray — no Electron, no background browser, zero telemetry, and a ~717 KB single binary.

<br />

<table align="center">
  <tr>
    <td align="center" width="54%">
      <img src="docs/screenshots/flyout-mixer.png" alt="AIOverseer Obsidian Hairline Quick Mixer Flyout" width="380" />
      <br />
      <sub><b>Obsidian Hairline Quick Mixer</b> — Per-app WASAPI sliders, 5h/7d reset timers, burn-rate alerts &amp; 1-click Sync</sub>
    </td>
    <td align="center" width="46%">
      <img src="docs/screenshots/hover-card.png" alt="AIOverseer Hover Telemetry Card" width="264" />
      <br />
      <sub><b>Hover Telemetry Card</b> — Reset timestamps, burn-rate ETA, sparkline, Call Auto-Mute &amp; switcher tip</sub>
    </td>
  </tr>
</table>

<br />

<table align="center">
  <tr>
    <td align="center" width="52%">
      <img src="docs/screenshots/handoff-sync.png" alt="AIOverseer AI Handoff, Fresh Chat Cold Reset and Cross-PC Sync" width="430" />
      <br />
      <sub><b>AI Handoff, Fresh Chat &amp; Cross-PC Sync</b> — Port chats &amp; WIP code between AIs, PCs, or a fresh Cold Reset</sub>
    </td>
    <td align="center" width="48%">
      <img src="docs/screenshots/settings.png" alt="AIOverseer Borderless Obsidian Settings" width="410" />
      <br />
      <sub><b>Borderless Obsidian Settings</b> — Autostart, Call Auto-Mute, global hotkey, custom apps &amp; diagnostics</sub>
    </td>
  </tr>
</table>

---

## What's New in v1.3.0

- **Sleep or shut down when agents are done** — Right-click the strip or tray icon, pick **Sleep** or **Shut down when agents are done**, and walk away. AIOverseer reads in the local Claude, Codex, and Antigravity logs whether every turn is finished, interrupted, or out of quota, and waits for builds an agent left running.
- **Hard to trigger by accident** — One quiet minute, then a 60-second countdown with **Cancel** that never steals the keyboard focus. Works once per click, never forces apps to close, and keeps the PC on when in doubt.

<p align="center">
  <img src="docs/screenshots/power-countdown.png" alt="AIOverseer countdown before the PC shuts down, with Cancel and Shut down now" width="400" />
</p>

## What's New in v1.2.1

- **Claude stays signed in** — Claude limits now come from your own Claude Code via its built-in `/usage` command. Claude Code keeps and renews its login itself; AIOverseer no longer reads or renews Claude tokens.
- **Honest status** — Old values show their age and the reason, and **Sign in** only appears when Claude Code is really signed out or the login has no Claude plan. Diagnostics shows how long the login is valid and how the last check went.
- **New repository name** — The project now lives at `schadowere/AIOverseer`. Old links redirect, and saved settings switch over on the first start.

> **Claude Code only inside WSL?** Sign in once on Windows too with `claude auth login`.

## What's New in v1.2.0

- **Rebranded to `AIOverseer`** with a new **Watchtower Arc (Pure Platinum)** app & tray icon and seamless automatic migration from legacy `%APPDATA%\AgentMute` configs and autostart entries.
- **Obsidian Hairline Visual Overhaul** — Pure neutral carbon (`#09090B` / `#101013`), crisp Windows 11 `Segoe UI Variable Text` & `Cascadia Mono` typography, borderless draggable Settings & Handoff dialogs, monochrome titanium volume sliders, and AI-brand-tinted alerts.
- **Ultra-Compact 4-Block Segmented Taskbar Strip** — Shrunk to just ~284 px for 3 AIs with 4 precision segmented quota blocks (25% each, exact partial fill) and clean tabular percentages; full `↻` reset countdowns live neatly inside the Flyout & Hover Card.
- **1-Click AI Handoff & Fresh Chat (Cold Reset)** — Hand off active sessions + Git branch/diff between **Claude**, **Antigravity**, and **Codex**, or pick the **same AI (`FROM = TO`)** / right-click **↻ Fresh Chat (Cold Reset)** to beat context rot with a compact ground-truth prompt. Automatic API-key & secret redaction built in.
- **Zero-Server Cross-PC Project Sync (`.amhandoff`)** — Sync active chats plus uncommitted Git WIP diffs & small new files seamlessly between your PC and laptop via your own **Private Git Repo**, **OneDrive / Sync Folder**, or portable file export — with optional **AES-256-CBC + HMAC-SHA256** encryption, automatic `.env`/secret exclusion, and safe Git auto-stash on apply.
- **Modal Right-Click Context Menu** — Clicking outside the taskbar strip's context menu cleanly dismisses it without passing stray clicks to underlying windows.

---

## Core Features

- **Borderless 4-Block Segmented Taskbar Strip** — Uses native `WS_EX_LAYERED` + `UpdateLayeredWindow` (`Format32bppPArgb`). Automatically adapts to Dark, Accent/Mica, and Light taskbars and stays out of the way of fullscreen games, auto-hidden taskbars, and `Win+Shift+S` Snipping Tool overlays.
- **1-Click Split Controls (Zero Focus Steal)**
  - **Left (Real App Icon + Speaker):** Instant Mute / Unmute with cross-device WASAPI **Sticky Mute** (re-mutes automatically if an agent spawns a new audio session).
  - **Right (4-Block Quota Meters):** 1-click **Window Focus Jump** straight to that agent (restores minimized windows and clears the done indicator).
  - **Mouse Wheel:** Fine-tune volume in ±5% steps · **Alt + Drag:** Slide anywhere along the taskbar · **Right-Click:** Mixer Flyout, Fresh Chat, Sync & quick toggles · **`Ctrl + Alt + M`:** Global mute-all hotkey.
- **Theme-Adaptive Real App Icons** — Extracts crisp native icons at runtime from the MSIX packages or `.exe` files already installed on your PC (e.g., white Codex rosette on dark taskbars, dark rosette on light taskbars) with clean monogram fallbacks. Zero third-party artwork bundled in the repo.
- **Call Auto-Mute** — Monitors Windows WASAPI microphone capture sessions (Discord, Teams, Zoom, OBS, Slack, Webex, WhatsApp, and browser Meet/Zoom tabs). Silences AI agents automatically when you join a call and restores sound when you hang up.
- **Live Agent Activity Dot** — Subtle pulsing working / done indicator beside each icon, plus an optional synthesized completion chime.
- **Sleep or Shut Down When Agents Are Done** — Right-click the strip or tray icon and pick one before you leave. AIOverseer reads in the local Claude, Codex, and Antigravity session logs whether a turn is finished, interrupted, or out of quota, and also waits for builds an agent left running. Then a 60-second countdown lets you cancel. Works once per click, never forces apps to close, and keeps the PC on when in doubt.
- **Burn-Rate Forecast & Smart Recommender** — Tracks quota velocity (`%/h`), predicts if you'll hit the limit before reset, renders a trend sparkline, and recommends switching when another agent has significantly more quota left.
- **Custom Presets & Bilingual UI** — Built-in presets for **Cursor**, **Windsurf**, **ChatGPT**, **VS Code**, **Windows Terminal**, and **Perplexity**. Auto-detects **English / German**, supports **Windows Autostart**, JSON config export/import, and GitHub release update checks.

---

## Quick Start

### Option 1: Download Prebuilt Binary (Recommended)

1. Grab **`AIOverseer.exe`** from the [**Latest Release**](https://github.com/schadowere/AIOverseer/releases/latest) (single portable executable, no installer needed).
2. Double-click `AIOverseer.exe` — the compact control strip appears immediately in your Windows 11 taskbar.
3. Right-click the strip (or click the Watchtower Arc tray icon) → **Open Mixer Flyout** or **Settings** to toggle **Autostart**, **Call Auto-Mute**, or **Live cloud quota sync**.

> **Upgrading from AgentMute?** Simply run `AIOverseer.exe` — it automatically migrates your saved config, autostart entry, sync passphrase, and Claude statusline hook on first launch.

> **Note on Windows SmartScreen:** AIOverseer is a free indie open-source tool without a paid EV code-signing certificate. On first launch, Windows SmartScreen may show *"Windows protected your PC"*. You can click **More info → Run anyway**, verify the release binary against `SHA256SUMS.txt` (built reproducibly by [GitHub Actions](.github/workflows/release.yml)), or compile it locally from source in 2 seconds below.

### Option 2: Build From Source (2 Seconds, Zero SDKs)

AIOverseer compiles with the built-in Windows `.NET Framework 4.8` C# compiler (`csc.exe`) that ships with every Windows 11 PC — no Visual Studio, no .NET SDK, no NuGet, no Node.js required:

```powershell
git clone https://github.com/schadowere/AIOverseer.git
cd AIOverseer
.\build.ps1
.\dist\AIOverseer.exe --self-test
```

This builds `dist\AIOverseer.exe` (~717 KB), writes `dist\SHA256SUMS.txt`, and runs all **24 built-in regression self-tests**.

*(Optional)* To build a bilingual Windows setup wizard via [Inno Setup 6](https://jrsoftware.org/isinfo.php):

```powershell
iscc .\installer\AIOverseer.iss
```

---

## How Quota Sync Works (100% Local-First)

Live cloud quota fetching is **strictly opt-in** (disabled until you enable it in Onboarding or Settings) and always communicates directly between your PC and the official provider — **zero proxy servers, zero telemetry**.

| Agent | Data Source | Notes |
| :--- | :--- | :--- |
| **Claude** | Your own Claude Code via its built-in `/usage` command (checked every ~15 minutes, no tokens used up), the optional `statusLine` hook (`--ingest-claude-statusline`), or Claude Desktop `plan-usage-history.json` | Sign in once with `claude auth login`; Claude Code keeps and renews that login itself. AIOverseer never opens the login file. Old values are shown with their age and the reason; never guesses or fabricates `%` |
| **Antigravity** | Official local `agy --no-server usage --json` CLI | Executed inside a hidden Win32 Job Object (`CREATE_NO_WINDOW`, `ActiveProcessLimit = 1`) — **zero flashing terminal popups** |
| **Codex** | Real-time local `~/.codex/sessions/*.jsonl` (zero network) + optional live `wham/usage` sync | Automatically adapts to single-window plans (`prolite`) or dual 5h/7d windows (`plus` / `pro`) |
| **Custom Apps** | Optional local CLI command (explicitly opt-in) | Works out-of-the-box as a 1-click mute + focus + activity strip without any quota provider |

---

## Under the Hood

- **Pure C# (.NET Framework 4.8) + Raw Win32 / COM P/Invoke** — No Electron, no WebView2, no external DLLs.
- **Per-Pixel Alpha Taskbar Overlay** — `UpdateLayeredWindow` with `AC_SRC_ALPHA`, dynamic Z-order placement strictly above `Shell_TrayWnd` and strictly below Start Menu / Quick Settings / Snipping Tool (`ScreenClippingHost` / `SnippingTool`).
- **WASAPI Render & Capture Mixer** — Direct `IMMDeviceEnumerator` & `IAudioSessionManager2` COM interop across all active playback and microphone endpoints, with process-tree ancestor matching (catches Electron helper/audio sub-processes).
- **Popup-Free Subprocess Isolation** — Native `CreateProcessW` (`CREATE_NO_WINDOW | CREATE_SUSPENDED`, inheritable `NUL` stdin) bound to a Win32 Kernel Job Object (`KILL_ON_JOB_CLOSE | ACTIVE_PROCESS`) so background CLI & Git checks can never spawn stray console windows or orphan child processes.
- **Zero-Server Encrypted Sync** — Capsules use AES-256-CBC + HMAC-SHA256 (PBKDF2 key derivation), passphrases protected locally via Windows DPAPI, strict `.env`/key/credential exclusions, and automatic Git stash protection before applying WIP diffs.
- **Automated Verification** — Ships with a **24-test** `--self-test` suite run on every push via [GitHub Actions](.github/workflows/ci.yml).

---

## Roadmap (macOS & Linux)

AIOverseer currently targets **Windows 11 (x64)**. Native ports for macOS and Linux are on the roadmap — leave a 👍 on the tracking issue for your platform:

- **macOS (Menu Bar, macOS 14.2+ CoreAudio Process Taps):** [Vote / Beta-Test in Issue #1](https://github.com/schadowere/AIOverseer/issues/1)
- **Linux (PipeWire / PulseAudio + System Tray & Waybar):** [Vote / Share your DE in Issue #2](https://github.com/schadowere/AIOverseer/issues/2)

---

## Support the Project

AIOverseer is free and open-source under the MIT License. If it saves you awkward meeting pings, quota surprises, or context-rot headaches, a small tip is always appreciated:

<a href="https://ko-fi.com/schadowere">
  <img src="https://img.shields.io/badge/Support_AIOverseer_on-Ko--fi-FF5E5B?style=for-the-badge&logo=kofi&logoColor=white" alt="Support AIOverseer on Ko-fi" />
</a>

---

## Privacy & Disclaimer

- **Zero Telemetry:** AIOverseer never phones home, never collects analytics, and never transmits tokens, prompts, or process names to any developer server. All settings live locally in `%APPDATA%\AIOverseer\`. See [`legal/PRIVACY.txt`](legal/PRIVACY.txt).
- **Non-Affiliation:** Independent open-source utility — not affiliated with or endorsed by Anthropic, Google, OpenAI, Anysphere, Codeium, Perplexity, or Microsoft. See [`legal/THIRD_PARTY_NOTICES.txt`](legal/THIRD_PARTY_NOTICES.txt).

## License

Released under the [MIT License](LICENSE) © 2026 [schadowere](https://github.com/schadowere).
