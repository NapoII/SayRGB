<div align="center">

<img src="assets/logo.svg" width="112" alt="SayRGB logo">

# SayRGB

**Say what you want. Your PC glows.**

Lian Li screens, fans and light on Windows. Without L-Connect.

HydroShift II LCD · UNI FAN TL LCD · TL Wireless · RAM and ARGB through OpenRGB

Set it up once. A tiny tray keeps it running. Talk to it through Claude Code or Codex.

</div>

---

# FUCK THE GAMING Bullshit Software !!

You bought fans. You got a launcher.

An account you never wanted. A cloud for your fan curve. An updater that updates the updater. Four background services, a web engine and 400 MB of "experience" to show one GIF on a pump.

This is the other way.

One small program. No account. No cloud. No telemetry. No installer. You read the code in one evening and you know exactly what touches your hardware. Set it once and forget it exists.

---

## What it does

* **Screens.** Plays any video on the HydroShift II pump screen (480 px) and on every TL LCD fan screen (400 px). Different video per screen, cross fade between two videos, rotation and zoom per screen.
* **Temperatures on the pump.** Live water temperature drawn into the video, in any font you like, even OTF.
* **Light.** Running light spots on the fans and the pump ring, in sync with the video. Soft pulse for RAM and mainboard ARGB headers through OpenRGB.
* **Tray.** CPU and GPU temperature as two small numbers next to your clock.
* **UI.** One page. Black, white, quiet. Opens from the tray.
* **Agent mode.** Every setting is a plain text line and every action a terminal command. Your AI agent does the work. You just say what you want.

## Works with

| Device | USB ID | What works |
|---|---|---|
| Lian Li HydroShift II LCD (Circle) pump screen | `1CBE:A021` | video, temperature, pump ring light |
| Lian Li UNI FAN TL LCD / TL Flex LCD screens | `1CBE:A018` | video per screen, rotation, zoom |
| Lian Li TL LCD fan controller (wired) | `43A8:0102` | fan light, stored in the controller |
| Lian Li SL / TL wireless dongle (TX and RX) | `0416:8040` `0416:8041` | wireless fan light, water temperature |
| Any RAM or mainboard OpenRGB knows | OpenRGB SDK | white pulse, tested with Kingston FURY DDR5 and Gigabyte X870 ARGB |
| NVIDIA GPU | NVML | temperature in the tray |
| AMD Ryzen (Zen 1 to Zen 5) | PawnIO | temperature in the tray, needs admin once |

Pump and fan **speed is never touched**. Your BIOS or fan curve stays in charge.

Your device is missing? Open an issue with its USB ID. Most Lian Li gear speaks a close dialect of the same protocol.

## Start

```powershell
git clone https://github.com/NapoII/SayRGB
cd SayRGB
powershell -ExecutionPolicy Bypass -File build.ps1
copy config.example.ini config.ini
bin\sayrgb.exe status
bin\sayrgb.exe install
bin\sayrgb.exe apply
```

Close L-Connect first. Only one program can talk to the screens at a time.

Nothing to install for the build. It uses the C# compiler that already ships with Windows.

## Agent mode

The fastest way to use SayRGB is to not use it. Open a terminal in this folder and start your agent.

```
claude      # Claude Code
codex       # Codex
```

Then say what you want. The agent reads [AGENTS.md](AGENTS.md), checks your hardware, changes `config.ini` and applies it.

Things to say:

* "Make every fan white and slow."
* "Play this video on the pump: C:\clips\logo.mp4"
* "Which part should get which color? Suggest a look that fits a white build."
* "Animate a new pump video from my logo. Ring spinning, 12 seconds per turn."
* "Put the water temperature on the pump in my font."
* "Show me what is connected and what is running."
* "Make the case fans breathe in the same rhythm as the pump video."

The agent is told to suggest ideas, show what it changed, and never touch fan or pump speed.

