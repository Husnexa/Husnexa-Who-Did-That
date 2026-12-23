<div align="center">

<img src="src/WhoDidThat/Assets/logo.png" alt="Who Did That logo, a small detective" width="112">

# Who Did That

**Something on your PC went "ting", flashed or jumped to the front? Press one key and see which program it was.**

![Windows 10 and 11, x64](https://img.shields.io/badge/Windows-10%20%7C%2011%20(x64)-3B82F6)
![.NET 8 WPF](https://img.shields.io/badge/.NET-8%20WPF-8B5CF6)
[![Latest version](https://img.shields.io/github/v/release/Husnexa/Husnexa-Who-Did-That?label=version&color=F59E0B)](https://github.com/Husnexa/Husnexa-Who-Did-That/releases/latest)
[![Build](https://github.com/Husnexa/Husnexa-Who-Did-That/actions/workflows/build.yml/badge.svg?branch=main)](https://github.com/Husnexa/Husnexa-Who-Did-That/actions/workflows/build.yml)
[![MIT license](https://img.shields.io/badge/license-MIT-34D399)](LICENSE)

| The answer | What happened earlier | Options |
|---|---|---|
| <img src="docs/images/answer.png" alt="A small detective says: It was Paint. It opened a window by itself, in front of the others." width="260"> | <img src="docs/images/list-dark.png" alt="List of what happened in the last minutes, dark theme" width="260"> | <img src="docs/images/options.png" alt="A switch for everything the app watches" width="260"> |

The pictures show invented events.

**[Download for Windows](https://github.com/Husnexa/Husnexa-Who-Did-That/releases/latest)** · [What it finds](#what-it-finds) · [What it cannot know](#what-it-cannot-know) · [Privacy](#privacy) · [What is new](CHANGELOG.md)

</div>

## How it works

The app sits quietly beside the clock. When something happens, press **Ctrl + Alt + W** or click the detective. He says who it was, and "Stop it" explains how to switch it off and opens the right page of Windows. The app never closes, blocks or deletes anything itself.

## What it finds

- **Sounds:** which program just made a sound.
- **The "ting" of Windows:** which program asked for it, as far as that can be known (see below).
- **Windows that flash and vanish:** also black command windows, with the program that ran inside and the one that started it.
- **Programs that jump to the front** while you do something else.
- **Windows and adverts that open by themselves.** Windows you opened with a click or a key are left out.
- **Notifications:** which app sent one, and if you switch it on, which website it came from.

When a helper such as PowerShell did it, the answer also names the program behind it: "It was Windows PowerShell, started by …".

Every one of these has its own switch in the options, and so do the shortcut and the start with Windows. "Website names" and "Start with Windows" are off in the app until you want them; the setup asks about the start with Windows.

## What it cannot know

- **The very first lone "ting".** Windows plays its own sounds for other programs and does not say for whom. If a notification or a new window came with it, the answer is clear. If not, the app compares which programs were awake at that very moment with how often each is awake anyway. The first time it usually says "Maybe it was …"; when the same program does it again, it says "probably". In the last two tests, 48 such sounds from twelve test programs, the right one was named at every sound after the first (36 of 36) and no wrong one was. In the first minute after its start the app is more careful.
- **Right after your own click.** When a program comes forward within 0.7 seconds of your click in another one, nobody can tell whether you wanted that. The app then says just what it saw: "It came to the front right after your click."
- **Before the app was running.** It only knows what happened while it was open.
- So far it has been tested on one PC with Windows 11. If it names the wrong program on yours, please [open an issue](https://github.com/Husnexa/Husnexa-Who-Did-That/issues/new).

## Download

Both files are on the [releases page](https://github.com/Husnexa/Husnexa-Who-Did-That/releases/latest). Free, for Windows 10 and 11 (64-bit).

| File | Size | For whom |
|---|---|---|
| `WhoDidThat-Setup` | about 2 MB | Almost everyone. If the PC has no .NET Desktop Runtime (8 or later), the setup gets it from Microsoft once, about 60 MB, and Windows asks for permission. |
| `WhoDidThat-Portable` | about 63 MB | PCs without internet, or for a USB stick. Nothing to install, .NET is inside. |

The app is not code-signed, so SmartScreen may warn at the first start. Every release has a `SHA256SUMS.txt` to check a download against.

## Privacy

- **Nothing leaves your PC.** No account, no telemetry, no update check; the app never uses the internet.
- **No sound and no picture is recorded.** For sounds the app reads the loudness meter that Windows keeps for each program.
- **What you type is never seen.** There is no keyboard hook. To tell your own actions from those of a program, the app asks Windows only about the mouse buttons and the keys Alt, Win, Tab and Enter.
- **Messages are not read.** From the notification list of Windows it takes the app and the time. With "Website names" on, it also takes the address of the website, nothing else.
- **It forgets.** Events stay in memory for about an hour at most and are gone when the app closes; you choose whether the list shows the last 5, 10, 30 or 60 minutes. Only your options are saved, in `%LOCALAPPDATA%\Who Did That`.
- **No administrator rights, no driver.**

## Languages

English, Urdu, Arabic, Spanish, Portuguese, French, German and Chinese (Simplified). Urdu and Arabic run from right to left. The translations were made with AI and have not been checked by native speakers yet; corrections are welcome.

<img src="docs/images/list-ur.png" alt="The list in Urdu, from right to left" width="300">

## Build

Needs the [.NET 8 SDK](https://dotnet.microsoft.com/download), and [Inno Setup 6](https://jrsoftware.org/isdl.php) for the installer.

```powershell
dotnet run --project src\WhoDidThat.Probe -c Release -- trial logic   # quick checks
.\scripts\build.ps1 -Installer                                        # setup and portable file in dist
```

| Folder | Content |
|---|---|
| `src/WhoDidThat.Core` | Watching sounds, windows, notifications and processes, and turning them into sentences. No packages. |
| `src/WhoDidThat.Core/Languages` | The texts of the seven other languages, one file each |
| `src/WhoDidThat` | The WPF app |
| `src/WhoDidThat.Probe` | A test program that beeps, flashes windows and steals the focus on purpose, and checks what the app says about it (`trial sound`, `console`, `windows`, `choice`, `popup`, and `ting`) |

## License

[MIT](LICENSE) © M. Husnan (Husnexa)
