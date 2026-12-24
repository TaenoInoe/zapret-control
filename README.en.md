# Zapret Control Panel

<div align="center">
  <img src="assets/overview.png" alt="Zapret Control Panel 3.24.0 — bypass overview" width="920">
</div>

[Русская версия](README.md) · [Releases](https://github.com/TaenoInoe/zapret-control-panel/releases) · [License](LICENSE) · [Third-party notices](THIRD_PARTY_NOTICES.md)

Zapret Control Panel is a **free, open-source Windows desktop GUI** for managing the
Flowseal `zapret-discord-youtube` distribution and Zapret engines. It turns profiles,
scripts and command-line options into a service, a tray application, diagnostics and
signed updates. It is an independent wrapper, **not a VPN, proxy service or its own
DPI-bypass engine**.

### Name and compatibility

Before version **3.19.0** this project was called **Zapret Control**. It was renamed to **Zapret Control Panel** to avoid confusion with another independent project, `Capybarey/zapret-control`. Historical releases and their notes keep the old name; the former GitHub repository URL redirects to `TaenoInoe/zapret-control-panel`.

The new name is used by the window, logo, tray menu, installer, shortcuts and documentation. Some **technical names intentionally remain unchanged** so an in-place update from 3.18.0 or earlier keeps working and preserves data:

- executables `ZapretControl.exe` and `ZapretControl.Cli.exe`, and installer `ZapretControl_Setup_<version>.exe`;
- the `Program Files\ZapretControl` directory and Inno Setup application ID;
- `%APPDATA%\Zapret\control` and `%APPDATA%\Zapret\engines` — settings, history, personal strategies and lists;
- Windows service `zapret`, pause/autostart scheduled tasks and the Telegram proxy firewall rule;
- the community strategy format `zapret-control-strategy`.

These are compatibility identifiers, not an alternative public brand. The rename does not modify personal lists or engine files.

## Features in 3.24.0

- **Service management.** Activates a selected strategy as an auto-starting Windows
  service with recovery settings. Two bundled engine generations: Zapret 2.0.0 and
  Zapret Classic 1.9.9d.
- **Strategy library.** Built-in profiles for both engines plus personal `MY-BEST` and
  `AUTO-BEST` profiles. Switch, restart or stop the service from one place.
- **Real autotuning.** Tests candidate profiles against real HTTPS targets, compares
  multiple passes, can generate tuned variants and saves the winner as a personal
  strategy. Express, Standard and Thorough depths are available.
- **Site lists.** Add or remove domains, IP addresses and CIDR prefixes without editing
  text files. URLs and IDN are normalized, duplicates are removed and backups are made
  before edits. Personal list changes are never embedded in upstream archives.
- **Bypass pause with automatic resume.** From the tray menu pause for 15 minutes,
  1 hour or until Windows restarts. Timed deadlines survive an application restart.
  The overview shows the pause and a Continue button. While paused, autostart does not
  bring the bypass back up. A one-shot elevated Windows Task Scheduler job
  `Zapret Control Panel - Resume Pause` starts the installed EXE in a hidden revalidating
  `--resume-pause` mode at the deadline, so a timed pause resumes **even after the GUI
  is fully exited** while the PC is on and the user is logged in. Manual Continue, Stop
  or a new pause cancels/replaces that job; stale jobs are ignored. A GUI heartbeat is
  the fallback if task registration fails. Normal quit/exit still leaves the running
  service and proxy alone.
- **Themed tray icon and quick menu.** The icon is rendered at runtime from the active
  accent (including custom HEX), in sizes up to 64 px. Right-click opens a WPF quick
  panel with status, start/stop/continue, pause choices, Autotune, DNS, Telegram proxy,
  optional availability watchdog, open and exit. Double-click restores the window.
- **DNS and network.** Google, Cloudflare and combined DNS-over-HTTPS profiles, static
  DNS on active adapters, restore-to-automatic and a read-only **DNS check**: control
  DoH queries plus plain UDP/53 latency and a consistency recommendation. The check
  does not change any DNS settings and cannot see the upstream resolver behind a router.
- **Telegram proxy.** Bundled unmodified official Flowseal `tg-ws-proxy` 1.12.0:
  start/stop/restart, port selection, autostart, QR connection and optional Tailscale
  access from a phone. The official proxy keeps its own tray icon. It is a Telegram
  MTProto-over-WebSocket proxy, **not a general-purpose HTTP or HTTPS proxy**.
- **Optional Telegram proxy watchdog.** Off by default. While Zapret Control Panel is open
  or in the tray it checks the managed process and its local TCP port; a crash or a
  non-listening process is restarted automatically, logged and notified through the
  tray. A rolling budget allows at most three restarts in ten minutes, after which
  the watchdog disarms and asks you to inspect the log. A manual Stop disables the
  watchdog on purpose; a manual restart is not a failure, and an external proxy is
  never touched. It is not a separate Windows service.
- **Network-bound profiles.** Bind a saved preset to the active Windows network
  connection and default gateway MAC. Each profile selects a bypass strategy, a DNS
  policy (keep, apply a chosen Google/Cloudflare profile, or restore automatic DNS)
  and a Telegram action (keep, start or stop the embedded proxy). Manual Apply works
  only on the active network. Optional auto-switch is off by default and applies once
  when entering a saved network; unknown networks change nothing. It waits during a
  bypass pause, Autotune or a busy operation, ignores external Telegram proxies, and
  runs while the GUI is open or in the tray. The opaque local key is a SHA-256 of
  the network name and gateway address and is never sent anywhere.
- **Local connection history.** A new History page draws availability bars and
  average successful latency over 24 hours, 7 or 30 days and compares strategies
  by sample count, availability and latency. Automation events (Telegram proxy
  watchdog recovery, automatic pause resume, network-profile application) are
  listed alongside. Sampling is local JSONL under `%APPDATA%\Zapret\control\history`,
  enabled by default, configurable from 1 to 60 minutes and capped at 90 days /
  5000 samples. Nothing is uploaded. Clearing history is explicit and irreversible.
- **Command-line companion.** The installer now includes `ZapretControl.Cli.exe`
  (`status`, `start`, `stop`, `pause [minutes|until-reboot]`, `resume`, `probe`,
  `history [days]`, `--help`). It reads the same local settings and history and
  controls the same Windows service; no second configuration or GUI is required.
  Start/stop/pause/resume need an elevated terminal. Status/probe/history work
  without elevation (an unelevated process may only see Telegram proxy as an
  external instance because its executable path is not readable).
- **Community strategy exchange.** Strategies has Share and Import actions for a
  single `.zapret-profile.json`. Export includes title/description/tags, engine and
  exact winws arguments only — not the original batch text, comments, local paths,
  personal lists, settings or secrets. Import validates schema, exact engine version,
  metadata limits, SHA-256 and forbids shell metacharacters; it previews the
  untrusted command and requires confirmation. A clean `general (SHARED …).bat` is
  created without running cmd.exe, overwriting strategies or activating it. The
  checksum detects corruption only, not authorship; unsigned community files are
  not trusted automatically.
- **Optional availability watchdog.** Off by default. While the GUI is running it
  checks enabled targets periodically and, after repeated degradation, can return to a
  previously confirmed healthy strategy. Notifications are delivered through the tray.
- **Local logs and support report.** Status changes, switches and errors are recorded
  locally. A diagnostic ZIP can be exported without tokens, Telegram secret or list contents.
- **Backup and restore.** Export settings, engine lists, personal strategies and helper
  flags to one ZIP. Restore validates paths, sizes and hashes and creates a pre-restore
  snapshot. Tokens, Telegram secret, binaries and logs are excluded.
- **Settings and appearance.** Seven accents, custom HEX, live recolouring, dark theme,
  tray quick controls, optional start minimized. Standard confirmation-first Windows
  service and Telegram proxy workflows remain under your control.
- **Signed public updates.** Checks public GitHub Releases anonymously. A user-supplied
  token is optional for private forks or higher API limits, encrypted with Windows
  DPAPI and never embedded in a release. The RSA-3072 manifest signature and installer
  SHA-256 are verified before launch. No account, telemetry or analytics are required.
- **Full English GUI.** The top-bar EN/RU button switches the entire WPF interface
  without restart and persists `UiLanguage` (default `ru`). Navigation, all 13 pages,
  dynamic counters/statuses, dialogs, tray notices and the 18 offline Wiki articles
  are translated; switching back restores the original Russian text. User data
  (network profile names, custom strategy names, list contents) is not rewritten.
  The English catalog is embedded and works offline. English wording is
  machine-assisted with a technical glossary and may read less naturally than the
  original. The console CLI and log files remain Russian.
- **Quick modes.** Overview has three personal one-click strategy shortcuts (Games,
  Video, Minimum). Assign the currently active strategy to a slot, then start it
  with one click through the normal Windows service; clear removes the shortcut.
  Slots start unassigned and never auto-select a strategy. They change only the
  strategy/service state — never DNS, Telegram, filters or network profiles.
- **Keyboard access.** F1 opens offline Wiki; Ctrl+Tab / Ctrl+Shift+Tab or Alt+arrows
  move through areas; Ctrl+1…9 and Ctrl+0 jump to the main pages. Status, quick-mode
  feedback and DNS summary are polite live regions for screen readers. Per-Monitor V2
  DPI awareness is retained; high-contrast/NVDA certification is not claimed.

## Install

Requirements: Windows 10 or 11 x64, administrator rights for the service/driver/network
changes, and internet access for the first start and updates. Windows DNS-over-HTTPS
is fully available on Windows 11 / Server 2022 and newer; on Windows 10 the addresses
can still be applied but DoH is not guaranteed.

1. Download `ZapretControl_Setup_<version>.exe` from **[Releases](https://github.com/TaenoInoe/zapret-control-panel/releases)**.
2. Run the installer and follow the wizard. It installs the application, `LICENSE.txt`,
   `THIRD_PARTY_NOTICES.md` and the `LICENSES` directory.
3. On first launch choose a strategy or run Autotune. The application provisions its
   bundled engines, binds the chosen profile to the Windows service and verifies access.
4. The window may be closed to the tray. **Exit** from the tray closes only the shell;
   the bypass service and an already running Telegram proxy remain active.

No separate .NET runtime is needed: the official build is a self-contained single-file
x64 application. A separate portable EXE is not currently attached to releases.

## How it works

```text
WPF shell ──settings/lists/commands──► Windows service "zapret"
                                        └─ winws2.exe (2.0.0) / winws.exe (1.9.9d)
                                             └─ WinDivert 2.2.2

WPF shell ──start/stop/port──► tg-ws-proxy 1.12.0
Telegram Desktop ──127.0.0.1:1443──► tg-ws-proxy ──WebSocket──► Telegram
```

User settings, logs and reports live under `%APPDATA%\Zapret\control`; provisioned
engines and personal lists under `%APPDATA%\Zapret\engines`; Telegram proxy files under
`%APPDATA%\Zapret\tgws`. Public builds ship official Flowseal default lists; they do
not contain the author's personal lists or backups. Existing users keep their own
`lists` files across engine/app updates.

## Updates, privacy and security

Public releases are read from GitHub without credentials. The signed manifest contains
the version, installer name, byte size and SHA-256; the updater checks the pinned
RSA-PSS/SHA-256 signature, asset size and hash. The installer updates program files in
`Program Files` while preserving `%APPDATA%`. Optional personal GitHub tokens are stored
only in DPAPI-protected `secrets/github-token.dat`; they are never written to settings,
logs or support archives. No telemetry is collected. Network connections are only those
needed for target diagnostics/autotuning, update checks and servers explicitly used by
Telegram proxy/Tailscale.

The installer is not Authenticode-signed; Windows SmartScreen may show an unknown
publisher warning. Verify the installer SHA-256 against the signed update manifest or
the digest shown on GitHub Releases. RSA signing of the update manifest and code signing
of the EXE are different mechanisms.

## Limitations

- Zapret cannot promise permanent or 100% bypass. Filtering, routes and provider policies
  change; Autotune simply measures real targets again. No VPN or external proxy is included.
- Autotune briefly stops the bypass and probes network targets. It may change the active
  strategy and update `MY-BEST` with the winner.
- DNS check measures Google/Cloudflare DoH endpoints and plain UDP from this PC. UDP/53
  may be blocked while DoH works; that is not considered a failure. Automatic/DHCP DNS
  reveals only the adapter setting, not the router's upstream resolver.
- A timed pause normally uses a per-user interactive Task Scheduler job and resumes
  with the GUI closed while that user is logged in. It cannot run at the deadline if
  the computer is off, the user is signed out, or registration was refused; the GUI
  heartbeat remains the fallback. A new pause replaces the job and stale jobs do nothing.
- Availability watchdog is not a Windows service; it runs only while the shell runs.
- The Telegram proxy watchdog also runs only while the shell runs. Manual Stop disarms
  it; external proxies are never managed, and repeated crashes are capped at three
  restarts per ten minutes to avoid a loop.
- Antivirus may flag WinDivert. It is the genuine upstream Windows packet-capture driver
  used by Zapret. The wrapper is independent and not affiliated with Flowseal, bol-van,
  Telegram, Tailscale or other projects mentioned here.

## License and credits

Original wrapper code, UI, tests and documentation: **MIT, Copyright (c) 2026 Taeno**.
Third-party engines, Flowseal profiles, WinDivert (LGPLv3 option), Cygwin runtime,
tg-ws-proxy and QRCoder remain under their own licences and authors. See
[THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md) and [LICENSES](LICENSES/).

Author, maintainer and copyright holder: **Taeno**. Development was assisted
substantially by **DeepSeek**, an AI coding assistant; it is not a copyright holder,
maintainer or licensor. See [AI_DISCLOSURE.md](AI_DISCLOSURE.md).

Upstream projects: [Flowseal/zapret-discord-youtube](https://github.com/Flowseal/zapret-discord-youtube),
[bol-van/zapret](https://github.com/bol-van/zapret), [basil00/WinDivert](https://github.com/basil00/WinDivert),
[Flowseal/tg-ws-proxy](https://github.com/Flowseal/tg-ws-proxy), [QRCoder](https://github.com/codebude/QRCoder),
[Cygwin](https://cygwin.com/).

## Support

Zapret Control Panel is free to use. There are no paid versions or paid features. Voluntary
donations support development only; they do not purchase the software, a licence, or
guaranteed support. If you find it useful, you can optionally support the project on
[Boosty](https://boosty.to/taeno/donate) or
[DonationAlerts](https://www.donationalerts.com/r/taeno).
Unavailable donation links do not affect the free use of the application.