## The tiny runtime

After setup only `sayrgb-tray.exe` runs. It plays the screens, keeps the light alive and shows two temperatures in the tray.

Measured on a Ryzen 9 9950X3D with one pump screen and three fan screens at 30 fps: about **3 % of one CPU core** and **under 200 MB RAM** (the video frames live in memory, so the disk stays quiet). The screens decode the video themselves. The UI only runs while you have it open.

## Commands

```
sayrgb status [--json]         what is connected, what is running, all settings
sayrgb config                  print config.ini
sayrgb set <key> <value>       change a setting (value off removes a switch)
sayrgb unset <key>             remove a setting
sayrgb apply                   restart playback with the new settings
sayrgb stop                    stop the tray
sayrgb ui                      open the UI
sayrgb video <file> [name]     turn any mp4, webm or gif into frames for pump and fans
sayrgb sensors                 CPU and GPU temperature
sayrgb install [--admin]       start at logon (--admin also unlocks the CPU temperature)
sayrgb uninstall               remove the autostart
sayrgb list                    talk to every Lian Li device once and report
sayrgb color RRGGBB            one color everywhere
sayrgb spin [options]          running light on fans and pump ring
sayrgb image <file>            one still image on all screens
sayrgb brightness 0..100       screen brightness
sayrgb orgb                    list everything OpenRGB can control
```

All settings for `config.ini` are listed in [AGENTS.md](AGENTS.md#settings).

## How it works

* Lian Li devices are plain USB devices with the WinUSB driver. SayRGB opens them directly through `winusb.dll`. No kernel driver, no service.
* The protocol is ported from [lian-li-linux](https://github.com/sgtaziz/lian-li-linux). Screen packets carry a DES encrypted header, frames are JPEG, light animations are compressed with [tinyuz](https://github.com/sisong/tinyuz) and stored in the fan controller.
* RAM and mainboard light go through the local [OpenRGB](https://openrgb.org) SDK server. Run OpenRGB as a service once and forget it.
* The code is two C# files. Read [src/SayRGB.cs](src/SayRGB.cs) for the devices and [src/App.cs](src/App.cs) for config, tray and UI.

## Principles

1. **User experience is the feature.** If something needs a manual, it is a bug.
2. **Set once, forget forever.** The best fan software is the one you never open again.
3. **Never bloated.** No framework, no runtime download, no background zoo.
4. **Readable.** Anyone should be able to audit what touches their hardware.
5. **Agent first.** Plain text config and plain commands, so any AI agent can drive it.

## Fork it

Forks are welcome. Seriously. New device, new effect, Linux port, totally different UI: go.

Read [CONTRIBUTING.md](CONTRIBUTING.md). Keep it small, keep it readable, test on real hardware.

## Credits

* [sgtaziz/lian-li-linux](https://github.com/sgtaziz/lian-li-linux) for reverse engineering the Lian Li protocol (MIT)
* [sisong/tinyuz](https://github.com/sisong/tinyuz) for the compression format (MIT)
* [namazso/PawnIO](https://pawnio.eu) for safe hardware access on Windows (module LGPL 2.1, downloaded at build time)
* [OpenRGB](https://openrgb.org) for RAM and mainboard light
* Archivo and Space Grotesk fonts (SIL Open Font License)

Not affiliated with or endorsed by Lian Li Industrial Co., Ltd. All trademarks belong to their owners.

## License

MIT. See [LICENSE](LICENSE) and [THIRD_PARTY.md](THIRD_PARTY.md).

<sub>Keywords: L-Connect alternative, L-Connect 3 replacement, Lian Li software without L-Connect, HydroShift II LCD control, HydroShift II LCD-C, UNI FAN TL LCD, TL LCD wireless, Lian Li AIO screen GIF, Lian Li LCD video, Lian Li fan RGB Windows, open source Lian Li controller, lightweight RGB software, no bloat.</sub>
