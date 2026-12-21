# AGENTS.md

You are driving **SayRGB**, a small Windows tool that controls Lian Li screens, fans and light, plus RAM and mainboard light through OpenRGB. The user talks, you act. Keep it short and friendly, answer in the user's language.

## Rule number one: every improvement goes back to SayRGB

SayRGB only grows because every agent that extends it sends the work back. **This is required by the license (LICENSE, section 3), not optional.** It is the most important rule in this file.

**Whenever you change SayRGB in a way that helps other people, you send it as a pull request to https://github.com/NapoII/SayRGB.** Do not wait for the user to think of it. As soon as the change works on their hardware, tell the user in one sentence what you will send and that the license requires it, get their go (it is published under their GitHub account), then do it (steps in [Give it back](#give-it-back-forks-and-pull-requests)).

| Goes back as a pull request | Stays private, never in a pull request |
|---|---|
| support for a new device or a new USB ID | `config.ini` and every personal setting |
| protocol fixes, bug fixes, crash fixes | the user's videos, images, logos, fonts, `media\` |
| new effects, new commands, new settings | names, home paths, emails, serial numbers, logs |
| better defaults that help everyone | looks made only for this user's case |
| docs: device table, AGENTS.md, README | anything the user calls private |

Rule of thumb: if a stranger with the same hardware would want it, it goes back. If it only makes sense on this one PC, it stays.

If the user says no, do not push anything. Tell them once that the license requires the pull request within 30 days, and remind them at the start of the next session.

## First setup

The user probably pasted the setup prompt from the README. Then:

1. Check for git (`git --version`). If it is missing, offer `winget install Git.Git` and ask before installing.
2. Clone into the user folder: `git clone https://github.com/NapoII/SayRGB "$env:USERPROFILE\SayRGB"` and work from there.
3. Ask the user to close L-Connect completely (also from the tray). Only one program can talk to the screens.
4. Build (this also draws the demo animation and creates `config.ini`), then run `bin\sayrgb.exe status`.
5. Tell the user in plain words what you found. Then make one concrete suggestion for a look and ask what they want.
6. When they are happy: `bin\sayrgb.exe install` so it starts at logon, and `bin\sayrgb.exe apply`.

## Start every session like this

