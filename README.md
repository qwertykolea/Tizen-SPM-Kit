<p align="center">
  <img src="src/decrypt_spm.Service/shared/res/icon.png" alt="Tizen SPM Kit" width="110" />
</p>

<h1 align="center">Tizen SPM Kit</h1>

<p align="center">
  <b>English</b> ·
  <a href="README.ru.md">Русский</a>
</p>

<p align="center">
  <b>Diagnostics, USB storage management, and on-device package toolkit for Samsung Smart TVs (<a href="https://www.tizen.org/">Tizen OS</a> 4.0+).</b><br>
  Inspect deep factory telemetry, manage USB drives from a built-in Web UI (<code>:8088</code>), and process your own <code>.spm</code> / <code>.tmg</code> packages locally via the TV's native <code>libappdrm</code>.
</p>

<p align="center">
  <img alt="Samsung TV" src="https://img.shields.io/badge/Samsung%20TV-Tizen%204.0%2B-00b4d8?style=for-the-badge&amp;labelColor=1f2430">
  <img alt="Toolkit" src="https://img.shields.io/badge/Toolkit-Diagnostics%20%2B%20USB%20%2B%20SPM-10b981?style=for-the-badge&amp;labelColor=1f2430">
  <img alt="Interface" src="https://img.shields.io/badge/Interface-TV%20UI%20%2B%20Web%20UI%20(:8088)-3b82f6?style=for-the-badge&amp;labelColor=1f2430">
  <img alt="Stack" src="https://img.shields.io/badge/Stack-C%23%20%2F%20Tizen.NET-8b5cf6?style=for-the-badge&amp;labelColor=1f2430">
  <a href="LICENSE"><img alt="License" src="https://img.shields.io/badge/License-MIT-64748b?style=for-the-badge&amp;labelColor=1f2430"></a>
</p>

<p align="center">
  <a href="https://github.com/qwertykolea/Tizen-SPM-Kit/releases/latest"><img alt="Release" src="https://img.shields.io/github/v/release/qwertykolea/Tizen-SPM-Kit?style=for-the-badge&amp;labelColor=1f2430&amp;label=Release&amp;color=3b82f6"></a>
  <a href="https://github.com/qwertykolea/Tizen-SPM-Kit/releases"><img alt="Downloads" src="https://img.shields.io/github/downloads/qwertykolea/Tizen-SPM-Kit/total?style=for-the-badge&amp;labelColor=1f2430&amp;label=Downloads&amp;color=2ea44f"></a>
  <a href="https://deepwiki.com/qwertykolea/Tizen-SPM-Kit"><img alt="Ask DeepWiki" src="https://img.shields.io/badge/DeepWiki-Ask%20AI-1e293b?style=for-the-badge&amp;labelColor=1f2430"></a>
  <a href="https://codewiki.google/github.com/qwertykolea/Tizen-SPM-Kit"><img alt="Google Code Wiki" src="https://img.shields.io/badge/Google%20Code%20Wiki-Docs-4285F4?style=for-the-badge&amp;labelColor=1f2430&amp;logo=google&amp;logoColor=white"></a>
  <a href="https://gitdiagram.com/qwertykolea/Tizen-SPM-Kit"><img alt="GitDiagram" src="https://img.shields.io/badge/GitDiagram-Architecture-0ea5e9?style=for-the-badge&amp;labelColor=1f2430"></a>
  <a href="https://explaingithub.com/qwertykolea/Tizen-SPM-Kit"><img alt="ExplainGitHub" src="https://img.shields.io/badge/ExplainGitHub-Explore-8b5cf6?style=for-the-badge&amp;labelColor=1f2430"></a>
</p>


<p align="center">
  <a href="#features"><b>Features</b></a> ·
  <a href="#screenshots">Screenshots</a> ·
  <a href="#formats">Formats</a> ·
  <a href="#installation">Installation</a> ·
  <a href="#remote">Remote</a> ·
  <a href="#architecture">Architecture</a> ·
  <a href="#rest-api">REST API</a> ·
  <a href="#security">Security</a> ·
  <a href="#legal">Legal</a> ·
  <a href="#troubleshooting">Troubleshooting</a>
