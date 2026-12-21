# Changelog

## Unreleased

* Keyboards and other OpenRGB devices follow the case look (`sync`): the spin runs key column by key column across the keyboard, same color and speed, night mode included, with its own night brightness (`sync-night`) so the keys stay readable. Tested with Corsair Strafe MK.2
* Fan speed by temperature for wireless fans (`fan-curve`, `fan-source`): without L-Connect they no longer blast at full factory speed. The pump is never touched
* Fan speed profiles (Silent, Balanced, Performance, Full, Off) in the tray menu and on the status page, switched live without a restart, with rpm per fan group
* Night mode in the tray: all light and screens at 2 %, kept for the next start
* Pump ring can breathe while it spins (`pump-pulse`), mainboard ARGB brightness (`argb-level`)
* Wireless fans and AIO get their light back on their own when the dongle is plugged in later
* `apply` starts the tray through the autostart task, so the CPU temperature (admin) is there

## 1.0.0

The first release. Lian Li without L-Connect, driven by your AI agent.

* Video on the HydroShift II LCD pump screen and every TL LCD fan screen, different video per screen, rotation, zoom, cross fade between two videos
* Pump screen shows CPU, GPU or water temperature with a small label, swiping from one to the next, in any font (also OTF)
* Running light on the fans, the pump ring and TL wireless fans, stored in the controller
* RAM and mainboard ARGB pulse through OpenRGB, smooth and in one rhythm
* Tray with CPU and GPU temperature as two colored numbers
* Black and white status page with a live demo of the agent
* Agent mode: plain text config, plain commands, AGENTS.md for Claude Code and Codex
* Works out of the box: builds with the compiler inside Windows, draws its own demo animation, imports GIFs without extra tools
* SayRGB Free Gaming License: free for non commercial use, every improvement goes back as a pull request
