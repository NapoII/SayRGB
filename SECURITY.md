# Security

SayRGB talks directly to USB devices and, for the CPU temperature, uses the signed PawnIO driver. It opens one local web page on `127.0.0.1:7377` while the status page is open.

What it does to stay safe:

* The status page only answers requests to `localhost` (checks the Host header) and every change needs a custom header, so other websites cannot control it.
* No network access except the local OpenRGB server on `127.0.0.1:6742` and, at build time, one pinned and checksum verified download of the PawnIO module.
* It never writes firmware, never touches the SMBus directly and never changes pump or fan speed.

## Report a problem

Please do not open a public issue for a security problem. Use GitHub's private report instead: **Security** tab, then **Report a vulnerability**.

You get an answer within a few days.