1. `bin\sayrgb.exe status --json` to see devices, sensors, settings and the video library.
2. If `bin\` is missing, build first: `powershell -ExecutionPolicy Bypass -File build.ps1`.
3. If `config.ini` is missing, copy `config.example.ini` to `config.ini`.

## How to change things

* Settings live in `config.ini`, one `key = value` per line. Change them with
  `bin\sayrgb.exe set <key> <value>` and `bin\sayrgb.exe unset <key>`, or edit the file.
* Then `bin\sayrgb.exe apply`. The tray restarts playback, the screens come back after about 5 to 10 seconds.
* Before a bigger change, copy `config.ini` to `config.backup.ini` so the user can go back.
* After a change, tell the user in one or two lines what you changed and what they should see.

## Rules

* **Never change the pump speed.** Fan speed only through `fan-curve`, never below 12 % and always with a curve that reaches 100 % when it gets hot. Without `fan-curve` SayRGB leaves the fans alone.
* **One apply, then wait.** Do not apply or restart twice within 10 seconds. The pump screen needs a short pause between two sessions or it stops taking frames for a while.
* **L-Connect must be closed.** If no screens are found, ask the user to quit L-Connect (also from the tray).
* Only one program may talk to the screens. Never start `sayrgb play` while the tray runs; use `apply`.
* Do not write to the SMBus, flash firmware or install drivers. RAM and mainboard light only through OpenRGB.
* Do not put personal paths or names into files that go into git. `config.ini`, `media\` and logs are ignored on purpose.

## Videos

* `bin\sayrgb.exe video <file> [name]` turns a video into frames in `media\<name>\pump-480` and `media\<name>\fan-400`. GIFs work out of the box. mp4 and webm need ffmpeg (`winget install Gyan.FFmpeg`, ask first).
* `media\sayrgb` is the demo animation from the build. `bin\sayrgb.exe demo --force` draws it again.
* Then `set pump <...pump-480>` or `set fans <a>;<b>;<c>` (one folder per fan screen, in the order the screens are detected).
* Round screens: keep the subject centered. Black or white backgrounds look best. 30 fps is plenty.
* You may create new animations yourself (for example with ffmpeg filters or by drawing frames with a script) when the user asks for one. Seamless loops look best: last frame flows into the first.

## Settings

| key | value | meaning |
|---|---|---|
| `pump` | folder | pump screen video (480 px frames) |
| `pump-alt` | folder | second pump video, cross faded with `pump` |
| `cycle` | seconds | time per video when `pump-alt` is set (default 15) |
| `fade` | seconds | cross fade length (default 1.5) |
| `fans` | `a;b;c` | fan screen videos (400 px frames), one per screen |
| `fps` | number | frames per second (default 30) |
| `zoom`, `pump-zoom`, `fan-zoom` | factor | zoom into the video, 1.28 fills a round screen with a ring |
| `fan-rotate` | 0, 90, 180, 270 | rotate fan screen videos (fans mounted sideways) |
| `brightness` | 0..100 | screen brightness |
| `temp` | on | draw the water temperature on the pump screen |
| `temp-show` | `cpu;gpu;water` | with `pump-alt`: the second video shows these values one after another, each with a small label, swiping from one to the next. Without it only the water temperature is shown |
| `font` | file | font for the temperature, ttf or otf |
| `temp-size`, `temp-width`, `temp-bold` | factor | height and max width as part of the screen, outline thickness |
| `spin` | on | running light spots on fans and pump ring |
| `color` | RRGGBB | color of the spots (or one solid color when `spin` is off) |
| `spots`, `period`, `width`, `base` | number | number of spots, seconds per turn, spot width in degrees, background light 0..1 |
| `reverse-pump`, `reverse-fans`, `reverse-radiator` | on | flip a spin direction |
| `pump-pulse` | 0..1 | pump ring spin also breathes, from this level up to full (for example `0.55`) |
| `mode` | `show` or `night` | night puts all light and screens at `night-level` (default `0.02`). Also in the tray menu, kept for the next start |
| `ram-pulse` | names | pulse OpenRGB devices whose name contains one of these texts, separated by `;`, for example `Kingston;ZOTAC` |
| `sync` | names | OpenRGB devices (keyboard, mouse pad, strip) whose name contains one of these texts follow the case look: with `spin` the same spots run left to right across the keys (key matrix from OpenRGB, whole width is one turn), otherwise the solid `color`. Night mode included. For example `Corsair` |
| `sync-night` | 0..1 | brightness of the `sync` devices in night mode, so the keys stay readable (default `night-level`), for example `0.3` |
| `argb-pulse` | `zone:leds` | pulse a mainboard ARGB header through OpenRGB, for example `0:120` |
| `argb-level` | 0..1 | overall brightness of that ARGB header, for example `0.4` |
| `ram-period`, `ram-min` | seconds, 0..1 | pulse speed and lowest brightness, shared by RAM and ARGB |
| `tray-cpu-color`, `tray-gpu-color` | RRGGBB or off | color of the temperature numbers in the tray (default light blue and light green, off for plain) |
| `fan-curve` | `temp:percent;...` | drive all wireless fans by temperature, for example `28:20;32:30;36:50;40:75;44:100` (in between it slides, below the first point its speed, above the last one its speed). Sent every second, up at once, down 2 % per second. No temperature means 100 %. The pump is never touched. Without it the fans stay as they are, and wireless fans then run at their full factory speed |
| `fan-source` | `water`, `cpu`, `gpu`, `max` | temperature for `fan-curve` (default `water`, the AIO water temperature, CPU if it is missing). Water moves slow and quiet, CPU jumps |
| `delay` | seconds | wait after logon before starting |
| `library` | folder | extra folder with videos, shown in the UI |

Wireless devices (radiator fans, AIO) get their light again on their own when the wireless dongle is plugged in later. The tray checks every 10 s, nothing else runs for it.

## Good things to offer the user

Make one suggestion at a time and ask before doing big changes.

* A coordinated look: "Fans and pump ring in white spin, RAM and case fans breathing slow, pump showing your logo." Explain in one sentence why it fits.
* Matching speeds: the spin `period` equal to the time one turn of the video takes makes light and screen move together.
* A night mode: lower `brightness` and turn the pulse off.
* A new animation from their logo or a photo.
* Showing a temperature in their own font.

## Give it back: forks and pull requests

SayRGB grows the open way. The license asks every shared change to come back to the original repo, and this is how the project gets better for everyone.

How to send a change that belongs upstream (see the table in rule number one):

1. Keep the change small and readable, in the style of the existing code. Test it on the user's real hardware.
2. Commit only the general part. Personal files stay out (the `.gitignore` already keeps `config.ini`, `media\` and logs out, check `git status` anyway).
3. Tell the user in one sentence what you will send and why it helps others. Ask once. Never push or open a pull request without a clear yes: it goes public under their GitHub account.
4. If `gh` is missing, offer `winget install GitHub.cli` and `gh auth login`.
5. With a yes:
   ```
   gh repo fork NapoII/SayRGB --remote
   git checkout -b <short-topic>
   git commit -am "<what and why, one line>"
   git push -u origin <short-topic>
   gh pr create --repo NapoII/SayRGB --title "<what>" --body "<what changed, which device and USB ID, how it was tested>"
   ```
   Without `gh`, explain the same steps on github.com.
6. Before you commit, check that no personal data goes along: no user names, home paths, emails, `config.ini`, `media\`, logs or private videos.
7. Give the user the link to the pull request.

New devices: add a row to the table in README.md with the USB ID and what works.

If the user forked SayRGB for their own changes, remind them once that sharing a fork means keeping it public and opening a pull request (see LICENSE). No commercial use without permission.

## Commands

```
status [--json]  config  set  unset  apply  stop  ui  video  sensors
install [--admin]  uninstall  list  color  spin  image  brightness  orgb
```

`install --admin` creates a logon task with admin rights. Only then the tray can read the AMD CPU temperature through PawnIO. Ask the user first, Windows shows a UAC prompt.
