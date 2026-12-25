# PixelDash

A Windows tray app that turns the **JSAUX Pixel Matrix (PM0105)** 64×54 LED faceplate into a live system dashboard, and drives the **Valve Steam Machine** front LED bar without OpenRGB.

<p>
  <img src="docs/dashboard.png" width="384" alt="Dashboard">
  &nbsp;
  <img src="docs/snake.png" width="384" alt="Snake">
  &nbsp;
  <img src="docs/music.png" width="384" alt="Music">
</p>

## Features

- **Dashboard** on the panel: a top row and 4 rows below it, each row with a bar and a value. All 5 rows can be chosen from the tray menu:
  - top row: clock, clock with seconds, date, date and clock, or any measured value
  - CPU / RAM / GPU load
  - CPU and GPU temperature
  - CPU power
  - disk usage (C:)
  - network download and upload
- **Music** mode on the panel:
  - artist, title and album of the playing track, from the Windows media controls (long text scrolls)
  - 16-band spectrum of whatever the default audio output plays (WASAPI loopback), about 30 fps
  - the LED bar shows the left and right channel level while the mode is on, then goes back to the chosen effect
- **Snake** game on the panel. You steer it from a preview window: arrows/WASD to steer, P to pause, Space for a new game, Esc to go back to the dashboard.
- **Steam Machine LED bar** (17 LEDs) through the PawnIO driver:
  - GPU temperature (color gradient from 30 to 90 °C, the bar fills up with the temperature)
  - rainbow
  - a scanner light in the temperature color
  - music: left channel level from the center to the left, right channel to the right
  - off
- **Preview window** that shows live what is on the panel.
- **Brightness** from the menu.
- **Sleep / display off:** the panel is cleared and powered off, and comes back on resume. Everything is also cleared on exit.
- **Start with Windows** at logon, through Task Scheduler, with administrator rights and no UAC prompt.
- Your choices are saved: rows, brightness, LED effect.

## Requirements

- Windows 10/11 and the [.NET 10 SDK](https://dotnet.microsoft.com/)
- A JSAUX Pixel Matrix panel (USB serial, CH340). The port is found automatically.
- For the LED bar and for CPU temperature and power:
  - the [PawnIO](https://pawnio.eu/) driver
  - running as administrator (Start with Windows does this)
  - OpenRGB must not be running at the same time

## Build and run

```powershell
dotnet build
dotnet run
```

The app shows up in the notification area of the taskbar. Everything is in the right-click menu.

### Command-line options

| Option | Description |
|---|---|
| `--port COM5` | set the port manually (by default it is found by VID/PID) |
| `--brightness <0-100>` | panel brightness (by default the saved value) |
| `--interval <sec>` | dashboard refresh interval (default 1) |
| `--snakes` | start in Snake mode |
| `--music` | start in Music mode |
| `--no-gpu` | run without LibreHardwareMonitor (no GPU or temperature data) |
| `--no-ledbar` | start with the LED bar off |
| `--preview` | render to `preview.png` without a panel (with `--snakes` or `--music`, that mode) |
| `--selftest` | check the CRCs, the framing, the GIF encoder and the audio analysis |
| `--fpstest` | measure the real frame rate of the panel (about 30 seconds; exit the tray app first) |
| `--musictest` | print the media players, the current track and 3 seconds of audio levels |

### Files

- Settings: `%LOCALAPPDATA%\PixelDash\settings.json`
- Log: `%LOCALAPPDATA%\PixelDash\pixeldash.log`. When started as administrator, the list of available sensors is written here too.

## Code layout

| File | Contents |
|---|---|
| `DyPanel.cs` | the Pixel Matrix serial protocol ("DY" frames, CRC-16/KERMIT, GIF upload) |
| `Dashboard.cs` | frame buffer, 3×5 pixel font, dashboard rows and rendering |
| `Metrics.cs` | system data (Win32 + LibreHardwareMonitor) |
| `Snake.cs` | game logic |
| `MusicView.cs` | Music mode layout, scrolling text |
| `MediaWatcher.cs` | current track from the Windows media controls (GlobalSystemMediaTransportControls) |
| `AudioMonitor.cs`, `SpectrumAnalyzer.cs` | WASAPI loopback capture; channel levels and spectrum (FFT) |
| `GifWriter.cs` | fast lossless GIF encoder for the animated Music mode |
| `TimerResolution.cs` | 1 ms Windows timer while something is animated |
| `MusicTest.cs` | `--musictest` and the music part of `--selftest` |
| `Worker.cs` | background thread: panel connection, rendering, reconnecting, sleep |
| `FpsTest.cs` | panel frame rate measurement (`--fpstest`) |
| `SteamLedBar.cs` | LED bar through PawnIO and the `LedsValve.bin` module, effects |
| `TrayApp.cs` | tray icon, menu, preview window |
| `PowerWatcher.cs` | watches display on/off and sleep/resume (power notification callbacks) |
| `Autostart.cs` | Task Scheduler task for Start with Windows |
| `Settings.cs`, `Log.cs` | settings, log |

## Known limitations

- **Fan speed:** the Steam Machine system fan is handled by the EC. The ACPI `FANR` method reads it from I/O ports 0x7B0/0x7B1. No signed PawnIO module currently allows those ports, so fan speed cannot be shown.
- **GPU power:** the Steam Machine GPU does not report power, so only CPU power is shown.
- The panel is updated by uploading a GIF, which limits animations to about 35-45 fps.
- The panel font has Latin letters only; other scripts in a track title show up as `?`.

## Credits and licenses

PixelDash is released under the [MIT License](LICENSE). The third-party parts below keep their own licenses.

- Panel protocol description: `docs/protocols/usb-serial-connection.md` in the JSAUX-PIXEL project.
- The `ValveSteamMachineController` in [OpenRGB](https://gitlab.com/CalcProgrammer1/OpenRGB) served as a reference for the LED bar command sequence. No OpenRGB code is included.
- `LedsValve.bin`: from release 0.2.12 of [PawnIO.Modules](https://github.com/namazso/PawnIO.Modules), unmodified. It is licensed under LGPL-2.1, see `LedsValve.COPYING.txt`; its source is `LedsValve.p` in that repository.
- Packages used:
  - [SixLabors.ImageSharp](https://github.com/SixLabors/ImageSharp) 3.1 (GIF/PNG)
  - [LibreHardwareMonitorLib](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor)
  - System.IO.Ports
