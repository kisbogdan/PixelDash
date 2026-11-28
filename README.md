# PixelDash

Windows-os tálca-alkalmazás, amely rendszer-dashboardot rajzol a **JSAUX Pixel Matrix (PM0105)** 64×54-es LED faceplate-re, és vezérli a **Valve Steam Machine** elülső LED-sávját – OpenRGB nélkül.

*A Windows tray app that turns the JSAUX Pixel Matrix (PM0105) faceplate into a live system dashboard and drives the Valve Steam Machine's front LED bar without OpenRGB.*

<p>
  <img src="docs/dashboard.png" width="384" alt="Dashboard">
  &nbsp;
  <img src="docs/snake.png" width="384" alt="Snake">
</p>

## Funkciók

- **Dashboard** a panelen: felül óra (vagy dátum, vagy egy mért érték), alatta 4 sor sávval és értékkel. Mind az 5 sor tartalma választható a tray menüből:
  - CPU / RAM / GPU terhelés
  - CPU és GPU hőmérséklet
  - CPU fogyasztás
  - lemez telítettség (C:)
  - hálózat: letöltés és feltöltés
- **Snake** játék a panelen. Egy előnézeti ablakból irányítható (nyilak/WASD, P: szünet, Space: új játék, Esc: vissza).
- **Steam Machine LED-sáv** (17 LED) a PawnIO driveren keresztül:
  - GPU hőfok (színátmenet 30→90 °C, a sáv a hőfokkal arányosan telik)
  - szivárvány
  - pásztázó fény a hőfok színével
  - kikapcsolva
- **Előnézet ablak**, amely élőben mutatja, mi van a panelen.
- **Fényerő** a menüből.
- **Alvás / kikapcsolt kijelző:** a panel letörlődik és kikapcsol, ébredéskor visszajön. Kilépéskor is mindent letöröl.
- **Automatikus indítás** bejelentkezéskor, Feladatütemezővel, rendszergazdai joggal (UAC-kérdés nélkül).
- A beállításokat megjegyzi: sorok, fényerő, LED-effekt.

## Követelmények

- Windows 10/11, [.NET 10 SDK](https://dotnet.microsoft.com/)
- JSAUX Pixel Matrix panel (USB soros port, CH340; a portot automatikusan megtalálja)
- A LED-sávhoz és a CPU hőmérséklet/fogyasztás olvasásához:
  - a [PawnIO](https://pawnio.eu/) driver
  - rendszergazdai futtatás (az automatikus indítás így indít)
  - az OpenRGB ne fusson közben

## Fordítás és indítás

```powershell
dotnet build
dotnet run
```

Az app a tálca értesítési területén jelenik meg. Minden a jobb klikkes menüből érhető el.

### Parancssori kapcsolók

| Kapcsoló | Leírás |
|---|---|
| `--port COM5` | kézi port (alapból automatikus keresés VID/PID alapján) |
| `--brightness <0-255>` | panel fényerő (alapból a mentett érték) |
| `--interval <mp>` | dashboard frissítési időköz (alapból 1) |
| `--snakes` | Snake módban indul |
| `--no-gpu` | LibreHardwareMonitor nélkül (nincs GPU/hőmérséklet adat) |
| `--no-ledbar` | a LED-sáv kikapcsolva indul |
| `--preview` | panel nélkül `preview.png`-be rajzol (`--snakes`-szel a játékot) |
| `--selftest` | CRC-k és keretezés ellenőrzése |

### Fájlok

- Beállítások: `%LOCALAPPDATA%\PixelDash\settings.json`
- Napló: `%LOCALAPPDATA%\PixelDash\pixeldash.log`. Rendszergazdai indításkor ide kerül az elérhető szenzorok listája is.

## Felépítés

| Fájl | Tartalom |
|---|---|
| `DyPanel.cs` | a Pixel Matrix soros protokollja („DY” keretek, CRC-16/KERMIT, GIF-feltöltés) |
| `Dashboard.cs` | képpuffer, 3×5-ös pixelfont, a dashboard sorai és kirajzolása |
| `Metrics.cs` | rendszeradatok (Win32 + LibreHardwareMonitor) |
| `Snake.cs` | a játék logikája |
| `Worker.cs` | háttérszál: panel-kapcsolat, rajzolás, újracsatlakozás, alvás |
| `SteamLedBar.cs` | LED-sáv a PawnIO + `LedsValve.bin` modulon át, effektek |
| `TrayApp.cs` | tray ikon, menü, előnézet ablak |
| `PowerWatcher.cs` | kijelző ki/be és alvás/ébredés figyelése (energiaellátási callbackek) |
| `Autostart.cs` | Feladatütemező-feladat az automatikus indításhoz |
| `Settings.cs`, `Log.cs` | beállítások, napló |

## Ismert korlátok

- **Ventilátor-fordulatszám:** a Steam Machine rendszerventilátorát az EC kezeli. Az ACPI `FANR` metódus a 0x7B0/0x7B1 I/O portról olvassa. Ehhez jelenleg nincs olyan aláírt PawnIO-modul, amely engedné ezeket a portokat, ezért nem választható.
- **GPU fogyasztás:** a Steam Machine GPU-ja nem ad fogyasztásadatot, ezért csak a CPU fogyasztása jelenik meg.
- A panel GIF-feltöltéssel frissül, ezért a nagyon gyors animációk korlátozottak.

## Köszönet és licencek

- A panel protokolljának leírása: a JSAUX-PIXEL projekt `docs/protocols/usb-serial-connection.md` dokumentuma.
- A LED-sáv vezérlési sorrendje az [OpenRGB](https://gitlab.com/CalcProgrammer1/OpenRGB) `ValveSteamMachineController`-e alapján készült.
- `LedsValve.bin`: a [PawnIO.Modules](https://github.com/namazso/PawnIO.Modules) 0.2.12-es kiadásából, változtatás nélkül. Licence LGPL-2.1, lásd `LedsValve.COPYING.txt`; forrása `LedsValve.p` a fenti repóban.
- Felhasznált csomagok:
  - [SixLabors.ImageSharp](https://github.com/SixLabors/ImageSharp) 3.1 (GIF/PNG)
  - [LibreHardwareMonitorLib](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor)
  - System.IO.Ports
