# WinKit development guidance

WinKit is a native Windows CLI written in C# targeting .NET 10. Its two-level command
tree, JSON envelope, exit codes and safety guards are public contracts. No third-party
NuGet dependencies are required. The default implementation uses .NET.

## Layout

- `WinKit.sln`: root solution.
- `WinKit/`: CLI, native domains, core helpers and embedded TOML tweaks.
- Command dispatcher partials group related feature areas with shared guards.
  Icon layout partials separate native declarations, desktop session, models/plan,
  backup and commands. Tweak partials separate definition parsing, queries,
  snapshot storage and execution. Domain types and registry safety belong to
  the domains, not the CLI or application dispatch layer.
- `WinKit.Tests/`: zero-package regression runner; unit and CLI contract tests use feature-specific partial files with shared registration and helpers.
- `README.md` and `README.zh-CN.md`: user documentation; `VALIDATION.md`: verification history.

## Build and test

```powershell
dotnet build WinKit.sln -c Release
dotnet run --project WinKit.Tests/WinKit.Tests.csproj -c Release --no-build
dotnet publish WinKit/WinKit.csproj -c Release -r win-x64 --no-self-contained -p:PublishSingleFile=true -o out/win-x64
```

Changes must build with zero warnings/errors and pass the test runner. Test new commands
through the actual CLI, including schema, JSON errors and dry-run. No real destructive
system operations in automated tests. Do not invoke MiMo in tests or expose credentials.
The DryRunMatrixTests suite exercises every mutation-capable command, checks synthetic fixtures and verifies that previews do not write persistent state. Native live checks should be read-only, synthetic fixtures or explicitly authorized
local actions.

## Implementation

- Single source of truth for commands: `WinKit/Cli/CommandTree.cs`; dispatch through
  `WinKit/App/CommandDispatcher.cs`. Use the existing `WinException` and JSON envelope.
- Keep domain code independent of output rendering. Native COM resources must be released;
  use STA where needed. All mutating commands must honor dry-run and existing safety guards.
- Preserve command and error semantics. Add tests and user documentation with new commands.
- Avoid new dependencies unless justified. Do not log secrets, speech text or clipboard content.
- Use LF line endings, nullable reference types and idiomatic C#.

## Version control

Jujutsu owns this working copy. Use `jj status`, `jj diff`, `jj describe`, and `jj new`;
do not use Git to edit the working tree or index. Commit one purpose at a time with the
existing conventional-commit style. Preserve the historical `rust` bookmark and independent working copies.
Do not push, publish releases, alter installed commands, or change unrelated files without
authorization. Build artifacts under bin, obj and out remain ignored.
