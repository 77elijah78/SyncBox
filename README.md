# SyncBox

Windows desktop app that captures the screen, an application window, or live system audio
and streams synchronized colours to an addressable LED strip over USB serial or the
firmware's Wi-Fi **Telnet** link on TCP port 23. The interface is written for Persian
speakers first: **Persian is the default language** and the layout opens right to left,
with English one switch away.

## Build and run

```
dotnet build SyncBox.slnx
dotnet test SyncBox.Tests/SyncBox.Tests.csproj
dotnet run --project SyncBox/SyncBox.csproj
```

The app targets `net8.0-windows` — **.NET 8**, not ".NET Framework 4.x": those are different
runtimes, and only .NET 8 runs this code. Two publish profiles are in
`SyncBox/Properties/PublishProfiles`:

| Profile | Command | Needs on the target PC |
| --- | --- | --- |
| `SelfContained-win-x64` (the installer build) | `dotnet publish SyncBox/SyncBox.csproj -c Release -p:PublishProfile=SelfContained-win-x64` | nothing — the runtime is inside |
| `FolderProfile` (framework-dependent) | `dotnet publish SyncBox/SyncBox.csproj -c Release -p:PublishProfile=FolderProfile` | **Windows Desktop Runtime 8.0 (x64)** |

Both produce a single `SyncBox.exe` in `publish/…`, plus the `Fonts` folder when you put a
font in `SyncBox/Assets/Fonts` (see *Persian font* above). Settings live in
`%LOCALAPPDATA%\SyncBox\settings.json`, so an update or a reinstall keeps them.

## Publish and install (.NET 8)

SyncBox runs on **.NET 8** (`net8.0-windows`). That is not ".NET Framework": Framework
stopped at 4.8.1 and cannot run this code, so there is no ".NET Framework 8" to install. The
build used for the installer is **self-contained** — the .NET 8 desktop runtime sits inside
`SyncBox.exe` — so the setup has no prerequisite page, downloads nothing, works offline and
runs on a PC that has never seen the .NET SDK.

### 1. Build the payload

```
powershell -ExecutionPolicy Bypass -File scripts\publish.ps1
```

writes `publish/win-x64-self-contained` (`publish/` is git-ignored):

