# Validation

## .NET rewrite

- Windows x64 Release build: zero warnings and errors.
- 70 automated tests: unit, CLI contract and synthetic/read-only dry-run tests.
- The 63 historical actions are retained, plus 2 speech actions. All 45 mutation-capable actions support dry-run.
- All 81 current command definitions were compared before and after the dispatcher refactor; no arguments or actions were lost.
- Dry-run tests verify no persistent state, audit, screenshot capture, audio playback or online synthesis. Native capabilities may fail closed when unavailable.
- Registry and tweak guards, recycle-only file operations, snapshot persistence and overwrite confirmation were reviewed and exercised with synthetic fixtures.

## Interactive Windows desktop checks

On a dual-monitor Windows x64 desktop:

- Saved and read back the positions of 100 icons.
- Temporarily moved 63 ordinary shortcuts out of the desktop and back, verifying all 63 files returned intact; no application directories or ordinary documents were moved.
- The restore preview detected 82 changed positions. Actual restore returned 82 verified moves; final preview reported 100 unchanged, 0 missing and 0 moves.
- Confirmed native Windows SAPI playback and an explicit MiMo speech request. No master-volume change.
- Synthetic file and directory recycling and temporary HKCU tweak rollback were verified; no real shutdown, reboot or user-file deletion was executed.

## Limits

Interactive Shell access, monitor brightness, device/voice availability and permissions vary by machine. Actual ARM64 execution and hosted CI results are not claimed by the local test run. A dry-run is a preview, not a guarantee of later operating-system access.

Run the regression suite:

```powershell
dotnet build WinKit.sln -c Release -warnaserror
dotnet run --project WinKit.Tests/WinKit.Tests.csproj -c Release --no-build
```
