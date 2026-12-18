# Contributing

Forks and pull requests are welcome. More than welcome: the license requires that every improvement comes back here as a pull request, so everyone with the same hardware gets it.

Working with an AI agent? It already knows the steps from [AGENTS.md](AGENTS.md#give-it-back-forks-and-pull-requests). Just say "send this as a pull request to NapoII/SayRGB".

Here is how to keep SayRGB what it is.

## The bar

* **Small.** No new dependency unless it ships with Windows. No framework, no package manager.
* **Readable.** Someone should understand a change in five minutes. Comments say why, not what.
* **Real hardware.** Say which devices you tested on. Untested protocol code is a guess.
* **Never fan or pump speed.** SayRGB does light and screens. Speed stays with the BIOS.
* **User first.** If a feature needs explaining, make it simpler until it does not.

## New device

1. Open an issue with the "New device" template: name, USB ID (`Get-PnpDevice -PresentOnly | ? InstanceId -match 'VID_'`) and what you want it to do.
2. If [lian-li-linux](https://github.com/sgtaziz/lian-li-linux) already speaks to it, port that part.
3. Add it to the table in the README.

## Build and test

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1
bin\sayrgb.exe selftest
bin\sayrgb.exe list
```

## Writing style

Docs and UI text: short sentences, plain words, no buzzwords.