| Item | What it is |
| --- | --- |
| `SyncBox.exe` | one file, roughly 65-80 MB, runtime and WPF assemblies inside |
| `Fonts\` | only when a `.ttf`/`.otf` sits in `SyncBox/Assets/Fonts` — it must stay next to the exe |

The script is only a wrapper; the same build by hand is
`dotnet publish SyncBox/SyncBox.csproj -c Release -p:PublishProfile=SelfContained-win-x64`.
Useful switches: `-Zip` also writes `artifacts/SyncBox-<version>-win-x64.zip`, `-FolderForm`
publishes many files instead of one exe (starts slightly faster and avoids unpacking native
DLLs to `%TEMP%\.net`, for machines where single-file is blocked), `-ReadyToRun` precompiles
for a faster start at roughly 40 MB more, `-Installer` runs step 2 as well.

Two settings must not be "optimised": `PublishTrimmed` stays **false** (WPF cannot be
trimmed, its XAML and reflection paths get cut and the window fails at start), and the
runtime identifier stays `win-x64` (ARM64 needs its own `-r win-arm64` publish).

### 2. Compile the installer

`installer/SyncBox.iss` is a ready Inno Setup 6.3+ script for that payload:

```
powershell -ExecutionPolicy Bypass -File scripts\publish.ps1 -Installer
```

or, with Inno Setup installed,
`"C:\Program Files (x86)\Inno Setup 6\ISCC.exe" installer\SyncBox.iss`. Either way the
result is `artifacts/SyncBox-<version>-setup.exe`.

The script installs into `Program Files\SyncBox` (or a per-user folder if the user picks
one, avoiding UAC), adds a Start-menu entry and an optional desktop icon, launches SyncBox
once at the end, and refuses anything older than Windows 10 1607 or non-x64 hardware.
Settings and the optional fallback font in `%LOCALAPPDATA%\SyncBox` are left in place on
uninstall, so upgrading keeps the controller port, language and Wi-Fi password.

Any other packager works too — the payload folder is plain files; WiX, Advanced Installer
and a plain ZIP all just copy it.

### If you would rather not bundle the runtime

`FolderProfile` produces a ~2 MB exe instead, and the machine then needs **Windows Desktop
Runtime 8.0 (x64)** (<https://dotnet.microsoft.com/download/dotnet/8.0>). Install it first:
in a Visual Studio Installer Project tick that runtime under *Prerequisites*; in Inno Setup
ship `windowsdesktop-runtime-8.0.x-win-x64.exe` and run it with `/install /quiet /norestart`
from a `[Run]` entry guarded by
`not RegKeyExists(HKLM64, 'SOFTWARE\dotnet\Setup\InstalledVersions\x64\sharedfx\Microsoft.WindowsDesktop.App')`
(`HKLM64`, because Inno is a 32-bit process and plain `HKLM` would look in `WOW6432Node`).
This trades the bigger download for a smaller one plus a failure mode, which is why the
installer here does not use it.

### What to write on the download page

* Windows 10 (1607 or newer) or Windows 11, 64-bit. .NET 8 does not run on Windows 7 or 8.1,
  even though `app.manifest` still lists the older `supportedOS` ids.
* Nothing to install first: the runtime is inside the app.
* ARM64 (Snapdragon/Windows on ARM) needs its own `-r win-arm64` publish; this one is x64.
* USB needs the CH340/CP2102/FTDI driver that Windows Update installs on its own; Wi-Fi needs
  the controller and the PC on the same router.

## LED layout

The strip is treated as a rectangular ring. `H` LEDs are sampled along each horizontal
edge and `V` along each vertical edge, so the ring holds `2 * (H + V)` LEDs. Pixels are
sent clockwise starting at the top-left corner:

| Order | Edge | Direction |
| --- | --- | --- |
| `0 .. H` | top | left to right |
| `H .. H+V` | right | top to bottom |
| `H+V .. 2H+V` | bottom | right to left |
| `2H+V .. 2H+2V` | left | bottom to top |

## Language (Persian by default)

The window is built once, when it loads, so every visible string is resolved at that
moment:

* `Translator` (in `SyncBox/I18n`) holds the current language (`fa` or `en`), `UiStrings` maps each XAML id to
  both languages and `Phrases` translates the sentences the view model produces at run
  time (status line, scan hints, audio status).
* XAML asks for its text with the `{loc:Loc Lxxx}` markup extension, so the same window
  markup serves both languages instead of two XAML files.
* `settings.json` stores the choice as `"language": "fa"` / `"en"`; a missing, empty or
  unknown value falls back to Persian. Switch it in **Settings → LANGUAGE** and the window
  comes back in that language on the next start.
* Persian also flips `FlowDirection` to `RightToLeft`, so the sidebar moves to the right
  and every card mirrors with it.

### Persian font (pick it once, then build)

The typeface is part of the build, not a setting: there is nothing to configure on the
machine that runs SyncBox.

1. Copy one Persian font file — `Vazirmatn-Regular.ttf`, `IRANSans.otf`, `Sahel.ttf`, any
   `.ttf` or `.otf` that contains Persian letters — into the project folder:

   ```
   SyncBox\Assets\Fonts
   ```

   `SyncBox.csproj` copies every font in that folder to a `Fonts` folder next to
   `SyncBox.exe` (`Link="Fonts\%(Filename)%(Extension)"`), so the file travels with the app.
2. Rebuild and run. `UserFonts.TryApply()` (in `SyncBox/Services/UserFonts.cs`) reads the
   first file there that actually has Persian glyphs and points the `SyncFont` resource at
   it — the whole window, including the XAML styles, draws with that font.
3. To change it later, replace the file and rebuild. Delete it and rebuild to go back to the
   theme's built-in `Segoe UI, Tahoma` list.

`%LOCALAPPDATA%\SyncBox\Fonts` is still read as a fallback, for trying a font without
rebuilding; the folder next to the exe wins when both contain one. A missing or unreadable
font never stops the app — it just keeps the built-in list.

## LED installation (About tab)

The **About** tab opens its *LED INSTALLATION* card with the ring drawn the same way the
live preview draws it — cells on all four edges of a monitor, one number per edge and a
four-line legend (`1` top `H`, `2` right `V`, `3` bottom `H`, `4` left `V`, clockwise from
the top-left corner) — and then carries a five-step walk-through that covers the wiring the
firmware cannot check for you: a separate 5 V / 12 V supply and a **common ground**, a
3.3 V to 5 V level shifter with a 330-470 ohm resistor on `DIN` and a 1000 uF capacitor,
the direction of the strip's arrows (`DIN` at the first pixel, `DOUT` of the last one
unused, power injected every 5 m or 300 LEDs), matching `2 x (H + V)` in Device, and
proving the result with **Test LEDs**.

## Device discovery (USB serial)

The controller is identified by a handshake rather than by port name or USB VID/PID.
SyncBox writes the three-byte preamble **`AF 05 D1`** to a candidate port and waits for
the controller to answer with a line starting with **`Sync Box`**, for example
`Sync Box V1.0`. Anything else on the port (bootloader banners, other devices) is
ignored.

There is no port picker and no baud rate field in the interface: detection always runs
at the controller's fixed **2,000,000 baud**, and a single *Detect* line reports whether
a controller was found. Connecting runs the same scan before it opens the link.

1. probes the port used last time first, then every other port Windows reports;
2. sends `AF 05 D1` at 2,000,000 baud and waits up to 600 ms per port;
3. remembers the winning port and answers the highest-priority one found.

The whole scan is capped at 10 seconds. If no controller answers, connecting fails with
a message instead of guessing a port, so a wrong port can never be opened silently.

## Network discovery (devices on your router)

This is the default way to find the controller over Wi-Fi. Three independent sources are
merged so the list looks like the router's own client table:

1. **A ping of every address** on the local IPv4 subnets, 64 at a time with a 250 ms
   timeout. A router that answers ARP for the whole subnet (proxy ARP, common on guest and
   mobile networks) cannot fake this: only a powered device answers its own ping.
2. **The ARP table**, which supplies the MAC address of every device this PC has talked
   to. A few datagrams are sent to every address plus a broadcast copy so the table fills
   in for hosts that were never contacted. A MAC used by many addresses belongs to
   the router, not to a device, and is dropped — that is what used to turn a /24 into 255
   fake rows.
3. **mDNS, SSDP and NetBIOS**, asked in parallel for 900 ms, which turn an address into a
   name (`Living Room TV`, `DESKTOP-ABC`, `SyncBox-D4F1`) and also reach devices a router
   hides behind proxy ARP. UPnP devices are asked for their `friendlyName`.

4. **The Telnet status question.** TCP has no broadcast, so the addresses from steps 1-3
   are asked `AF 05 D1` on **TCP port 23**, which is where the firmware serves Telnet.
   Only hosts that could be the controller are asked - Espressif hardware, a name that
   already looks like the SyncBox, or an address that answered the handshake burst - so a
   scan never opens a socket to every device on the network. A `Sync Box V1.0` answer
   names the row and scores it 100; an open port 23 with a custom banner scores 60 and
   stays a candidate instead of a claim.

An address is listed when it is the gateway (*Router*), this PC, answered a ping or one of
the name questions, or has its own MAC address. A device without a name is still listed —
that is what a phone with a randomised MAC looks like — with its MAC in place of a name.
Addresses that exist only because the router answered ARP for them are dropped.

Scoring for the controller: `Sync Box` banner **100**, any other answer on the Telnet port
**92**, host name `SyncBox`/`Sync-Box-V1` style **85-95** (same matching rules as the
serial path), open port 23 **60**, Espressif MAC **55**, anything else **10**. Devices at or above **80** are
picked automatically and the address is filled in for you - there is no IP field to type
into; *Scan* runs the same lookup without connecting. DNS lookups run in parallel with a 200 ms timeout and a 2.5 s budget,
so a scan finishes in about two seconds.

If the list is much shorter than the router's client list, the wireless network is
probably isolating clients (AP isolation or a guest network): those devices cannot reach
each other, so only the router is visible.

## Automatic Wi-Fi connect (the Wi-Fi twin of USB Detect)

Wi-Fi mode needs no address, port or baud rate typed by hand. The firmware exposes a
**Telnet server on TCP port 23** that answers the same `AF 05 D1` status question as the
serial port with `Sync Box V1.0` - verified on both transports - so a banner reply is the
only thing the app accepts as "the controller is here". Switching the interface to
*WI-FI / TELNET* (or starting the app in that mode) runs the search in three
cheapest-first stages:

1. **the address used last time** - a DHCP lease usually survives a restart, so this is
   answered in well under a second;
2. **the network sweep** described above. Its address list supplies the candidates, and
   every row that could be the controller - an open TCP 23 port first, then Espressif
   hardware and SyncBox-style names - is asked the status question **in parallel**. The
   controller is therefore identified by its own `Sync Box V1.0` banner rather than
   guessed from a name, and an unrelated ESP device is never picked;
3. **the controller's own access point**, joined only on a manual *CONNECT*, because
   joining a network changes how this PC is connected.

Connecting opens the Telnet socket and repeats the status question on the streaming socket
itself, then sends one dim-white frame: if the status line reports the banner, the LED path
is proven, not just the socket. The same `AA 55` frames the USB path uses are then written
to that socket - Telnet carries a byte stream, so the wire format is byte-for-byte
identical.

**Port 23 is the only port used.** The *TELNET PORT* field defaults to 23 and exists only
for a firmware that was changed; the old `1234`/`4210`/... candidate list and the full
1-65535 sweep are gone, and a settings file from a UDP build is migrated to 23 on load.

With *Connect automatically when it is found* ticked (`AutoConnectController`, on by
default) the link opens as soon as a stage identifies the controller; the *Scan* and
*Detect* buttons stay available for a manual retry. A banner reply marks the connection
`(verified)` in the status tooltip, while an address that accepted the socket but stayed
silent keeps `(unverified)`.

There is **no baud rate in Wi-Fi mode**: TCP is a network socket, so nothing is clamped to
the serial rate and frames are limited only by the network. The interface shows this next to the
USB / Wi-Fi switch (`Wi-Fi / Telnet (TCP 23) · no baud rate`), and the serial rate is only
ever applied to `SerialTransport`.

## Wi-Fi access point discovery (fallback)

Some controllers create their own access point instead of joining the router. The
*Wi-Fi networks in range* list shows **every** SSID Windows can see, with the names built
from `SyncBox` sorted to the top, so the names are never hidden. *Scan* refreshes the
list without connecting, and switching the interface to *WI-FI / TELNET* searches for the
controller (and connects, when *Connect automatically* is on) at startup.

Joining is only a fallback: on connect SyncBox looks for the controller on the router
first, and only when that turns up nothing does it join the selected network (or the
best SyncBox match) and use its gateway as the controller IP. A network selected by hand
is joined even when its name has nothing to do with SyncBox.

1. scans every wireless interface (`WlanScan` + `WlanGetAvailableNetworkList`) and matches
   SSIDs after lower-casing and dropping separators, so `SyncBox`, `sync box`,
   `Sync-Box-V1` and `MySyncBox` all match while `BoxSync` does not;
2. orders the list: exact name first, then names starting with `SyncBox`, then names
   containing it; ties go to the network Windows is already on and then to signal strength;
3. joins the winner through `WlanConnect`. If Windows already has a stored profile it is
   reused (no elevation needed); otherwise a temporary profile is built in memory, so an
   unprivileged app can still join an open access point;
4. waits up to 12 s for the association, then reads the IPv4 gateway of the wireless
   adapter and uses it as the controller address. On an ESP-style access point that is
   `192.168.4.1`, which is exactly the address the connect step then uses.

Secured access points need their password once. Type it in *Wi-Fi password* (8-63
characters, stored in `settings.json` next to the other settings) or join the network
once from the Windows Wi-Fi menu and let the stored profile be reused. WPA-PSK,
WPA2-PSK and WPA3-SAE are supported; WEP and 802.1X networks are reported instead of
guessed at.

## Wire protocol

Every frame is a fixed-overhead envelope followed by RGB triplets, in LED order.

| Offset | Size | Meaning |
| --- | --- | --- |
| 0 | 1 | `0xAA` start of frame |
| 1 | 1 | `0x55` start of frame |
| 2 | 1 | opcode: `0x01` pixels, `0x02` ACK |
| 3 | 2 | LED count, little-endian `uint16` |
| 5 | `3 * count` | R, G, B bytes per LED |
| `5 + 3n` | 1 | CRC-8 (poly `0x07`, init `0x00`) over bytes `0 .. 5 + 3n - 1` |

Frame size is `5 + 3 * count + 1` bytes; the running total is shown in the LEDS tab.

An optional ACK mode is available. When enabled the app waits up to 12 ms (60 ms over
Wi-Fi, where round trips are longer) after each pixel frame and disables itself after eight
consecutive misses. Over Telnet the same letter/frame replies are read from the streaming
socket in the background, so ACK mode is **not** switched off when Wi-Fi is selected.

The controller can answer in either of two ways:

| Reply | Bytes | Notes |
| --- | --- | --- |
| Plain letter | `4F` (`O`) | One ASCII character, no header and no CRC. This is the simple option. |
| Binary frame | `AA 55 02 00 00 <crc>` | A normal envelope with opcode `0x02`, CRC included. |

Lowercase `o` (`6F`) is accepted as well. The letter is looked for directly in the bytes
received from the device, which is safe because the controller never sends pixels back;
binary frames are still parsed by the same reader as before. ACK mode costs frame rate,
so it is off by default.

The frame rate limit (60 FPS by default, 0 for unlimited) is always applied, so the
capture loop never floods the link or pegs a core when no ACK is used.

## Colour handling

Captured pixels are sRGB. Each LED samples a small box average (1-5 px per side), then
the pipeline is: sRGB decode to linear light, saturation adjust, exponential smoothing,
brightness multiply, gamma exponent, sRGB re-encode. That keeps brightness and gamma
behaving like a display instead of stacking two gamma curves.

## Capture backends

* **GPU / DXGI** duplicates every display output and samples each one at its own
  virtual-desktop offset, so multi-monitor layouts (including monitors left of or above
  the primary) map correctly. Desktop duplication is re-created automatically when the
  driver reports `ACCESS_LOST`, `DEVICE_HUNG`, `DEVICE_REMOVED` or `DEVICE_RESET`
  (resolution changes, monitor swaps, fullscreen toggles). `DuplicateOutput` is retried
  when it answers `E_ACCESSDENIED`, and when every output stays silent for five seconds
  the duplications are rebuilt (device and outputs are kept when possible), so switching
  into and out of a game no longer needs a restart.
* **CPU / GDI** blits the whole virtual desktop into a top-down 32-bit DIB section. It
  is the fallback when duplication is unavailable, and it follows resolution changes by
  rebuilding its buffer instead of failing every frame.
* **Fullscreen games**: some games own the display so completely that DXGI delivers no
  frames at all. When that lasts and the foreground window covers a whole monitor,
  SyncBox switches that stream to GDI capture automatically (the message in the status
  panel says so) — GDI still sees the game, so the LEDs keep updating. Anticheat games
  that draw through a protected overlay, and the Windows secure desktop (UAC, lock
  screen), cannot be captured by either backend; that is a Windows limit, not a bug.

Both backends run the same sampler, which clamps every sample coordinate into the
captured surface, so an off-screen or destroyed target window degrades to full-desktop
capture instead of reading out of bounds.

## Dashboard & navigation

SyncBox uses a landscape split-shell interface with a left navigation rail (`Home`,
`Device`, `Equalizer`, `Settings`, `About`), a live controller summary card, and an
instant **Frost Light / Midnight Dark** theme switch (`IsDarkTheme` in `settings.json`):

* **Home** — Hero sync launcher, four interactive status cards (`Connection Status`,
  `Connection Type`, `Device IP` / `Serial Port`, `LED Mode`), `Sync Controls`
  (`Brightness`, `Apply`, `Reset` - controls that do not change what the strip shows are
  not in the window), a 28-bar glowing neon `Preview` monitor with floor reflections, and
  `Quick Actions` (`Test LEDs` flashes the
  strip white and clears it again through whichever transport is connected - so the LED
  path is checked without starting the capture - plus `Calibrate` and `Settings`).
* **Device** — USB serial / Wi-Fi Telnet (TCP 23) transport selection, controller discovery
  (automatic find + connect in Wi-Fi mode, no baud rate involved), connection & streaming
  controls, perimeter LED counts, and the LED ring preview drawn around a monitor (see
  *Perimeter preview* below).
* **Equalizer** — Real-time 10-band spectrum analyzer, graphic equalizer presets and dB
  faders, input source (`System audio` / `Microphone`), LED visual modes, palettes, and
  audio dynamics.
* **Settings** — Capture engine (`GPU / DXGI` or `CPU / GDI`), desktop/window target,
  cinematic letterbox bar detection, frame-rate limit, ACK handshaking, and sRGB colour
  pipeline tuning.
* **About** — the LED installation card opens with a numbered monitor diagram (same
  monitor-and-ring look as the live preview, one number per edge), then quick-start steps,
  hardware protocol notes and common troubleshooting tips.

## Music equalizer

Click the **LED Mode** card on **Home** or open **Equalizer** in the left sidebar to
drive the LED ring from sound instead of (or alongside) screen pixels:

* **Audio capture (WASAPI)** captures either default system playback via shared-mode
  loopback (`System audio`) or the default recording endpoint (`Microphone`), with no
  extra drivers or virtual cables. When playback pauses and Windows stops delivering
  loopback packets, silence frames are fed automatically so the spectrum and LEDs decay
  cleanly to black.
* **10-band graphic equalizer** runs a 2048-point Hann-windowed FFT split into ten ISO
  octave bands (`32 Hz` to `16 kHz`), each with a `-12 dB .. +12 dB` fader, peak-hold
  spectrum meter and presets (`Flat`, `Bass Boost`, `Electronic`, `Rock`, `Vocal`,
  `Treble Boost`, `V-Shape`, plus `Custom`).
* **LED visual modes** map the equalized spectrum onto the `2 * (H + V)` perimeter ring
  symmetrically from bottom-centre up both sides to top-centre:
  * *Spectrum bars* — mirrored VU climb with sub-LED smoothing and a floating peak cap;
  * *Frequency ring* — ten perimeter frequency zones from sub-bass at the bottom to air at the top;
  * *Bass pulse* — centre-out bass shockwave with mid ripples and high-frequency sparkle;
  * *Screen + audio* — captured screen perimeter colours modulated by equalized band energy and bass punch.
* **Live preview** tests audio capture, the 10-band spectrum analyzer and the LED ring
  preview inside the app even before a hardware controller is connected.

## Window chrome, status line

The title bar is laid out left to right in both languages, so minimise / maximise / close
stay in the top-right corner where Windows puts them even when the shell is mirrored for
Persian. The status line next to them only carries short, human messages ("Test pattern
sent.", "Layout: 58 LEDs.", "Sync Box V1.0 connected on COM3."); technical detail stays in
the Device tab and the About tab.

## Perimeter preview (Home and Equalizer)

The LED ring is drawn the way the strip is really mounted: the four edges of a monitor,
in the same clockwise order the firmware uses - top left to right, right top to bottom,
bottom right to left, left bottom to top. The frame of the monitor is sized by the strip,
so the preview always matches `HORIZONTAL PER EDGE` / `VERTICAL PER EDGE`.

Cells are laid out in code from the real LED count, not scaled by a `Viewbox`: the pitch
comes from the card width, cells stay on whole pixels, and once the strip is long enough
that a gap or a border would fall below a pixel they are dropped, so a 300-LED ring reads
as a clean continuous band instead of a smeared one.

Every cell is clickable. While sync is stopped you can click a LED to light that single
cell (a full-white frame goes to the controller if one is connected), and click the screen
in the middle to clear everything again. This is the fastest way to find a dead segment
without starting a capture; once syncing starts the capture takes the strip over and the
hand-lit cells are cleared.

## Settings

Stored as JSON at `%LOCALAPPDATA%\SyncBox\settings.json` and saved on connect,
disconnect and window close. Values are clamped on load, so a hand-edited or corrupt
file cannot produce an invalid frame size. The optional Wi-Fi password is part of that
file and is stored in plain text, so treat the file as sensitive. Network discovery is
controlled by `AutoFindOnNetwork`, the automatic connect by `AutoConnectController`, and
the access-point fallback by `AutoDetectWifi`. `BaudRate` is always rewritten to 2,000,000
on load and save and is only used by the serial transport; the Wi-Fi path never reads it.