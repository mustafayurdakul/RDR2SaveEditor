# RDR2 Save Editor

A Windows editor for Red Dead Redemption 2 Story Mode saves on PC. Edit the save name, cash, honor, random encounter counter, and medals for completed missions. The companion CLI can also list inventory and change quantities in existing stacks.

## Run the editor

Download the latest zip from [Releases](https://github.com/mustafayurdakul/RDR2SaveEditor/releases/latest), unzip it anywhere, and run `RDR2SaveEditor.exe`. It needs 64-bit Windows 10 or 11 and nothing else to install. Every push to `main` publishes a new build.

To build it yourself on 64-bit Windows with the .NET 8 SDK, run these PowerShell commands from the repository root.

```powershell
dotnet build RDR2SaveEditor.sln -c Release
.\src\Rdr2Save.App\bin\x64\Release\net8.0-windows10.0.19041.0\win-x64\RDR2SaveEditor.exe
```

1. Select a slot from the list. The editor finds your saves in `Documents\Rockstar Games\Red Dead Redemption 2\Profiles` by itself. If your game keeps them elsewhere, click the folder button next to the list, or drag an `SRDR3xxxx` file onto the window or onto `RDR2SaveEditor.exe`.
2. The editor reads the save key from the installed game when it opens a save. If the game is not found, start RDR2, load into Story Mode, and use **Find save key…**.
3. Close the game, make your edits, and click **Save** or press **Ctrl+S**. Saving replaces the slot and makes no backup, so keep your own copy.

The editor is portable. It stores no settings, key, backup, or log on the PC, and it needs the game installed on the same PC. The only exception is the folder button: the Windows folder dialog records the chosen folder and the program name in the registry, so the editor warns you before opening it. The editor forgets that folder when it closes.

Setting a mission to gold also fills its objective checklist. For an existing gold medal with unchecked boxes, open the chapter and choose **Complete missing objectives**, then **Save**. **All to gold** also repairs incomplete gold checklists.

To choose individual objectives, open a chapter and click **Edit objectives…** under the mission name. Tick or clear the objectives to preview the medal. Choose **Apply**, then **Save**. Completing at least half earns silver, and completing all earns gold.

Only missions with gold objectives have a medal to change. Strangers and Freaks missions, some side missions, and Lost and Not Quite Found have no gold objectives in the game, so the editor shows them as completed without a medal.

## Screenshots

| Save overview | Chapter medals |
| --- | --- |
| [![Save overview with cash, honor, and encounter fields](docs/screenshots/save-overview.jpg)](docs/screenshots/save-overview.jpg) | [![Chapter 2 missions with individual medal selectors](docs/screenshots/mission-medals.jpg)](docs/screenshots/mission-medals.jpg) |

## CLI and tests

Run `dotnet run --project src/Rdr2Save.Cli` for the command list. For example, `dotnet run --project src/Rdr2Save.Cli -- info .\SRDR30000` prints a slot summary.

Run `dotnet test tests/Rdr2Save.Tests --filter FullyQualifiedName~LogicTests` for the standalone tests. The full suite also needs the game installed (the tests read the key from it) and save fixtures in `test-saves` and `profile-backups`.
