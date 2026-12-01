# Steam Idle

[Русский](README.md) · English

Steam Idle is a Windows x64 desktop utility that starts background game sessions through the local Steam client and manages achievements for games on your account. Steam shows the selected games as running. Background sessions work without installing the games.

**[Download SteamIdle.exe from Releases](https://github.com/jarnetu/SteamIdle/releases/latest)**

## Quick start

1. Open the Steam desktop client and sign in.
2. Run `SteamIdle.exe`. Search by game title or App ID, check the games you want, then select **Запустить выбранные** (Start selected).
3. To add a game manually, paste its App ID or Steam store URL and select **Добавить** (Add). Steam checks access to the game.
4. To end the sessions, select **Остановить все** (Stop all) or **Выход** (Exit) in the Steam Idle tray menu.

## Features

- **Library.** Reads the local Steam cache and supports search, manual additions, and multi-game selection.
- **Background sessions.** Minimize to the system tray and see running games in the tray menu. Steam Idle restores the last saved set of sessions when it restarts or reconnects to the same Steam account.
- **Windows startup.** Use Settings to start Steam Idle when you sign in to Windows or clear the saved set of games.
- **Achievements.** Unlock or reset achievements for selected games after confirming the action. Results are reported for each game. Steam may reject individual changes. A reset may remove the original unlock dates.

Requires Windows x64 and the Steam desktop client. The utility uses the local Steam client interfaces and requires no password or Steam Web API key. The app interface is in Russian.

## Build from source

Download the release source archive or clone the repository. Open PowerShell in the project directory and run:

```powershell
.\Build.ps1
```

The script uses the 64-bit C# compiler included with .NET Framework and creates `SteamIdle.exe` beside the script. The WinForms source, build script, application manifest, and icon are in the repository root.

Steam interface definitions were checked against [Steam Achievement Manager](https://github.com/gibbed/SteamAchievementManager). The application cache format was checked against [SteamAppInfo](https://github.com/xPaw/SteamAppInfo).
