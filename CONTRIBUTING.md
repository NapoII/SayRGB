# Contributing

Forks and pull requests are welcome. Here is how to keep lianlictl what it is.

## The bar

* **Small.** No new dependency unless it ships with Windows. No framework, no package manager.
* **Readable.** Someone should understand a change in five minutes. Comments say why, not what.
* **Real hardware.** Say which devices you tested on. Untested protocol code is a guess.
* **Never fan or pump speed.** lianlictl does light and screens. Speed stays with the BIOS.
* **User first.** If a feature needs explaining, make it simpler until it does not.

## New device

1. Open an issue with the "New device" template: name, USB ID (`Get-PnpDevice -PresentOnly | ? InstanceId -match 'VID_'`) and what you want it to do.
2. If [lian-li-linux](https://github.com/sgtaziz/lian-li-linux) already speaks to it, port that part.
3. Add it to the table in the README.

## Build and test

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1
bin\lianlictl.exe selftest
bin\lianlictl.exe list
```

## Writing style

Docs and UI text: short sentences, plain words, no buzzwords.
