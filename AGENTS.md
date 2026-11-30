# AGENTS.md

Guide for coding agents working on this repository. User-facing docs: [README.md](README.md) (French).

## What this is

`router.exe`: a Windows `http`/`https` handler registered as the default browser. It finds the calling process (parent), picks a Chrome profile from rules in `%APPDATA%\BrowserRouter\config.json`, and starts Chrome with `--profile-directory`. It runs on **every link click**, so startup time and robustness come first.

## Commands

```powershell
dotnet build BrowserRouter.sln
dotnet test BrowserRouter.sln
build\publish.ps1                                   # Native AOT -> publish\aot\router.exe (needs VS C++ build tools)
build\publish.ps1 -Variant single,single-r2r,single-r2r-trim,aot
build\benchmark.ps1 -Iterations 40 -OutFile docs\benchmark.md   # startup benchmark (PowerShell 7)
simulation\build.ps1                                # publish router (aot) + SimHelper to simulation\out
simulation\New-Sandbox.ps1 -Template Basic -Launch  # end-to-end run in Windows Sandbox
```

Always run `dotnet test` before you finish. Run the `Basic` sandbox scenario when a change touches process resolution, Chrome launching or logging.

## Work method (from the project owner)

- **Iterate in steps** and keep each step small. Roadmap: 1 MVP ✅, 2 parent chain + `ignoredParents` + `urlContains` ✅, 3 `--register`/`--unregister`/`--list-profiles`/`--test` ✅, 4 publish variants + startup benchmark + final README ✅. New work: propose it as a small step first.
- **Do not rewrite existing code between steps.** Extend it. Keep diffs focused.
- After each step, show what changed and how to test it, then wait before starting the next step.
- When a step lands, update the progress table in `README.md`, and drop the `skip` from any `simulation/scenarios/*.json` case that it unlocks.

## Hard constraints

- **Stack:** .NET 8, C# 12 (`LangVersion` 12), `net8.0-windows`, `OutputType=WinExe` (no console window). Common settings live in `Directory.Build.props`.
- **No heavy dependencies** in `src/`: no NuGet packages and no WMI (`System.Management`). Use P/Invoke with `[LibraryImport]` (source-generated) in `NativeMethods.cs`.
- **JSON:** System.Text.Json **source-generated only** (`ConfigJsonContext`). Reflection serialization is disabled (`JsonSerializerIsReflectionEnabledByDefault=false`). Every new serialized type must be added to the context.
- **Parent PID:** `NtQueryInformationProcess`, with `CreateToolhelp32Snapshot` as fallback. Image path: `QueryFullProcessImageName` with `PROCESS_QUERY_LIMITED_INFORMATION`.
- Production types are `internal`. Tests reach them through `InternalsVisibleTo`.
- **Shipped as Native AOT** (`build\publish.ps1`, default variant `aot`). `IsAotCompatible` is on: the build must stay at **0 trim/AOT warnings**. No reflection, no `Type.GetType`, no `dynamic`, no reflection-based JSON. After touching startup-sensitive code, re-run `build\benchmark.ps1` and update `docs\benchmark.md` and the README table if the numbers move.

## Security / behavior invariants (do not break)

1. **Never lose a click:** on any error or a non-`http(s)` URL, still start Chrome (without a profile). `Program.Main` must not throw.
2. **Never `ShellExecute` the URL:** the router *is* the default browser, so it would loop.
3. **Chrome arguments:** the URL always goes last, after `--single-argument`, so a URL can never inject Chrome flags. Use `ProcessStartInfo.ArgumentList`, never string concatenation.
4. **Logs:** never log query strings, fragments or userinfo (OAuth codes and tokens). Pass URLs through `Logger.SanitizeUrl`. One line per call; logging must never throw.
5. **Registration:** HKCU only, no admin. Never write or bypass `UserChoice` (protected by a hash): open `ms-settings:defaultapps` and let the user choose.
6. **Rules:** the first match in file order wins. Process matching is case-insensitive, by name (with or without `.exe`) or by full path.
7. **Caller:** the first process of the parent chain (nearest first, `ParentProcessResolver.DefaultMaxDepth` = 4 levels) that is not in `ignoredParents`. `process` rules match the caller only, not farther ancestors. `urlContains` is a case-insensitive substring of the full URL. `process` + `urlContains` in one rule = AND. A rule with neither condition is skipped.
8. **Commands:** only exact names (`--register`, `--unregister`, `--list-profiles`, `--test`, `--config`, `--help`/`-h`/`/?`) are commands (`Commands.Identify`). Anything else is routed as a URL. Command output goes through `ConsoleOutput` (redirected handle, then parent console via `AttachConsole`, then `MessageBox`), never `Console.WriteLine`: the exe has no console. `--test` never starts Chrome and never writes `router.log`. Registry tests write only under `HKCU\Software\BrowserRouterTests\<guid>`. `--config` opens `config.json` through the shell's default verb for `.json` (never a hard-coded editor such as notepad), falls back to `openas`, and never overwrites an existing file. Tests must not run `--config` itself (it would open an editor).

## Layout

```
src/BrowserRouter/            router.exe
tests/BrowserRouter.Tests/    xUnit (RuleEngine, Logger, Config, ChromeLauncher, Commands, Registration, ChromeProfiles, Win32 parent resolution)
  TestData/                   sample Chrome "Local State" (copied to the test output)
build/                        publish.ps1 (variants single | single-r2r | single-r2r-trim | aot), benchmark.ps1
docs/benchmark.md             generated by benchmark.ps1
simulation/
  templates/*.wsb.template    Windows Sandbox configs with {{SIM_ROOT}} / {{RESULTS_DIR}} placeholders
  New-Sandbox.ps1, build.ps1  host-side scripts
  scripts/*.ps1               run INSIDE the sandbox
  scenarios/*.json            router config + test cases (caller, mode, url, expectProfile, forbidInLog, skip)
  tools/SimHelper/            fake caller (renamed Postman.exe…) and fake chrome.exe
```

Generated and ignored: `publish/`, `simulation/out`, `simulation/generated`, `simulation/results`, `simulation/installers/*`.

## Conventions

- Identifiers in English. Comments and user-facing docs in French (match the existing files).
- `simulation/scripts/*.ps1` run under **Windows PowerShell 5.1** in the sandbox: **ASCII only** (5.1 reads BOM-less files as ANSI), and no PowerShell 7 syntax (`??`, ternary, `&&`). `Start-Process -ArgumentList` does not quote arguments in 5.1, so quote them yourself.
- `.wsb` files need absolute paths. Edit the templates, never `generated/`.
- Tests: add or extend xUnit tests with every behavior change. Win32 integration tests run on the real test process, so keep them fast and self-cleaning.
- Do not commit build outputs or anything under the ignored simulation folders.
