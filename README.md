<p align="center">
  <img src="docs/app.png" width="104" alt="NetEngine">
</p>

<h1 align="center">NetEngine</h1>

<p align="center">
  <strong>English</strong> · <a href="README.ru.md">Русский</a>
</p>

<p align="center">
  <strong>Per-app internet split routing for Windows.</strong><br>
  Any available network — Wi-Fi, Ethernet, phone USB tethering or a VPN adapter — gets its own app route.
  Steam over one link, torrents over another (and around the VPN), everything else as usual.
</p>

<p align="center">
  <a href="https://github.com/7portside/netengine/actions/workflows/ci.yml"><img src="https://github.com/7portside/netengine/actions/workflows/ci.yml/badge.svg" alt="CI"></a>
  <a href="https://github.com/7portside/netengine/releases/latest"><img src="https://img.shields.io/github/v/release/7portside/netengine?color=22d3ee" alt="Release"></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-MIT-22d3ee.svg" alt="MIT"></a>
  <img src="https://img.shields.io/badge/platform-Windows%2010%2F11%20x64-6366f1.svg" alt="Windows 10/11 x64">
  <img src="https://img.shields.io/badge/.NET-9-512bd4.svg" alt=".NET 9">
</p>

> **This is not net-merge and not a VPN.** NetEngine does not bond several links into one faster pipe and does not encrypt traffic. It solves a different problem: every app gets its own network. Adapter auto-discovery, real internet probes and fallback routing are inspired by net-merge, but the routing core here is per-app.

![NetEngine dashboard](docs/screenshots/dashboard.png)

## Features

