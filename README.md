<div align="center">

<img src="icon-source.png" width="96" alt="Quick Finder logo">

# Quick Finder

**Spotlight-style search for Windows: folders, files, apps and settings.**

![Windows 10 and 11](https://img.shields.io/badge/Windows-10%20%7C%2011-0078D4)
![C#](https://img.shields.io/badge/C%23-.NET%20Framework%204-7C3AED)
![Size](https://img.shields.io/badge/app%20size-390%20KB-22C55E)
![No dependencies](https://img.shields.io/badge/installs-none-F59E0B)
[![MIT license](https://img.shields.io/badge/license-MIT-2563EB)](LICENSE)

[Get started](#get-started) · [Features](#features) · [Shortcuts](#shortcuts) · [Settings](#settings)

<img src="docs/hero.png" width="860" alt="Quick Finder window">

</div>

Press **Ctrl + Space**, type a few letters, and press **Enter**. Quick Finder predicts what you're typing and forgives small spelling mistakes.

| Apps, folders and files | Windows settings |
|:---:|:---:|
| <img src="docs/apps-and-files.png" alt="Apps, folders and files"> | <img src="docs/settings.png" alt="Windows settings"> |

## Get started

1. Download this repository (**Code › Download ZIP**) and unzip it.
2. Double-click `build.bat`. It creates `QuickFinder.exe` with the C# compiler that ships with Windows.
3. Run `QuickFinder.exe` and press **Ctrl + Space**.

Quick Finder starts with Windows by default. You can turn that off in the tray menu.

## Features

- **Folders and apps:** indexes your folders and everything in the Start menu, including Store apps.
- **Files:** uses the Windows Search index, by file name and by the text inside documents.
- **File types:** add a word such as `pdf`, `photos` or `slides` to narrow the results.
- **Typos:** small spelling mistakes still find the right item, and words can be in any order.
- **Windows settings and system actions:** search for them by name.
- **Right-click menu** on every result, and a list of recent items.

## Shortcuts

| Action | Key |
|---|---|
| Open the search box | **Ctrl + Space** |
| Open the selected result | **Enter** |
| Show it in its folder | **Ctrl + Enter** |
| Open a terminal there | **Shift + Enter** |
| Open in VS Code | **Alt + Enter** |
| Run as administrator | **Ctrl + Shift + Enter** |
| Copy the path | **Ctrl + Shift + C** |
| Accept the suggestion | **Tab** or **→** |
| More actions | **Shift + F10** or right-click |
| Remove a recent item | **Delete** |
| Clear, then close | **Esc** |

## Settings

Settings are in `%USERPROFILE%\.quickfinder\config.ini` (tray icon › **Edit settings…**). You can change the shortcut, theme, search folders, excluded folders and favourites.

## Privacy

Quick Finder searches on your PC and makes no network connections of its own.

## Contributing and license

See [CONTRIBUTING.md](CONTRIBUTING.md) to build, report a bug or send a change. Published builds are on the [Releases](https://github.com/MohAsef-Qayumi/quick-finder/releases) page.

[MIT](LICENSE)

## More small Windows apps

- [Linguix](https://github.com/MohAsef-Qayumi/linguix): translator and English-learning helper
- [Glass Notes](https://github.com/MohAsef-Qayumi/glass-notes): sticky notes and daily goals
- [Pulse](https://github.com/MohAsef-Qayumi/pulse): system monitor

---

<div align="center">

Designed & developed by **[Mohammad Asef](https://github.com/MohAsef-Qayumi)**

<sub>Screenshots use sample content.</sub>

</div>
