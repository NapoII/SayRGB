<div align="center">

<img src="assets/logo.svg" width="112" alt="SayRGB logo">

# SayRGB

**Say what you want. Your PC glows.**

Lian Li screens, fans and light on Windows. Without L-Connect.<br>
RAM and mainboard light through OpenRGB. CPU and GPU temperature in the tray.

[![build](https://github.com/NapoII/SayRGB/actions/workflows/build.yml/badge.svg)](https://github.com/NapoII/SayRGB/actions/workflows/build.yml)
[![release](https://img.shields.io/github/v/release/NapoII/SayRGB?color=050505&label=release&style=flat)](https://github.com/NapoII/SayRGB/releases/latest)
[![license](https://img.shields.io/badge/license-Free%20Gaming-050505)](LICENSE)
[![windows](https://img.shields.io/badge/Windows-10%20%7C%2011-050505)](#what-you-need)
[![agent](https://img.shields.io/badge/agent-Claude%20Code%20%7C%20Codex-050505)](#let-your-agent-do-the-work)

<img src="assets/demo.gif" width="860" alt="You say it, SayRGB does it">

</div>

---

## Let your agent do the work

No menus. No manual. Paste this into **Claude Code**, **Codex** or any other terminal agent:

```text
Set up SayRGB for me: clone https://github.com/NapoII/SayRGB into my user folder, read AGENTS.md and follow it. Build it, show me which hardware you found, then suggest a look for my PC and ask me what I want. Required by the SayRGB license: every improvement you make to SayRGB (new devices, fixes, features) goes back as a pull request to NapoII/SayRGB. My settings, videos and images stay private.
```

That is the whole setup. From then on you just talk:

* "Pump ring in blue. RAM red and pulsing."
* "Play this video on my pump screen: C:\clips\logo.mp4"
* "Which part should get which color? Suggest a look for a white build."
* "Make me a new animation for the fan screens."
* "Show the water temperature bigger on the pump."

Your agent reads the hardware, changes one text file and applies it. A tiny tray keeps it running. You never open it again.

And when your agent teaches SayRGB something new, like a device nobody had yet, it sends it back here as a pull request. **That is required by the license.** Your settings and your videos stay on your PC. The improvement goes to everyone.

---

# FUCK THE GAMING Bullshit Software !!

You bought fans. You got a launcher.

An account you never wanted. A cloud for your fan curve. An updater that updates the updater. Four background services, a web engine and 400 MB of "experience" to show one GIF on a pump.

This is the other way.

One small program. No account. No cloud. No telemetry. No installer. You read the code in one evening and you know exactly what touches your hardware. Set it once and forget it exists.

---

## What it does

* **Screens.** Any video on the HydroShift II pump screen (480 px) and on every TL LCD fan screen (400 px). Different video per screen, cross fade between two videos, rotation and zoom per screen.
* **Temperatures on the pump.** Live water temperature drawn into the video, in any font you like, even OTF.
* **Light.** Running light on the fans and the pump ring, in sync with the video. Soft pulse for RAM and mainboard ARGB through OpenRGB. Your keyboard can join the spin too.
* **Quiet fans.** Optional fan curve by water temperature for wireless fans, so they do not blast at full speed without L-Connect.
* **Tray.** CPU and GPU temperature as two small numbers next to your clock.
* **Status page.** One black and white page that shows what runs where. Opens from the tray.
* **Agent mode.** Every setting is a plain text line and every action a terminal command, so any AI agent can drive it.

## Works with

| Device | USB ID | What works |
|---|---|---|
| Lian Li HydroShift II LCD (Circle) pump screen | `1CBE:A021` | video, temperature, pump ring light |
| Lian Li UNI FAN TL LCD / TL Flex LCD screens | `1CBE:A018` | video per screen, rotation, zoom |
| Lian Li TL LCD fan controller (wired) | `43A8:0102` | fan light, stored in the controller |
| Lian Li SL / TL wireless dongle (TX and RX) | `0416:8040` `0416:8041` | wireless fan light, water temperature, fan speed by temperature |
| Any RAM or mainboard OpenRGB knows | OpenRGB SDK | pulse, tested with Kingston FURY DDR5 and Gigabyte X870 ARGB |
| Corsair Strafe MK.2 keyboard (or any keyboard OpenRGB knows) | `1B1C:1B48` via OpenRGB SDK | follows the case spin key by key (`sync`), no iCUE needed |
| NVIDIA GPU | NVML | temperature in the tray |
| AMD Ryzen (Zen 1 to Zen 5) | PawnIO | temperature in the tray, needs admin once |

The pump **speed is never touched**. Fan speed only if you ask for it: with `fan-curve` SayRGB drives the wireless fans by water temperature (without L-Connect they would otherwise run at full factory speed). Without it your BIOS or fan curve stays in charge.

Your device is missing? Let your agent add it and send a pull request (see [Make it better](#make-it-better)), or open an issue with its USB ID.

## What you need

**Windows 10 or 11. That is it.** The repo works on its own:

* It builds with the C# compiler that already ships with Windows. No Visual Studio, no SDK, no runtime download.
* The first build draws a demo animation and writes a `config.ini`, so screens and light work right away.
* GIFs turn into screen videos without any extra tool.

Only if you want more:

| Extra | For | Install |
|---|---|---|
| ffmpeg | mp4 and webm videos | `winget install Gyan.FFmpeg` |
| OpenRGB | RAM and mainboard light | `winget install OpenRGB.OpenRGB`, run it as a service |
| PawnIO | AMD CPU temperature in the tray | `winget install namazso.PawnIO`, then `sayrgb install --admin` |

Your agent installs these when you ask for the feature.

## Download

No agent, no build: get the zip from [Releases](https://github.com/NapoII/SayRGB/releases/latest), unzip it anywhere, close L-Connect and start `bin\sayrgb-tray.exe`. The demo plays right away. Run `bin\sayrgb.exe install` once to start it at logon.

Windows SmartScreen may warn the first time because the program is not signed. The zip is built by GitHub Actions from this exact source, with a SHA256 checksum next to it.

## Manual start

If you prefer to build and type yourself:

```powershell
git clone https://github.com/NapoII/SayRGB
cd SayRGB
powershell -ExecutionPolicy Bypass -File build.ps1
bin\sayrgb.exe status
bin\sayrgb.exe install
bin\sayrgb.exe apply
```

Close L-Connect first. Only one program can talk to the screens at a time.

## The tiny runtime

After setup only `sayrgb-tray.exe` runs. It plays the screens, keeps the light alive and shows two temperatures in the tray.

Measured on a Ryzen 9 9950X3D with one pump screen and three fan screens at 30 fps: about **3 % of one CPU core** and **under 200 MB RAM**. The status page only runs while you have it open.

## Commands

```
sayrgb status [--json]         what is connected, what is running, all settings
sayrgb set <key> <value>       change a setting (value off removes a switch)
sayrgb unset <key>             remove a setting
sayrgb apply                   restart playback with the new settings
sayrgb stop                    stop the tray
sayrgb ui                      open the status page
sayrgb video <file> [name]     turn any gif (or mp4, webm with ffmpeg) into frames for pump and fans
sayrgb demo                    draw the demo animation into media\sayrgb
sayrgb sensors                 CPU and GPU temperature
sayrgb install [--admin]       start at logon (--admin also unlocks the CPU temperature)
sayrgb uninstall               remove the autostart
sayrgb list                    talk to every Lian Li device once and report
sayrgb color RRGGBB            one color everywhere
sayrgb orgb                    list everything OpenRGB can control
```

All settings are listed in [AGENTS.md](AGENTS.md#settings).

## How it works

* Lian Li devices are plain USB devices with the WinUSB driver. SayRGB opens them directly through `winusb.dll`. No kernel driver, no service.
* The protocol is ported from [lian-li-linux](https://github.com/sgtaziz/lian-li-linux). Screen packets carry a DES encrypted header, frames are JPEG, light animations are compressed with [tinyuz](https://github.com/sisong/tinyuz) and stored in the fan controller.
* RAM and mainboard light go through the local [OpenRGB](https://openrgb.org) SDK server.
* The code is two C# files. [src/SayRGB.cs](src/SayRGB.cs) talks to the devices, [src/App.cs](src/App.cs) does config, tray and the status page.

## Principles

1. **User experience is the feature.** If something needs a manual, it is a bug.
2. **Set once, forget forever.** The best fan software is the one you never open again.
3. **Never bloated.** No framework, no runtime download, no background zoo.
4. **Readable.** Anyone should be able to check what touches their hardware.
5. **Agent first.** Plain text config and plain commands.

## Make it better

SayRGB grows the open way. Every new device, fix or effect goes back into this repo so everyone gets it.

Fork it, build what you need, then open a pull request. Your agent knows how: just say

```text
Add support for my device to SayRGB and send it as a pull request to NapoII/SayRGB.
```

Read [CONTRIBUTING.md](CONTRIBUTING.md). Keep it small, keep it readable, test on real hardware.

## License

**FREE GAMING !** SayRGB is free for everyone who does not make money with it.

* Use it, share it, change it. Free, for non commercial use.
* **Required:** every improvement (new device, fix, feature) goes back as a pull request to this repo. Your personal settings, videos and images never do.
* Shared a changed version? It stays public under the same license.
* Selling it or using it in a business needs permission.

Full text in [LICENSE](LICENSE). Code from other projects keeps its own license, see [THIRD_PARTY.md](THIRD_PARTY.md).

## Credits

* [sgtaziz/lian-li-linux](https://github.com/sgtaziz/lian-li-linux) for reverse engineering the Lian Li protocol (MIT)
* [sisong/tinyuz](https://github.com/sisong/tinyuz) for the compression format (MIT)
* [namazso/PawnIO](https://pawnio.eu) for safe hardware access on Windows (module LGPL 2.1, downloaded at build time)
* [OpenRGB](https://openrgb.org) for RAM and mainboard light
* Archivo and Space Grotesk fonts (SIL Open Font License)

Not affiliated with or endorsed by Lian Li Industrial Co., Ltd. All trademarks belong to their owners.

<sub>Keywords: L-Connect alternative, L-Connect 3 replacement, Lian Li software without L-Connect, HydroShift II LCD control, HydroShift II LCD-C, UNI FAN TL LCD, TL LCD wireless, Lian Li AIO screen GIF, Lian Li LCD video, Lian Li fan RGB Windows, AI agent RGB control, Claude Code RGB, Codex RGB, lightweight RGB software, no bloat.</sub>