- **Automatic discovery of every available connection.** Wi-Fi, Ethernet, phone USB tethering (RNDIS), and VPN adapters (WireGuard, Wintun, OpenVPN and others via configurable name patterns). Any discovered adapter can be a rule target — binding is not tied to a single connection type. Service NDIS filter miniports (QoS, WFP, Native WiFi Filter) are hidden automatically.
- **Real internet reachability per adapter.** A TCP handshake pinned to a specific interface (`IP_UNICAST_IF` / `IPV6_UNICAST_IF`). Targets, timeout, interval and the probe itself are configurable.
- **Per-app rules.** Match process names (`steam.exe`, `qbittorrent.exe`, wildcards like `gameoverlayui*.exe`), an executable path, or both. A rule can target an adapter, the system route, or block traffic completely.
- **Full fallback control.** When the chosen adapter disappears, a rule can block traffic, fall back to the system route (which may be a VPN), or switch to a backup adapter. Strict mode refuses non-local sockets if binding to the adapter fails.
- **“All other apps” network (catch-all).** Choose one adapter in Settings and every user process without an explicit rule — browser, games, launchers, console tools — is attached to that network automatically, even when Windows' default route points elsewhere. Explicit rules always win. System services, other users' processes and protected processes stay on the system route.
- **“Bypass VPN” toggle.** Torrents go directly through the chosen physical adapter while everything else stays in the VPN. If the adapter dies while a VPN is active, the rule stops traffic instead of leaking it into the VPN. See [VPN bypass in detail](#vpn-bypass-in-detail).
- **One-click templates:** Steam and torrent clients. A template fills in processes and suggests the current default adapter; you can pick any other network — Wi-Fi, Ethernet, USB tether or VPN — in the same dialog.
- **Live status.** Speed and sparkline per adapter, routed and blocked socket counts per rule, attached PIDs and injection errors.
- **Managed from the UI.** Launch an app straight through its rule (with arguments and working directory), attach a rule to already-running processes, toggle and reorder rules (higher = higher priority), and get conflict warnings.
- **Installer, portable archive, tray, autostart, logs, diagnostics.** A per-user installer (no admin required) or a portable ZIP, minimize to tray, optional sign-in autostart, rule export/import and a local diagnostics ZIP (never uploaded).

## Screenshots

| Rules and live counters | Rule editor |
|---|---|
| ![Rules](docs/screenshots/rules.png) | ![Rule editor](docs/screenshots/rule-editor.png) |

| Networks | Settings |
|---|---|
| ![Networks](docs/screenshots/networks.png) | ![Settings](docs/screenshots/settings.png) |

## How it works

```mermaid
flowchart LR
    subgraph UI["NetEngine.exe (WPF)"]
        MON["NetworkMonitor<br/>adapters + internet probes"] --> ENG["EngineService<br/>rules → routes"]
        RULES["RuleStore<br/>rules.json"] --> ENG
        ENG --> PUB["RuntimeSnapshot<br/>PIDs, counters, errors"]
    end
    ENG -->|"shared memory<br/>seqlock + heartbeat"| SHIM["shim.dll inside the app process<br/>Winsock hooks"]
    SHIM -->|"IP_UNICAST_IF / IPV6_UNICAST_IF"| NET["Ethernet / Wi-Fi / USB tether / VPN"]
    INJ["ne-inject.exe x64/x86"] -->|"LoadLibraryW + ShimInit"| SHIM
    ENG --> INJ
```

1. **Network monitoring** (`NetworkMonitorService`) collects adapters, addresses, gateways, DNS, byte counters and speeds every N seconds. Active adapters are probed over TCP through their own interface.
2. **Rules** (`RuleStore`) live in `rules.json`. On every pass `EngineService` matches running processes against enabled rules (the first matching rule wins) and resolves a route: `Bind` to an adapter, `System`, or `Block`. If no explicit rule matches and the catch-all network is enabled, the same resolver computes a default route for the process.
3. **Injection.** For a matching process a shared memory block `NetEngine.Shim.v1.<PID>` is created; `ne-inject.exe` of the matching bitness loads `shim.dll` (x64 or x86) and calls `ShimInit`. Launching from the UI does the same to a suspended process before its first instruction runs.
4. **shim.dll** hooks Winsock: `socket`, `WSASocketW/A`, `connect`, `WSAConnect`, `WSAConnectByNameW/A`, `WSAConnectByList`, `sendto`, `WSASendTo`, `WSASendMsg`, `closesocket`, `WSAIoctl` (wrapping `ConnectEx`). Before a new connection or datagram it selects the egress interface with `IP_UNICAST_IF` (IPv4) or `IPV6_UNICAST_IF` (IPv6).
5. **Crash safety.** The route config is read from shared memory via a seqlock. The engine writes a heartbeat every second; if NetEngine is killed or hangs for more than 5 seconds, the shim stops applying the binding and new sockets return to the system route. A clean engine stop removes bindings immediately.

Developer deep dive: [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) (currently in Russian).

## Quick start

![Quick start: pick a template and a network](docs/screenshots/quick-start.png)

1. Download **`NetEngine-Setup-<version>.exe`** from **Releases** and run it (English and Russian UI, per-user install without administrator rights, optional desktop shortcut and autostart). Or grab the portable `NetEngine-win-x64.zip`, unpack it anywhere and run `NetEngine.exe`.
   No administrator rights are needed for normal apps running as your user; for games/launchers started as administrator, use **“Run as administrator”** in the header.
2. Make sure the connections you need are active: Wi-Fi, Ethernet, phone USB tethering (Android: “USB tethering”, iPhone: “Personal Hotspot”) or a VPN. They show up on the dashboard automatically as **WI-FI**, **ETHERNET**, **USB TETHER / PHONE**, or **VPN**.
3. Open **Applications**:
   - **“Torrents template”** → under “Route traffic to” choose any network (USB tether, Wi-Fi, Ethernet, …), keep **“Bypass VPN”** on, fallback **“Block”**, strict mode on → **“Add rule”**. A running qBittorrent/µTorrent/Transmission attaches automatically.
   - **“Steam template”** → choose the network for Steam (the same or another one), optionally set the path to `steam.exe` to enable the launch button → **“Add rule”**. A running `steam.exe` attaches automatically; new downloads use the selected network.
4. **Want all other apps on a specific network?** Open **Settings → “Network for all other apps”**, switch it on, pick the adapter (for example Wi-Fi), choose the fallback and save. Explicit rules (Steam, torrents) still take priority; every other current-user process is routed to the chosen adapter and shown on the dashboard.
5. Check the rule card: green **“Route active”**, and the Processes block shows PIDs and a growing routed-connection counter.

> Existing connections stay on their previous route. Steam may reopen some sockets on its own; if an app keeps a long-lived connection pool, restart it after attaching it to a rule.

## VPN bypass in detail

Many VPN providers prohibit torrent traffic and may throttle, disconnect, or ban accounts. NetEngine does not turn your VPN client off or control it. Instead it **sends the selected app's traffic directly through the physical adapter**, even when the system default route points into the VPN:

- The app's sockets are pinned to the phone/Ethernet interface, so they never use the VPN tunnel. Other apps keep using the VPN.
- The **“Bypass VPN”** toggle adds a safety net: if the chosen adapter disappears while the system default route goes into an active VPN, the rule switches to **Block** instead of the system route. When no VPN is active, the fallback is whatever you selected — block, system route, or another adapter.
- **Strict mode** (on by default in the torrents template) blocks a socket if `setsockopt` with the interface fails, rather than silently letting it use the system route.
- A warning banner appears in the header whenever an active VPN adapter is detected.

**Honest limitations:**

- If the VPN client uses a **kill switch** implemented with WFP filters that block all traffic outside the tunnel, bypass will not work: the VPN itself will block that traffic. Allow direct traffic in the VPN settings (split tunnelling / exclude the app or allow the physical adapter) or run the VPN on your router.
- Bypass works for **new** connections made after the shim is attached. Established connections stay where they were.
- Hostname resolution is done by the Windows DNS Client service over the system route (DNS queries only, not torrent payload). Per-rule DNS is not supported yet.
- Selecting a VPN adapter as the target network does the opposite — it sends the app **into** the VPN; the bypass toggle is unavailable for such rules.

## Rules: fields and behaviour

| Field | Meaning |
|---|---|
| Name | Shown in the UI, logs and tray. |
| Executable | Used by the “Launch” button. Optional if processes are matched by name. |
| Process names | Comma- or newline-separated. Case-insensitive; `*` and `?` wildcards are supported. Names without an extension get `.exe`. |
| Route to | A concrete adapter (including VPN adapters), the system route, or a block. |
| If the network is unavailable | Block / system route / another selected adapter. |
| Backup adapter | Used only with the “another adapter” fallback while the primary is unavailable. |
| Bypass VPN | Available only for a physical (non-VPN) adapter. See above. |
| Strict mode | Block a connection if binding it to the interface fails. When off, a failed bind falls back to the system route. |
| Attach automatically | While the engine is running, attach new matching processes. Turn off to attach manually with the “Attach” button. |
| Launch arguments / working directory | Used by the “Launch” button. |

- **Priority:** explicit rules always win over the catch-all network; if a process matches several explicit rules, the topmost one wins. ↑/↓ buttons reorder rules; overlapping rules produce **Conflict** warnings.
- **Engine switch** in the header pauses routing: all bindings are removed and the already-injected shim sends new sockets over the system route. Starting the engine again re-attaches matching processes.
- The **toggle on a rule card** disables that rule: attached processes move to the system route and new processes are not attached.
- **“Attach”** on a card attaches the rule to already-running matching processes even if automatic attach is disabled.

## Settings

- **Startup:** start the engine when the app starts, start minimized to tray, minimize to tray on close, autostart at Windows sign-in (`HKCU\Software\Microsoft\Windows\CurrentVersion\Run`).
- **Scanning:** process scan and network refresh intervals, internet probe interval/timeout, IPv4/IPv6 target lists, enable/disable probing.
- **Network for all other apps (catch-all):** on/off, target adapter (Wi-Fi, Ethernet, USB tether, VPN), fallback (system route / block / another adapter), strict mode. Shows the live status and number of attached processes right in the settings card and on the dashboard.
- **Routing:** keep localhost and private LAN traffic on the system route (loopback, link-local, RFC1918/ULA); default strict mode for new rules.
- **VPN:** case-insensitive substrings used to recognise VPN adapters by name/description.
- **Maintenance:** data folder, diagnostics ZIP, rule export/import, relaunch as administrator.

## Where data is stored

Default: `%LOCALAPPDATA%\NetEngine`.

| File | Purpose |
|---|---|
| `settings.json` | Application settings. |
| `rules.json` | Rules (hand-editable JSON with comments and trailing commas). |
| `logs\netengine.log` | Rolling log (2 MB + `.old`). |
| `logs\shim-<PID>.log` | Shim debug log (only when `NETENGINE_SHIM_DEBUG=1`). |
| `diagnostics\` | Local ZIP reports. |

Set the `NETENGINE_DATA_DIR` environment variable to use a different data folder (handy for tests and portable setups). The uninstaller removes the program but keeps your rules and settings in `%LOCALAPPDATA%\NetEngine`.

## Building from source

Requirements:

- Windows 10/11 x64;
- [.NET SDK 9](https://dotnet.microsoft.com/download);
- CMake 3.20+, Ninja and MSVC (Visual Studio 2022 Build Tools with the “Desktop development with C++” workload);
- [Inno Setup 6](https://jrsoftware.org/isdl.php) (`winget install JRSoftware.InnoSetup`) to build the installer (`-Publish`).

```powershell
git clone https://github.com/7portside/netengine.git
cd netengine

# 1. Native components: artifacts\native\x64 and artifacts\native\x86
.\scripts\build-native.ps1

# 2. Build the app and run unit tests
dotnet build NetEngine.sln -c Release
dotnet test tests\NetEngine.Core.Tests\NetEngine.Core.Tests.csproj -c Release

# 3. Everything + self-contained publish, ZIP and installer:
#    dist\NetEngine-win-x64\, dist\NetEngine-win-x64.zip,
#    dist\NetEngine-Setup-<version>.exe and .sha256 files
.\scripts\build.ps1 -Publish
```

`scripts\build.ps1` supports `-SkipNative`, `-SkipTests`, `-Publish`. The scripts intentionally contain ASCII only so they work in both Windows PowerShell 5.1 and PowerShell 7. `build-native.ps1` runs MSVC via `vcvarsall.bat` with a minimal PATH and builds with Ninja, which is robust on local machines and GitHub runners.

**Manual routing smoke test** (launches the built-in `curl.exe` x64 and x86 with the injected shim; requires the native runtime to be built):

```powershell
dotnet run --project tests\NetEngine.E2E
```

It checks binding to an active adapter, loopback while bound, failure when bound to a real but unrouted adapter, block mode, the 32-bit shim, and the stale-heartbeat fallback to the system route. The final line is `E2E PASSED`.

> If an app with `shim.dll` injected is still running, the `shim.dll` file in the build folder is locked. Close/restart that app before rebuilding; for releases, unpack the new version into a different folder.

## Project structure

```
src/NetEngine.Core/          core: models, rules, resolver, network monitor, engine, config, diagnostics
src/NetEngine.App/           WPF app: dark UI, tray, rule editor, settings
native/shim/                 shim.dll: Winsock hooks, shared memory, seqlock, heartbeat
native/injector/             ne-inject.exe: LoadLibraryW + ShimInit in the target process
native/third_party/minhook/  MinHook 1.3.4 (BSD-2-Clause), vendored
installer/NetEngine.iss      Inno Setup installer (English + Russian)
tests/NetEngine.Core.Tests/  unit tests (xUnit)
tests/NetEngine.E2E/         manual end-to-end routing test with real injection
scripts/                     native/managed build, installer, publishing, icon generation
docs/                        architecture (RU), troubleshooting (RU), screenshots
.github/workflows/           CI and tagged release builds (ZIP + installer)
```

## Limitations and warnings

- **Windows 10/11 x64 only.** Target processes can be x64 or x86; ARM64 processes are not supported yet.
- **New connections only.** Injecting into an already-running process does not move existing sockets; apps with persistent connection pools may need a restart. This applies to the catch-all network as well.
- **Catch-all scope.** The “all other apps” option attaches only processes running as your Windows user that can accept DLL injection. Windows services (SYSTEM/LocalService/NetworkService), other users' processes, Windows shell helpers and protected/sandboxed apps remain on the Windows system route; background injection failures are intentionally not shown as rule errors (only in the debug log). Existing attachments are updated automatically when the chosen adapter goes down or returns, following the selected fallback.
- **A single TCP stream is not accelerated.** This is splitting, not bonding. Many connections (torrents, download managers, Steam) are distributed according to your rules.
- **Browser/CEF sandboxes.** Child processes such as `steamwebhelper.exe` may run in a restricted sandbox and reject `LoadLibrary` (error 126). The Steam template therefore attaches only `steam.exe`, which performs the downloads. You can leave sandboxed helpers out of rules; errors for them are shown on the card and in the log. Manual DLL mapping without `LoadLibrary` is on the roadmap.
- **Antivirus and SmartScreen.** DLL injection is a technique that often triggers heuristics. The installer and binaries are **not code-signed yet**: SmartScreen may warn about an unknown publisher. Code signing is required before broader public distribution; the source is fully open.
- **VPN kill switch** may block bypass (see above).
- **DNS** is resolved by the Windows DNS Client service, not through the app's chosen adapter.
- **Privileges.** Processes of your own user at the same integrity level need no admin rights. For apps started as administrator, relaunch NetEngine as administrator.
- **`shim.dll` stays loaded in the target process until it exits.** After stopping the engine or after a NetEngine crash, the hooks remain in the address space but stop applying the binding (System mode / heartbeat); the DLL is fully unloaded when the app restarts. Because of this, updating the installer while games or torrent clients are attached may require closing them or rebooting.

## Privacy and security

NetEngine has no accounts, telemetry or servers of its own. It sends traffic only through the adapters you select. The only outbound connections it makes are the internet probes to the addresses you configure (by default `1.1.1.1:443`, `8.8.8.8:443`, `223.5.5.5:443` and their IPv6 counterparts). The diagnostics ZIP is created locally and never uploaded. See [SECURITY.md](SECURITY.md) (Russian).

## Troubleshooting

A short guide lives in [docs/TROUBLESHOOTING.md](docs/TROUBLESHOOTING.md) (Russian). If something does not work, check the **Log** page and the rule card first: injection errors and the reason an adapter is considered unavailable are shown there.

## Roadmap

- [x] Windows installer (Inno Setup) with English/Russian UI.
- [x] Built-in “network for all other apps” catch-all control (route all unlisted user apps via a chosen adapter without changing Windows interface metrics manually).
- [ ] Code signing for the app, injector, shim and installer.
- [ ] Manual mapping of `shim.dll` or WFP filters to work with sandboxes and protected processes without `LoadLibrary`.
- [ ] Per-rule DNS through the selected adapter.
- [ ] More templates: browsers, Discord, cloud drives, game launchers.
- [ ] CLI for automation and rule import.
- [ ] Localization of the application UI (EN/RU) and a light theme.
- [ ] ARM64 injector.

## Contributing and license

Issues and PRs are welcome — see [CONTRIBUTING.md](CONTRIBUTING.md) (Russian). Licensed under the [MIT License](LICENSE). Third-party components are listed in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

---

<p align="center"><sub>NetEngine · split and route</sub></p>
