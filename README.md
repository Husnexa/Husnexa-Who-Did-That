<div align="center">

<img src="src/WhoDidThat/Assets/logo.png" alt="Who Did That logo, a small detective" width="112">

# Who Did That

**Something on your PC went "ting", flashed or jumped to the front? Press one key and see which program it was.**

![Windows 10 and 11, x64](https://img.shields.io/badge/Windows-10%20%7C%2011%20(x64)-3B82F6)
![.NET 8 WPF](https://img.shields.io/badge/.NET-8%20WPF-8B5CF6)
[![Latest version](https://img.shields.io/github/v/release/Husnexa/Who-Did-That?label=version&color=0A63D6)](https://github.com/Husnexa/Who-Did-That/releases/latest)
[![Build](https://github.com/Husnexa/Who-Did-That/actions/workflows/build.yml/badge.svg?branch=main)](https://github.com/Husnexa/Who-Did-That/actions/workflows/build.yml)
[![MIT license](https://img.shields.io/badge/license-MIT-34D399)](LICENSE)

<img src="docs/images/demo.gif" alt="Demo: an advert opens by itself, Ctrl + Alt + W brings a small detective who names the program, Block closes the window from then on. A click on the card opens the app window, where known programs and a website are ticked, blocks can be taken back and the theme is chosen. Then an unknown program makes a ting, the detective comes up by himself, and after one press on I know it he stays away" width="900">

**[Download for Windows](https://github.com/Husnexa/Who-Did-That/releases/latest)** · [What it finds](#what-it-finds) · [Pictures](#pictures) · [Exact names](#exact-names-for-the-ting) · [What it cannot know](#what-it-cannot-know) · [Privacy](#privacy) · [Support](#support) · [What is new](CHANGELOG.md)

</div>

## Download

Both files are on the [releases page](https://github.com/Husnexa/Who-Did-That/releases/latest). Free, for Windows 10 and 11 (64-bit).

| File | Size | For whom |
|---|---|---|
| `WhoDidThat-Setup` | about 2 MB | Almost everyone. If the PC has no .NET Desktop Runtime (8 or later), the setup gets it from Microsoft once, about 60 MB, and Windows asks for permission. |
| `WhoDidThat-Portable` | about 66 MB | PCs without internet, or for a USB stick. Nothing to install, .NET is inside. It unpacks a few parts of .NET into the temporary folder of Windows; a newer version clears away those of the older one. |

The setup installs for you alone, without an administrator and without a question about it. For all users of the PC, start it with `/ALLUSERS`.

The app is not code-signed, so SmartScreen may warn at the first start. Every release has a `SHA256SUMS.txt` to check a download against:

```powershell
Get-FileHash .\WhoDidThat-Setup-1.5.5.exe
```

## How it works

The app sits quietly beside the clock. When something happens, press **Ctrl + Alt + W**. The little detective says who it was, "How to stop it" explains how to switch it off and opens the right page of Windows, and "Block" stops it from inside the app. On keyboards where Ctrl + Alt + W types a letter, choose Win + F9 or Ctrl + Alt + F9 in the options. For the sounds of Windows the button says what it really does: "Mute all Windows sounds".

**The card and the app.** The keys bring a small card in the corner for a quick look, gone with the next click elsewhere. A click on the card, or the icon beside the clock, opens the app: a window of its own with the list of the last minutes, the programs you know, what is blocked, and the options. Closing the window does not stop the watching; "Exit" in the menu of the icon does.

**Programs you know.** With the switch on the page "Programs you know", the card also comes up on its own when an unknown program did something or an unknown website sent a notification, even one without a sound, for six seconds or as long as you choose, and without taking you out of your work. You decide which programs you know: tick them in the list, type the name of an installed program or a website (such as facebook.com), pick from "All programs", choose the file of any other program, or press "I know it" on the card, and they never bring it up. The app also notes the folder of a program you know: when something else comes with the same name, the card comes up and says so. Nothing is ticked by itself. It stays away when the app can only guess, and over films, games and presentations. While "Do not disturb" of Windows is on, a notification without a sound does not bring it up. This is off until you switch it on.

**Block, and Undo.** The app blocks only what you choose, and every block has an Undo: on the card, and as a switch on the page Blocked, where "Remove" also takes it off the list.

| Blocked | What happens |
|---|---|
| Sound of a program | Only that program is silent, with the same switch as in the volume mixer |
| Sounds of Windows | Silent for all programs; Windows cannot do it for one |
| Black window | Hidden as soon as it opens, its work goes on. A short flash can remain |
| Window or advert that pops up | Closed as soon as it opens. Other windows of the same program are left alone |

Blocks work while the app runs. When you end or uninstall it, or Windows shuts down, sounds and hidden windows come back. If the app was ended by force, it still knows them at its next start. Windows of browsers and of Windows itself cannot be blocked, nor those of programs that run as administrator. For notifications "How to stop it" opens the page of Windows, or says where the browser keeps the switch for a website, because Windows lets other programs switch them off but not on again.

## What it finds

- **Sounds:** which program just made a sound.
- **The "ting" of Windows:** which program asked for it, as a good guess, or exactly if you allow it (see below).
- **Windows that flash and vanish:** also black command windows, with the program that ran inside and the one that started it.
- **Programs that jump to the front** while you do something else.
- **Windows and adverts that open by themselves.** Windows you opened with a click or a key are left out. When a program you are working in opens one some seconds later, the app says just that, "while you were using it", and blames nobody.
- **Notifications:** which app sent one, and for a browser also which website it came from, however many tabs are open.

When a helper such as PowerShell did it, the answer also names the program behind it: "It was Windows PowerShell, started by …".

Every one of these has its own switch in the options, and so do the shortcut and the start with Windows. The setup asks about the start with Windows.

**Theme and updates.** Light, dark, or like Windows. When a new version is out, the detective comes up by himself and says so, without taking you out of your work, and the icon beside the clock gets a dot. "Later" sends him away for a week; one press on "Update to …" fetches the new version, checks it against its checksum and puts it in place. Versions before 1.2.0 have no such button, so get this one by hand once.

## Pictures

| A window | A "ting" | An unknown program |
|---|---|---|
| <img src="docs/images/answer.png" alt="A small detective says: It was Paint. It opened a window by itself, in front of the others." width="270"> | <img src="docs/images/ting.png" alt="The detective says: It was Example Mail. It made Windows play a sound." width="270"> | <img src="docs/images/alert.png" alt="The card that came up by itself, with the button I know it, dark theme" width="270"> |

| What happened earlier | Programs you know |
| --- | --- |
| <img src="docs/images/list-dark.png" alt="The app window, dark theme: the list of the last minutes, with one entry opened" width="400"> | <img src="docs/images/known.png" alt="The app window: the switch for the card, a field to add any program or website, and the checklist" width="400"> |

| Blocked | Options |
| --- | --- |
| <img src="docs/images/blocked.png" alt="The app window: two blocked programs, each with a switch and a Remove button" width="400"> | <img src="docs/images/options.png" alt="The app window, dark theme: a switch for everything the app watches" width="400"> |

The pictures and the demo show invented events. The desktop in the demo is drawn, the card and the app window are the real ones.

## Exact names for the "ting"

Windows does keep a record of who called whom, but only an administrator may read it. Switch on **Options > Exact names for sounds of Windows**, and Windows asks for your permission. From then on the first ting already has its name: "It was …" instead of a guess. If a program plays a sound of Windows by itself, the app says "probably".

- It is off until you switch it on. The app itself never gets administrator rights.
- With your permission a second, small copy of the app listens to that record. It sees which program called which, never what they said, writes nothing to disk, and hands the app only a process number, a time and which of the two cases it was.
- That copy ends with the app, so after each start of the app you give the permission again, with "Allow exact names" on the card or in the app. Nothing with administrator rights stays behind on your PC.

In a live test on one PC, eight test programs each made one such sound for the first time, two of them almost together. All eight got the right name, six as certain and the two that played it by themselves as "probably".

## What it cannot know

- **The first lone "ting", unless you allow exact names.** Windows plays its own sounds for other programs and does not tell normal apps for whom. Without the permission above, the app compares which programs were awake at that moment with how often each is awake anyway. The first time it says "I am not sure yet" or "Maybe it was …"; when the same program does it again, it says "probably". On two recordings with 48 such sounds from twelve test programs it named the right one at 35 of the 36 sounds after the first, said "Maybe" with the right name at the other, and named no wrong one. One of the two recordings had also been used to improve the guess.
- **Right after your own click.** When a program opens a window or comes forward within 0.7 seconds of your click in another one, nobody can tell whether you wanted that. The app then names it and says just what it saw: "It opened a window right after your click."
- **A window of the very program you are using.** If it opens one while you work in it, the app cannot tell a slow answer to your click from an advert of that program. It is in the list, where you can block it. The card comes up for it only when it looks like an advert: without a title bar, over all other windows, in a corner of the screen.
- **Before the app was running.** It only knows what happened while it was open.
- So far it has been tested on one PC with Windows 11. If it names the wrong program on yours, please [open an issue](https://github.com/Husnexa/Who-Did-That/issues/new).

## Privacy

- **Nothing about you leaves your PC.** No account, no telemetry. The app uses the internet for one thing only: after each start and once a day it asks GitHub for the number of the newest version. You can switch that off under Options, and a new version is only fetched when you press the button.
- **No sound and no picture is recorded.** For sounds the app reads the loudness meter that Windows keeps for each program.
- **What you type is never seen.** There is no keyboard hook. To tell your own actions from those of a program, the app asks Windows only about the mouse buttons, the keys that open windows (Ctrl, Alt, Win, Tab, Enter, Esc, Delete, Print Screen, the menu key and F1 to F12), and how long ago the last input was, not what it was. It never asks about letters or digits.
- **Messages are not read.** From the notification list of Windows it takes the app and the time. For a browser it also takes the address of the website, nothing else; "Website names" switches that off.
- **It forgets.** Events stay in memory for about an hour at most and are gone when the app closes; you choose whether the list shows the last 5, 10, 30 or 60 minutes. Only your options are saved, in `%LOCALAPPDATA%\Who Did That`. They hold the programs you know and what you blocked, with the title of a blocked window; of a command line only a fingerprint.
- **No driver, and no administrator rights unless you allow exact names for the "ting".**

## Languages

English, Urdu, Arabic, Spanish, Portuguese, French, German, Chinese (Simplified), Russian, Polish, Turkish, Japanese and Korean. The app and its setup follow the language of Windows, and another one can be chosen in the options of the app. Urdu and Arabic run from right to left. The translations were made with AI, and every sentence was checked a second time, also with AI. If something still sounds odd in your language, a correction is welcome.

<img src="docs/images/languages.png" alt="The same answer in Japanese, Russian, Turkish, Korean, Polish and Spanish" width="800">

<img src="docs/images/setup.png" alt="The setup in Japanese, Urdu and Spanish: it asks for a desktop shortcut and for starting with Windows" width="800">

<img src="docs/images/list-ur.png" alt="The list in Urdu, from right to left" width="560">

## Build

Needs the [.NET 8 SDK](https://dotnet.microsoft.com/download), and [Inno Setup 6](https://jrsoftware.org/isdl.php) for the installer.

```powershell
dotnet run --project src\WhoDidThat.Probe -c Release -- trial logic   # quick checks
.\scripts\build.ps1 -Installer                                        # setup and portable file in dist
```

| Folder | Content |
|---|---|
| `src/WhoDidThat.Core` | Watching sounds, windows, notifications and processes, and turning them into sentences. No packages. |
| `src/WhoDidThat.Core/Languages` | The texts of the twelve other languages, one file each |
| `src/WhoDidThat` | The WPF app |
| `src/WhoDidThat.Probe` | A test program that beeps, flashes windows and steals the focus on purpose, and checks what the app says about it (`trial sound`, `console`, `windows`, `choice`, `popup`, `ting` and `exact`) |

## Support

Questions, problems, ideas or a better translation: email **[support@husnexa.pk](mailto:support@husnexa.pk)** or [open an issue](https://github.com/Husnexa/Who-Did-That/issues).

Website: **[husnexa.pk/apps/who-did-that](https://husnexa.pk/apps/who-did-that/)**

## License

[MIT](LICENSE) © 2026 [M. Husnan (Husnexa)](https://github.com/Husnexa)
