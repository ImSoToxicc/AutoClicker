# AutoClicker

A small, open-source Windows program that automates the mouse and keyboard in any application: a precise auto-clicker, and macros you record or build step by step.

**[Download the latest version](https://github.com/ImSoToxicc/AutoClicker/releases/latest)** · Windows 11, 64-bit (Windows 10 should work but has not been tested) · MIT license

![Macro editor: a timeline of the macro above its list of steps](docs/macros.png)

The interface is available in English and French. It follows the language of Windows, and you can change it in *Settings*.

## Getting started

1. Download `AutoClicker.exe` and put it in a folder of its own: it keeps its macros and settings next to it.
2. Run it. If Windows asks for it, install the [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) (x64).

The program is not signed with a paid certificate, so SmartScreen may show "Windows protected your PC" the first time. [Check your download](#check-your-download), then choose *More info*, *Run anyway*.

| Key | What it does |
|---|---|
| F6 | Start or stop the auto-clicker |
| F7 | Play or stop the macro on screen |
| F8 | Start or finish a recording |
| F9 | Stop everything immediately |

These can be changed in *Settings*. While AutoClicker is open, F6, F7 and F8 are reserved for it. F9 only is during an activity.

## What it can do

**Auto-clicker.** Repeats a click or a key, from every millisecond to every 24 hours, under the cursor or at a fixed place, with optional randomness. It can also run only while the shortcut is held.

![Auto-clicker: the current setup in one sentence, with a time ruler of the clicks](docs/auto-clicker.png)

**Macros.** Press F8, do things, press F8 again, then F7 to replay. Every step can be edited, moved, tested alone or used as a starting point. Available steps:

- mouse: click, move, drag and drop, wheel, click on an image found on screen;
- keyboard: key, combination, text in any language, key held down;
- waiting: fixed or random pause, until a colour or an image appears;
- logic: loops, and conditions on a colour or an image;
- applications: bring a window forward, open a program, a file or a website.

Each macro can have its own shortcut, and can run without the window, from a Windows shortcut or the Task Scheduler:

```
AutoClicker.exe --play "Macro name"
```

## Security and privacy

An auto-clicker has to listen to the keyboard and simulate input, so you are right to ask what it does with that. All of the source is in this repository, in plain, commented C#, with no obfuscation and no third-party packages.

- **No network.** The program contains no networking code: no telemetry, no account, no update check. A website only opens if a macro step says so, in your own browser.
- **Your keystrokes are not kept.** Global hooks watch for shortcuts ([`Hooks.cs`](src/Hooks.cs)). Keys are only stored between the moment you start a recording and the moment you stop it, with a banner on screen the whole time.
- **Recordings are readable files.** Whatever you type while recording is saved as plain text, *passwords included*. Do not record a password, and read a macro before sharing it.
- **It stays in its folder.** It writes `Macros\`, `reglages.json` (settings) and `trusted.json` (fingerprints of your macros) next to the program. Nothing in the registry, nothing at startup. To uninstall it, delete the folder.
- **No administrator rights by default.** They are only requested if you click *Restart as administrator*, which is needed to act on applications that are themselves elevated. Macros then run elevated too, so only do it when you need it.
- **Macros from other people ask first.** A macro can do anything you can do with a keyboard and mouse, including opening programs. One that was not made on your PC shows what it opens and types, and only plays if you agree. Say no if you do not understand what it does.

As with any software, this is not a guarantee that there are no bugs. If you find a security problem, please [open an issue](https://github.com/ImSoToxicc/AutoClicker/issues).

### Check your download

Releases are built from this source by [GitHub Actions](.github/workflows/build.yml), not on someone's PC. You can check that your file is that one:

```powershell
Get-FileHash AutoClicker.exe        # compare with SHA256SUMS.txt in the release
gh attestation verify AutoClicker.exe --repo ImSoToxicc/AutoClicker
```

Only download it from this page. A copy found elsewhere may have been modified.

## Limits

- **Online games with anti-cheat** (League of Legends, Valorant…): simulated input may be blocked, and automation can get your account banned. Close AutoClicker before playing.
- The lock screen and Windows permission prompts (UAC) cannot be automated.

## Build it yourself

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

```
dotnet publish src -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o dist
dotnet run --project tests              # no simulated input, no window (add -- --english or -- --light for the variants)
dotnet run --project tests -- --live    # real input: takes over the mouse and keyboard for about 30 seconds
```

| File | Role |
|---|---|
| [`Engine.cs`](src/Engine.cs) | Runs one activity at a time and stops it |
| [`Player.cs`](src/Player.cs), [`Recorder.cs`](src/Recorder.cs) | Play a macro, turn raw input into steps |
| [`Input.cs`](src/Input.cs), [`Hooks.cs`](src/Hooks.cs) | Send input, listen to input |
| [`Screen.cs`](src/Screen.cs) | Capture the screen, find an image or a colour |
| [`Model.cs`](src/Model.cs) | Steps, macros, settings, files and trust |
| [`MainWindow.xaml.cs`](src/MainWindow.xaml.cs), [`StepEditor.cs`](src/StepEditor.cs), [`Visuals.cs`](src/Visuals.cs) | Interface |
| [`Lang.cs`](src/Lang.cs) | English and French texts |

## License

[MIT](LICENSE): use it, change it and share it freely. It comes with no warranty.
