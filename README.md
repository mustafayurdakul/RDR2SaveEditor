# RDR2 Save Editor

A Windows editor for Red Dead Redemption 2 Story Mode saves on PC. Edit the save name, cash, honor, random encounter counter, and medals for completed missions. The companion CLI can also list inventory and change quantities in existing stacks.

## Run the editor

On 64-bit Windows with the .NET 8 SDK, run these PowerShell commands from the repository root.

```powershell
dotnet build RDR2SaveEditor.sln -c Release
.\src\Rdr2Save.App\bin\x64\Release\net8.0-windows10.0.19041.0\win-x64\RDR2SaveEditor.exe
```

1. Select a detected slot or choose **Open save file…** to browse for an `SRDR3xxxx` file.
2. If prompted, use **Find save key…** and follow the dialog. The editor remembers the key on this PC.
3. Close the game, make your edits, and click **Save** or press **Ctrl+S**. The editor keeps a timestamped `.bak` beside the original slot.

Setting a mission to gold also fills its objective checklist. For an existing gold medal with unchecked boxes, open the chapter and choose **Complete missing objectives**, then **Save**. **All to gold** also repairs incomplete gold checklists.

To choose individual objectives, open a chapter and click **Edit objectives…** under the mission name. Tick or clear the objectives to preview the medal. Choose **Apply**, then **Save**. Completing at least half earns silver, and completing all earns gold.

Only missions with gold objectives have a medal to change. Strangers and Freaks missions, some side missions, and Lost and Not Quite Found have no gold objectives in the game, so the editor shows them as completed without a medal.

## Screenshots

| Save overview | Chapter medals |
| --- | --- |
| [![Save overview with cash, honor, and encounter fields](docs/screenshots/save-overview.jpg)](docs/screenshots/save-overview.jpg) | [![Chapter 2 missions with individual medal selectors](docs/screenshots/mission-medals.jpg)](docs/screenshots/mission-medals.jpg) |

## CLI and tests

Run `dotnet run --project src/Rdr2Save.Cli` for the command list. For example, `dotnet run --project src/Rdr2Save.Cli -- info .\SRDR30000` prints a slot summary.

Run `dotnet test tests/Rdr2Save.Tests --filter FullyQualifiedName~LogicTests` for the standalone tests. The full suite also needs the local save key and save fixtures in `test-saves` and `profile-backups`.