</p>

> [!CAUTION]
> **No Authentication — Local Trusted Network Only!**
> Tizen SPM Kit runs an **unauthenticated, unencrypted HTTP server (`:8088`)** bound to all TV network interfaces, with **boot autostart enabled by default**. Anyone who can reach `<tv-ip>:8088` can decrypt packages, read/upload/delete files on connected USB drives, view TV diagnostics (`SN`, MAC), or stop the service. **Never expose port `8088` to the internet** — use VLAN segmentation, router firewall rules, or a VPN / authenticated HTTPS reverse proxy. See [Security](#-security) for details.

---

<a id="features"></a>
## ✨ Key Features

- 🔍 **Deep Hardware & Factory Telemetry**: reads Samsung factory data (`MN`, `PD`, `SN`, `FW`, `FC`, `MI`, `LS`, `MA`), physical HDMI & audio jack device-tree nodes, live CPU/RAM/Wi-Fi/Bluetooth metrics, installed apps (SQLite), archive inspection (`/api/inspect`), and `.json`/`.txt` export.
- 🌐 **Embedded Web UI (`http://<tv-ip>:8088`)**: browse TV drives, toggle **Show All Files** with live search, interactively **Upload files/folders to USB** (`+ New Folder`), safely delete USB files, drag-and-drop personal packages or `userwidget/` folders from PC, and stream syntax-highlighted logs with level/text filters (SSE + `.log` export).
- 📺 **Unified TV On-Screen UI**: high-contrast dark theme with QR code, compact `tabular-nums` CPU/RAM chips, smooth 1s wall-clock, progress bar, **Show All Files**, **Show Internal**, **Autostart: ON/OFF**, and **Exit** modal (**Close Window** vs **Stop Service & Exit**).
- 🔐 **On-Device Package Decryption (`libappdrm`)**: for **legitimately acquired packages on your own TV** — processes `.spm`, `.tmg`, nested `.zip` → `.tmg` containers, and `.zip` / `.wgt` archives locally using the TV's native `libappdrm` runtime with independent **Output: .ZIP / .WGT** switches and live **Cancel**. **No keys are ever extracted or distributed.**
- 🛡️ **Background Service Reliability**: bundles `tizenspmkt.SpmService` and `tizenspmkt.SpmServiceUi` into one `.wgt` package with strict **Autostart: OFF** cold-boot filtering, Web UI **⏹ Stop** button, 30s self-healing HTTP `Watchdog`, `OnLowMemory` GC, 2s batched `LogFile`, and a crash-only recovery banner.

---

<a id="screenshots"></a>
## 🖼️ Screenshots

<p align="center">
  <img src="docs/tv-ui.png" alt="Tizen SPM Kit TV On-Screen UI" width="820" /><br>
  <sub><b>TV On-Screen UI (1920×1080)</b></sub>
</p>

<details>
<summary>📸 More Screenshots (7)</summary>

<p align="center">
  <img src="docs/web-ui.png" alt="Tizen SPM Kit Web UI and USB Drive Manager" width="820" /><br>
  <sub><b>Web UI &amp; USB Drive Manager</b></sub>
</p>

<p align="center">
  <img src="docs/web-diagnostics.png" alt="Tizen SPM Kit Hardware Diagnostics and Factory Telemetry" width="820" /><br>
  <sub><b>TV Diagnostics &amp; Factory Telemetry</b></sub>
</p>

<p align="center">
  <img src="docs/web-diag-hardware.png" alt="Tizen SPM Kit Connected Devices and Ports" width="820" /><br>
  <sub><b>Connected Hardware &amp; Ports</b></sub>
</p>

<p align="center">
  <img src="docs/web-diag-apps.png" alt="Tizen SPM Kit Installed Apps" width="820" /><br>
  <sub><b>Installed Applications</b></sub>
</p>

<p align="center">
  <img src="docs/web-upload-modal.png" alt="Tizen SPM Kit Interactive USB Upload Modal" width="820" /><br>
  <sub><b>Interactive USB Upload</b></sub>
</p>

<p align="center">
  <img src="docs/web-inspect-modal.png" alt="Tizen SPM Kit Archive Inspector Modal" width="820" /><br>
  <sub><b>Archive Inspector</b></sub>
</p>

<p align="center">
  <img src="docs/tv-ui-exit-modal.png" alt="Tizen SPM Kit TV Exit Modal" width="820" /><br>
  <sub><b>TV Exit Menu</b></sub>
</p>

</details>

---

<a id="formats"></a>
## 📦 Supported Formats

| Input | Handling | Output |
|---|---|---|
| **`.tmg`** | Matched with `widget.license` (or embedded license), decrypted via `libappdrm`, unpacked & repacked | `.zip` or `.wgt` |
| **`.spm`** (single or batch) | Matched with `.license`, decrypted via `libappdrm`, packed into timestamped archive with original filenames | `.zip` or `.wgt` |
| **`.zip` → `.tmg` + `.license`** | Extracted, matched inside container, hardware-decrypted, and repacked | `.zip` or `.wgt` |
| **`.zip` / `.wgt`** | Inspected (`/api/inspect`), licenses cleaned, or encrypted entries decrypted | `.zip` or `.wgt` |
| **`.license`** | Auto-matched by directory hierarchy (`LicenseResolver`); downloadable in Web UI | `.license` |

---

<a id="installation"></a>
## 🚀 Installation & Releases

| Method | Best For | Notes |
|---|---|---|
| **Pre-built `.wgt` from [Releases](../../releases/latest) (Recommended)** | Retail TVs (no SDK needed) | Download `TizenSpmKit_v<version>.wgt` and install via **[Apps2Samsung](https://github.com/Apps2Samsung/Apps2Samsung)** |
| **Build from source + [Apps2Samsung](https://github.com/Apps2Samsung/Apps2Samsung)** | Latest `main` changes | Run `scripts\build.ps1`, then sign & install with your Samsung Account |
| **Custom `.p12` + `deploy-tv.ps1`** | Developers with Tizen certs | Builds, signs, and deploys over LAN via SDB (`:26101`) |

1. **Get `TizenSpmKit_v<version>.wgt`:** download the latest package from [Releases](../../releases/latest), or build it from source:
   ```powershell
   powershell -ExecutionPolicy Bypass -File scripts\build.ps1 -Configuration Release
   ```
2. **Sign & install:** enable [Developer Mode](https://developer.samsung.com/smarttv/develop/getting-started/using-sdk/tv-device.html) on the TV, then install the `.wgt` via **[Apps2Samsung](https://github.com/Apps2Samsung/Apps2Samsung)** (`Custom WGT`).
3. **Open Web UI:** navigate to `http://<tv-ip>:8088` in any browser on your local network (logged on service startup and shown as a QR code on TV).

<details>
<summary>🔧 Advanced: Signing and deploying with custom .p12 certificates via SDB</summary>

Set `TIZEN_AUTHOR_P12`, `TIZEN_DIST_P12`, and `TIZEN_CERT_PASS` (or pass `-SignWithDefault` to `build.ps1` for local debug only — default SDK test certs do not enable retail boot autostart):
```powershell
powershell -ExecutionPolicy Bypass -File scripts\build.ps1 -Configuration Release
powershell -ExecutionPolicy Bypass -File scripts\deploy-tv.ps1 192.168.1.100
```

</details>

---

<a id="remote"></a>
## 🎮 Remote Control Shortcuts

| Remote Button | Action |
|---|---|
| **D-Pad Up / Down** | Navigate files or switch between action bar and list |
| **D-Pad Left / Right** | Switch action buttons or select storage drive |
| **OK / Enter** | Toggle package checkbox or trigger selected button |
| **Red** | Toggle output format (`.ZIP` / `.WGT`) or cancel active decryption |
| **Play / Pause / Green** | Decrypt selected packages |
| **Yellow** | Select all / Deselect all packages |
| **Blue** | Toggle **Show Internal** partitions |
| **Return / Back** | Open/close Exit modal (**Close Window** / **Stop Service & Exit**) |

---

<a id="architecture"></a>
## 🏗️ Architecture

```text
spm/
├── src/
│   ├── decrypt_spm.Core/          # Cross-platform core library (.NET Standard 2.0)
│   │   ├── Common/                # AppConstants, JsonWriter, JsonReader, LocalNetworkInfo, SafeExecutor
│   │   ├── Engine/                # DecryptionEngine, ArchiveDecryptionWorkflow
│   │   ├── Models/                # StorageModels, DecryptionModels, TvInfoModel, TvSystemSettingsInfo
│   │   ├── Qr/                    # Native C# PNG QR Code generator
│   │   ├── Server/                # TvHttpServer (*.Decryption, *.Diagnostics, *.Storage, *.Streaming), StorageAccessPolicy, WebUiContent, MultipartParser
│   │   ├── Services/              # AutostartService, Detectors (SerialNumberResolver, TizenSqliteHelper), LicenseResolver, ZipArchiveService, StorageScannerService
│   │   └── Web/                   # Modular Web UI assets (index.html, app.css, js/*.js)
│   │
│   └── decrypt_spm.Service/       # Background Tizen ServiceApplication (Tizen.NET API4)
│       ├── shared/res/            # Application icons and assets
│       ├── tizen-manifest.xml     # Tizen service manifest (on-boot & launch_on_event)
│       └── Program.cs             # Service lifecycle, cold-boot allowlist, telemetry & crash hooks
│
├── wgt/                           # TV UI shell (res/wgt/)
│   ├── config.xml                 # Widget config (author: Tizen SPM Kit)
│   └── index.html                 # ES5 TV UI that wakes Service, renders QR & controls decryption
│
├── docs/                          # Anonymized UI screenshots for README
├── tests/
│   └── decrypt_spm.Tests/         # Unit Tests (xUnit, .NET 11)
│
├── scripts/
│   ├── build.ps1                  # Unified build, XML validation, test & WGT packager
│   ├── sign-wgt.proj              # MSBuild signing helper for custom .p12 certificates
│   └── deploy-tv.ps1              # SDB deployment & diagnostics for signed WGT
│
└── dist/
    └── TizenSpmKit_v<version>.wgt  # Ready-to-install .wgt package (unsigned by default)
```

Built with [.NET](https://dotnet.microsoft.com/) and [Tizen.NET](https://github.com/Samsung/Tizen.NET).

---

<a id="rest-api"></a>
## 🔌 REST API & Automation

<details>
<summary>📡 View all HTTP endpoints (:8088)</summary>

| Category | Method & Path | Purpose |
|---|---|---|
| **Web UI & Service** | `GET /`, `GET /app.css`, `GET /app.js` | Serves Web UI HTML and gzipped immutable CSS/JS assets |
| | `GET /api/health` | Runtime health, platform, DRM library & data dir status |
| | `GET /api/status` | Version, port, `autostartEnabled`, `previousRun`, `recoveryDismissed` |
| | `GET / POST /api/autostart` | Read or toggle boot autostart (`{"enabled":true\|false}`) |
| | `POST /api/service/stop` | Cancels active decryption and stops the background service *(pass `-d "{}"` in `curl`)* |
| | `POST /api/recovery/dismiss` | Dismisses the crash recovery banner for the current session *(pass `-d "{}"` in `curl`)* |
| | `GET /api/qr` | Generates PNG QR code for `http://<tv-ip>:8088` |
| | `GET /api/metrics` | Live CPU % and RAM usage |
| **Decryption** | `POST /api/remote-decrypt` | Multipart upload decrypt from browser; streams `.zip` / `.wgt` |
| | `POST /api/decrypt-tv` | Decrypts selected files/archives on TV storage (`format: zip\|wgt`) |
| | `POST /api/decrypt/cancel` | Requests cancellation of the active decryption job *(pass `-d "{}"` in `curl`)* |
| | `GET / POST /api/inspect` | Previews archive entries & manifests before decrypting |
| | `GET / DELETE /api/history` | Reads or clears persistent operation history |
| **Storage & USB** | `GET /api/storages` | Lists removable USB drives and internal partitions |
| | `GET /api/scan?path=...&all=1` | Scans packages, licenses, archives, and optional `otherFiles` (cap 500) |
| | `GET /api/storage/download?path=...` | Downloads a package, archive, or `.license` file from TV storage |
| | `GET /api/storage/dirs?path=...&root=...` | Lists USB subdirectories & free space for interactive upload |
| | `POST /api/storage/mkdir` | Creates a new subfolder inside removable USB storage |
| | `POST /api/storage/upload?path=...&overwrite=1` | Multipart upload of files/folders into removable USB storage |
| | `POST / DELETE /api/storage/delete` | Safely deletes a file inside removable USB storage |
| **Telemetry & Logs** | `GET /api/tv-info` (`?summary=1`) | Returns full or summary hardware & factory telemetry JSON |
| | `GET /api/tv-info/export?format=json\|txt` | Exports full TV telemetry report as `.json` or `.txt` |
| | `POST /api/telemetry/serial` | Synchronizes verified TV serial number into telemetry cache |
| | `GET /api/logs` | Returns recent in-memory log lines |
| | `GET /api/logs/previous` (`?raw=1`) | Reads previous session log (`previous.log`) |
| | `GET /api/logs/export` | Downloads current session logs as `.log` |
| | `GET /api/logs/stream` | Server-Sent Events (SSE) stream for live logs and progress |

</details>

<details>
<summary>⚡ Quick curl examples (PC decrypt, USB upload/decrypt, telemetry)</summary>

**1. Headless PC → TV Hardware Decrypt:**
```bash
curl -f -X POST "http://192.168.1.100:8088/api/remote-decrypt?format=zip" \
  -F "file=@app.tmg" \
  -F "file=@widget.license" \
  -o app_decrypted.zip
```

**2. USB Upload → On-TV Decrypt → Download:**
```bash
curl -f -X POST "http://192.168.1.100:8088/api/storage/upload?path=/opt/media/USBDriveA1/tizen&overwrite=1" \
  -F "file=@app.tmg" -F "file=@widget.license"

curl -f -X POST "http://192.168.1.100:8088/api/decrypt-tv" \
  -H "Content-Type: application/json" \
  -d '{"paths":["/opt/media/USBDriveA1/tizen/app.tmg"],"format":"zip"}'

curl -f "http://192.168.1.100:8088/api/storage/download?path=/opt/media/USBDriveA1/tizen/widget.license" -o widget.license
```

**3. Monitoring / Home Assistant / Telemetry Snapshot:**
```bash
curl -s "http://192.168.1.100:8088/api/health"
curl -s "http://192.168.1.100:8088/api/metrics"
curl -f "http://192.168.1.100:8088/api/tv-info/export?format=json" -o tv-diagnostics.json
```

</details>

---

<a id="security"></a>
## 🔒 Security

> [!CAUTION]
> **No Authentication & Plaintext HTTP (`:8088`)**
> `TvHttpServer` binds `HttpListener` to `http://*:8088/` with **no login, password, API token, or TLS**. Any device that can reach port `8088` on your TV can decrypt packages, read `.license` and package files, upload/create folders/delete files on connected USB drives, read sensitive TV telemetry (`SN`, MAC, Wi-Fi/network details, installed apps), toggle autostart, or stop the background service.

### 🚀 Boot Autostart Enabled by Default

> [!IMPORTANT]
> **Autostart is `ON` by default (`AutostartService`):** when the package is signed with a retail Samsung TV certificate, the background service starts automatically after TV boot and opens `:8088` on the local network. If you only use Tizen SPM Kit occasionally, switch **Autostart: OFF** in the TV UI or Web UI header (and stop the active session via **⏹ Stop** or **Stop Service & Exit**).

### 🛡️ Built-in Safeguards

- **USB-Only Write/Delete Sandbox (`StorageAccessPolicy`):** upload, folder creation (`mkdir`), and delete operations are strictly restricted to removable USB mount points (`/opt/media/*`, `/media/*`, `/mnt/media_rw/*`, `/var/run/media/*`); internal Tizen OS partitions are read-only.
- **Path Traversal & Symlink Containment:** validates paths against allowed roots, rejects `..`, UNC, and root paths, resolves Linux `realpath` on targets, and sanitizes download filenames.
- **LAN-Only Browser CORS & Origin Filtering:** blocks cross-origin browser requests (`POST`, `DELETE`, `PUT`, and sensitive `GET` routes) from public websites, allowing only RFC 1918 private IPs, link-local, `localhost`/`.local`, and loopback, alongside `X-Frame-Options: DENY` and `X-Content-Type-Options: nosniff`. *(Note: protects against malicious websites in your browser, not against non-browser clients like `curl` on the same LAN.)*
- **Resource & Archive Guards:** enforces a 400 MB multipart upload cap, 2 GB extracted size limit with a compression-ratio zip-bomb guard, free-space pre-checks, and single heavy-operation locking.

### ✅ Recommended Network Hardening

- **Never expose `:8088` to the internet** — do not enable port forwarding, DMZ, or UPnP for the TV.
- **Network segmentation (VLAN / IoT subnet):** place the TV in a dedicated VLAN and allow TCP `8088` in your router firewall only from trusted admin hosts.
- **Remote access:** tunnel over WireGuard/Tailscale or place an authenticated HTTPS reverse proxy (Nginx / Caddy / Traefik with TLS + auth) in front of the TV.
- **Disable Autostart when idle:** keep **Autostart: OFF** unless you need always-on LAN access.
- **Redact diagnostics before sharing:** exported `.json`/`.txt` reports include TV `SN`, MAC address, and network details.

---

<a id="legal"></a>
## ⚖️ Legal Notice & Disclaimer

> [!IMPORTANT]
> **Intended Use Only — No Piracy**
> **Tizen SPM Kit** is an independent, open-source diagnostics, USB management, and package-inspection toolkit intended **exclusively for educational research, device interoperability, personal backup, and working with legitimately acquired software or content on Samsung Smart TVs that you own**.
>
> The authors **strictly condemn and do not support software piracy, copyright infringement, or unauthorized redistribution** of third-party applications or protected media. Do not use this tool on packages you do not have legal rights to access or back up, and never redistribute third-party decrypted packages.

- **On-Device Native Execution Only:** All package processing runs locally on your own TV via Samsung's standard system `libappdrm` runtime using the device's own local license files. This project **does not extract, store, crack, or distribute cryptographic keys, certificates, or third-party copyrighted packages** (GitHub Releases distribute only the open-source Tizen SPM Kit `.wgt` itself).
- **Smart TV Interoperability & Research Context:** In the United States, the U.S. Copyright Office periodically evaluates **DMCA Section 1201** exemptions concerning Smart TV firmware, interoperability, security research, and lawful access on user-owned devices — see the [U.S. Copyright Office Section 1201 Rulemaking](https://www.copyright.gov/1201/) and the [Software Freedom Conservancy Section 1201 Smart TV Submission](https://copyright.gov/1201/2014/petitions/Software_Freedom_Conservancy_1201_Initial_Submission_2014.pdf#1) for public legal background.
- **Disclaimer of Liability:** This software is provided **"AS IS"**, without warranty of any kind, under the [MIT License](LICENSE). The authors and contributors are not responsible for any misuse, unlawful activity, device damage, or violation of third-party terms of service. Users are solely responsible for complying with all applicable local, national, and international laws.

---

<a id="troubleshooting"></a>
## 🛠️ Troubleshooting

<details>
<summary>Autostart does not trigger after cold TV boot</summary>

1. Retail Samsung TVs block `on-boot` / `launch_on_event` for packages signed with Tizen SDK test certificates — sign `TizenSpmKit_v<version>.wgt` with a real Samsung TV certificate (e.g., via **[Apps2Samsung](https://github.com/Apps2Samsung/Apps2Samsung)**) bound to your TV's DUID.
2. Verify **Autostart: ON** in the TV UI or Web UI header, then wait ~1 minute after Smart Hub finishes booting.

</details>

<details>
<summary>How Autostart: OFF works</summary>

When **Autostart: OFF** is set, any cold boot or system launch is logged to `previous.log` (`[Autostart] Blocked cold boot launch`) and exits immediately without opening `:8088`. Launching **Tizen SPM Kit** manually from the TV app list still starts the service normally. To stop a running session right away, use **⏹ Stop** in Web UI or **Stop Service & Exit** on TV.

</details>

<details>
<summary>Cannot open Web UI from browser</summary>

- Confirm your PC/phone and TV are on the same local subnet, the TV is powered on, and the service was not stopped manually.
- If Chromium prompts for **Local Network Access** (Private Network Access), allow it.

</details>

<details>
<summary>Hardware Serial Number (SN) is hidden after Apps2Samsung install</summary>

Samsung Tizen 6.0+ restricts third-party apps on the TV from reading the hardware `SN` directly (when unavailable, the `SN` row is simply hidden). To sync `SN` permanently into `tv_serial.txt` on the TV, run one command from any PC on the same LAN while the **TV is powered ON (not in standby)**:

**PowerShell (Windows):**
```powershell
$tv = "192.168.1.100"
if ((Invoke-WebRequest "http://${tv}:9110/ip_control" -UseBasicParsing).Content -match '<serialNumber>([^<]+)</serialNumber>') {
  Invoke-RestMethod -Method Post "http://${tv}:8088/api/telemetry/serial" -Body $Matches[1].Trim()
}
```

**Bash (`curl`, Linux / macOS):**
```bash
TV="192.168.1.100"
SN=$(curl -fsS "http://$TV:9110/ip_control" | sed -n 's/.*<serialNumber>\([^<]*\)<\/serialNumber>.*/\1/p')
[ -n "$SN" ] && curl -fsS -X POST "http://$TV:8088/api/telemetry/serial" -d "$SN"
```

> Or send your TV's serial number manually (from **Settings → Support → About This TV**, 8–32 letters/digits):
> `curl -fsS -X POST "http://192.168.1.100:8088/api/telemetry/serial" -d "0A1B2C3D4E5F6G7"`

</details>

<details>
<summary>Connected USB flash drive or external HDD is not visible in Web UI</summary>

On most Samsung Smart TVs, when the TV enters **standby** (Instant On), the system either cuts `5V` USB port power or unmounts external volumes (`/opt/media/USBDrive*`) — even though the background service on `:8088` may remain reachable (behavior varies by model and port, e.g. dedicated `5V 1A HDD` ports). Power the **TV ON (screen awake)** and click **Refresh Drives** in Web UI to mount and access connected USB storage.

</details>

<details>
<summary>Why USB Upload / New Folder / Delete are blocked on internal partitions</summary>

`StorageAccessPolicy` restricts write, mkdir, and delete operations strictly to removable USB mount points (`/opt/media/*`, `/media/*`, `/mnt/media_rw/*`, `/var/run/media/*`) to protect Tizen OS partitions.

</details>

---

## 📄 License

Licensed under the [MIT License](LICENSE). Contributions, forks, and modifications are welcome.
