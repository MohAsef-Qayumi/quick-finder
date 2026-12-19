# Quick Finder

<img src="icon-48.png" width="48" alt="Quick Finder icon">

A small Spotlight-style search box for Windows. Press a shortcut, type a few letters, and open a folder, file, app or Windows setting.

It's one `.exe` with nothing to install, because it uses the .NET Framework that comes with Windows.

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

---

Designed & developed by Mohammad Asef
