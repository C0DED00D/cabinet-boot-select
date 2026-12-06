# cabinet-boot-select

Small Windows helpers for a PC that drives more than one arcade setup (for example a racing cabinet and a
virtual pinball table) and should start the right thing at logon. C# / .NET 10, Windows only.

## BootSelect (`src/BootSelect`)

Run at logon. It polls the **primary display's resolution**, waits until the same profile has matched a few checks in
a row (displays can come up late or switch modes during startup), then runs that profile's programs and exits.

- Profiles: `config/boot-select.json` (copy `config/boot-select.example.json`; comments allowed). Each profile has a
  `width`/`height` (plus optional `otherSizes`) and a `run` list of programs (relative to this folder or absolute)
  or URLs such as `steam://rungameid/<app id>`.
- `audioOutput`: part of an audio output's name; that output becomes the Windows default before anything starts.
- `keepOnTop`: process names (without `.exe`) whose windows on a non-primary monitor are kept above the taskbar while
  the game runs, and a window sized to just the space above the taskbar is stretched to the whole monitor. Written
  for Pinball FX's backglass and DMD windows on the backglass screen. Smaller windows are kept above bigger ones on
  the same monitor, so the DMD stays in front of the backglass.
- Command line: `--dry-run` (log the choice, start nothing), `--list` (log the displays), `--set-audio NAME`,
  `--keep-on-top` (only the keepOnTop watch, for a game started by hand).
- Log: `runtime/logs/boot-select.log`.

`scripts/boot-select.cmd` starts it and retries for a few minutes if Windows refuses the unsigned exe right after boot
(Smart App Control sometimes does). To start at logon, put a shortcut in `shell:startup`:
`C:\Windows\System32\cmd.exe /c "<repo>\scripts\boot-select.cmd"`, run minimized.

## AtGamesMouse (`src/AtGamesMouse`)

A tray app that turns two buttons of one USB controller (matched by VID/PID, read through Raw Input) into the left
and right mouse buttons, so a pinball table's buttons can click through menus. Other controllers are ignored.
Settings: `config/atgames-mouse.json`; `--dry-run` logs button numbers instead of clicking. Log:
`runtime/logs/atgames-mouse.log`.

## Build

    dotnet build src/CabinetBootSelect.sln

Needs the .NET 10 SDK. Settings and logs are found by walking up from the exe to the folder with `config/`
(or set `CABINET_BOOT_ROOT`).

## License

MIT, see `LICENSE`.
