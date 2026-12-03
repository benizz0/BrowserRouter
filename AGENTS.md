# AGENTS.md

Guide for coding agents working on this repository. User-facing docs: [README.md](README.md) (French).

## What this is

`browserrouter.exe` (command `browserrouter`, `AssemblyName` = `browserrouter`): a Windows `http`/`https` handler registered as the default browser. It finds the calling process (parent), picks a target (browser, profile, private window) from rules in `%APPDATA%\BrowserRouter\config.json`, and starts that browser (Chrome, Edge, Brave, Firefox, or any declared Chromium derivative). It runs on **every link click**, so startup time and robustness come first.

## Commands

```powershell
dotnet build BrowserRouter.sln
dotnet test BrowserRouter.sln
build\publish.ps1                                   # Native AOT -> publish\aot\browserrouter.exe (needs VS C++ build tools)
build\publish.ps1 -Variant single,single-r2r,single-r2r-trim,aot
build\benchmark.ps1 -Iterations 40 -OutFile docs\benchmark.md   # startup benchmark (PowerShell 7)
build\install.ps1 -AllUsers [-Uninstall]            # machine install (UAC): Program Files + machine PATH + --register --machine
build\install.ps1 [-Uninstall]                      # per-user install: %LOCALAPPDATA%\Programs\BrowserRouter + user PATH + --register
simulation\build.ps1                                # publish router (aot) + SimHelper to simulation\out
simulation\New-Sandbox.ps1 -Template Basic -Launch  # end-to-end run in Windows Sandbox
simulation\New-Sandbox.ps1 -Template Modern -Build -Launch  # modern context menu: unsigned package + DLL, check mark, --set-app
build/install.sh [--all-users] [--uninstall] [--binary <file>] [--yes|--no-default]   # Linux install (bash): ~/.local/bin or /usr/local/bin + --register
simulation/linux/e2e.sh [--skip-build] [--all-users]  # Linux end-to-end run (bash, throwaway HOME): install.sh, xdg-open / gio, uninstall
```

CI (`.github/workflows/ci.yml`): on push to `main` and PRs to `main`, a matrix: `windows-latest` runs `dotnet build -c Release -warnaserror` then `dotnet test`; `ubuntu-latest` runs the same build and tests (Windows-only tests are skipped by `[WindowsFact]`). A separate `e2e-linux` job runs `simulation/linux/e2e.sh` on `ubuntu-latest`, per-user then `--all-users`. The CI is for tests only: no publish/release job (publishing stays local with `build\publish.ps1` / `build/install.sh`). Windows is the reference platform; Linux and macOS are being ported (issue "Support Linux et macOS", steps 6a-7c). Keep the CI green: a new warning fails the build, on both OSes.

Always run `dotnet test` before you finish. Run the `Basic` sandbox scenario when a change touches process resolution, Chrome launching or logging, and the `Modern` scenario when it touches `BrowserRouter.Shell` or `ModernContextMenu`. Run `simulation/linux/e2e.sh` (WSL, container or Linux VM) when a change touches Linux registration, `install.sh`, Linux process resolution or launching.

## Work method (from the project owner)

- **Iterate in steps** and keep each step small. Roadmap: 1 MVP ✅, 2 parent chain + `ignoredParents` + `urlContains` ✅, 3 `--register`/`--unregister`/`--list-profiles`/`--test` ✅, 4 publish variants + startup benchmark + final README ✅, 5a `--set-app` ✅, 5b `--add-context-menu` ✅, 5c modern Windows 11 context menu (`--add-modern-context-menu`, `BrowserRouter.Shell`) ✅ (check mark confirmed in the modern flyout, which shows no separators: `ECF_SEPARATORBEFORE` only shows in "Show more options"); Linux 6a platform abstraction ✅, 6b routing ✅, 6c `--register` (`.desktop`) + `install.sh` + end-to-end test ✅. New work: propose it as a small step first.
- **Do not rewrite existing code between steps.** Extend it. Keep diffs focused.
- After each step, show what changed and how to test it, then wait before starting the next step.
- When a feature lands, update the "Fonctionnalités" list and the relevant sections of `README.md`, and drop the `skip` from any `simulation/scenarios/*.json` case that it unlocks.
- The repository is **public** (MIT, `LICENSE`). Never commit personal data: no real names, e-mails, machine names, user paths (`C:\Users\<name>`), tokens or keys, in code, docs, test data or commit metadata. Commits use the GitHub noreply identity configured in the repo.

## Hard constraints

- **Stack:** .NET 8, C# 12 (`LangVersion` 12), `net8.0` for the router and the tests, `OutputType=WinExe` (no console window on Windows). `src/BrowserRouter.Shell` (a COM DLL, `NativeLib=Shared`, Native AOT, that references the router project for its menu model and config) stays `net8.0-windows` (with `EnableWindowsTargeting` so it builds on Linux); `simulation/tools/SimHelper` is `net8.0`, published for `win-x64` (sandbox) and `linux-x64` (`e2e.sh`). Common settings live in `Directory.Build.props`.
- **Platform code:** Windows-only code is marked `[SupportedOSPlatform("windows")]` (whole class: `NativeMethods`, `Registration`, `ContextMenu`, `ModernContextMenu`, `ShellLink`; members in `*.Windows.cs` partial files) and called only behind `OperatingSystem.IsWindows()`. The CA1416 analyzer flags any unguarded call, so `-warnaserror` catches it. Platform entry points, no interface or injection (startup matters): `PlatformPaths` (config folder, browser install locations, profile folders), `ParentProcessResolver.GetParent`, `ConsoleOutput.Show`, and in `Commands` the Windows-only commands (`Commands.IsWindowsOnly`: `--add-[modern-]context-menu`, `--remove-[modern-]context-menu`), which answer `Commands.NotSupported` elsewhere instead of throwing; `--register` / `--unregister` dispatch per OS (`RunRegistration`: registry on Windows, `DesktopEntry` on Linux, `NotSupported` elsewhere). Linux lives in `*.Linux.cs` parts (`/proc`, `PATH` / `/opt` / Flatpak, `$XDG_CONFIG_HOME`; path layout as pure functions over `PlatformPaths.LinuxEnvironment` so tests run on any OS); add macOS as `*.MacOS.cs` parts behind the same entry points; keep the core (`RuleEngine`, `Config`, `AppRuleEditor`, `Browsers.Plan` / `FallbackPlans`, argument building) OS-neutral.
- **No heavy dependencies** in `src/`: no NuGet packages and no WMI (`System.Management`). Use P/Invoke with `[LibraryImport]` (source-generated) in `NativeMethods.cs` (Windows); a POSIX libc call sits next to its single caller (`ConsoleOutput.write`).
- **JSON:** System.Text.Json **source-generated only** (`ConfigJsonContext`). Reflection serialization is disabled (`JsonSerializerIsReflectionEnabledByDefault=false`). Every new serialized type must be added to the context.
- **Parent PID:** `NtQueryInformationProcess`, with `CreateToolhelp32Snapshot` as fallback. Image path: `QueryFullProcessImageName` with `PROCESS_QUERY_LIMITED_INFORMATION`. Linux: 4th field of `/proc/<pid>/stat` read after the **last** `)` (`ParseStat`), image path from the `/proc/<pid>/exe` link, name from its base or `/proc/<pid>/comm`, plus `ProcessInfo.Command` (comm, when it differs: a shebang script such as `xdg-open` runs as `dash`) matched by `process` / `ignoredParents`; the chain stops at PID 1 on Linux (4 on Windows); a parent started after the child (recycled PID) is ignored, as on Windows.
- Production types are `internal`. Tests reach them through `InternalsVisibleTo`.
- **Shipped as Native AOT** (`build\publish.ps1`, default variant `aot`). `IsAotCompatible` is on: the build must stay at **0 trim/AOT warnings**. No reflection, no `Type.GetType`, no `dynamic`, no reflection-based JSON. After touching startup-sensitive code, re-run `build\benchmark.ps1` and update `docs\benchmark.md` and the README table if the numbers move.

## Security / behavior invariants (do not break)

1. **Never lose a click:** on any error, unknown browser or failed launch, still open the link: requested target → `default` browser without profile → Chrome without profile (`Browsers.Plan` / `Browsers.FallbackPlans`). Non-`http(s)` URLs go to the default browser without profile or private window. `Program.Main` must not throw.
2. **Never `ShellExecute` the URL:** the router *is* the default browser, so it would loop. Same on Linux: never `xdg-open <url>` (browsers are started directly, `UseShellExecute = false`); `--config` may `xdg-open` the config **file** only.
3. **Browser arguments** (built only in `Browsers.BuildStartInfo` / `ChromeLauncher.BuildStartInfo`):
   - Chrome type (Chrome, Brave, Vivaldi, Chromium): `--profile-directory=<p>` (optional), `--incognito` (optional), `--single-argument <url>`.
   - Edge: same with `--inprivate`.
   - Firefox: `-P <name>` (optional), then `-private-window <url>` or `-osint -url <url>`. Firefox has no `--single-argument`: only a validated `http(s)` URL (`RuleEngine.IsWebUrl`) is ever passed to it, never anything else.
   - Private window only when the matched rule (or `default`) has `"incognito": true`; never for non-http URLs. For Chrome/Edge the URL always goes last, after `--single-argument`, so a URL can never inject Chrome flags. Use `ProcessStartInfo.ArgumentList`, never string concatenation.
4. **Privacy — no logging:** the router writes nothing to disk per click (no log, no history, no telemetry, no network). The only file it creates is `config.json`. URLs and caller processes are personal data: do not add a log file, debug trace, crash dump or "last decision" cache, even sanitized or opt-in, without the owner's explicit request. Diagnostics go through `--test` (on demand, console only). The `Basic` sandbox scenario fails if any file other than `config.json` appears in `%APPDATA%\BrowserRouter`.
5. **Registration:** HKCU by default (no admin). HKLM only on explicit request: `--register --machine` / `--unregister --machine` (admin) and `install.ps1 -AllUsers` (one UAC prompt, `C:\Program Files\BrowserRouter`, machine `PATH`, then removes any per-user install to avoid a duplicate entry). Reason: Windows 11 24H2+ Settings > Default apps hides browsers registered only in HKCU, even though the shell lists them. `install.ps1` edits `Path` raw in the registry (keeps `REG_EXPAND_SZ` and unexpanded `%VARS%`) and adds/removes only its own directory. Register only `http`/`https` (no file associations). Never write or bypass `UserChoice` (protected by a hash): open `ms-settings:defaultapps` and let the user choose. Linux: `--register` writes only `browserrouter.desktop` (`DesktopEntry`: `$XDG_DATA_HOME/applications`, or `/usr/local/share/applications` with `--machine`, root), `MimeType` = `x-scheme-handler/http;x-scheme-handler/https;` only, no `DBusActivatable` (the router must stay a child of the caller), and **never changes the default browser**; `--unregister` deletes only that file. Only `install.sh` sets the default, after confirmation, with `xdg-mime default browserrouter.desktop x-scheme-handler/http x-scheme-handler/https` (never `xdg-settings set default-web-browser`, which also takes `text/html`); `install.sh --uninstall` removes only its own files and the `browserrouter.desktop` values from the user's `mimeapps.list`.
6. **Rules:** the first match in file order wins. Process matching is case-insensitive, by name (with or without `.exe`) or by full path (`/` and `\` equivalent; `RuleEngine.ImageName` splits on both, so a config gives the same rule on every OS).
7. **Caller:** the first process of the parent chain (nearest first, `ParentProcessResolver.DefaultMaxDepth` = 4 levels on Windows, `LinuxMaxDepth` = 6 on Linux; `GetChain(pid)` uses `PlatformMaxDepth`) that is not in `ignoredParents`. `process` rules match the caller only, not farther ancestors. `urlContains` is a case-insensitive substring of the full URL. `process` + `urlContains` in one rule = AND. A rule with neither condition is skipped.
8. **Commands:** only exact names (`--register`, `--unregister`, `--list-profiles`, `--test`, `--config`, `--set-app`, `--add-context-menu`, `--remove-context-menu`, `--add-modern-context-menu`, `--remove-modern-context-menu`, `--help`/`-h`/`/?`) are commands (`Commands.Identify`). Anything else is routed as a URL. Command output goes through `ConsoleOutput` (Windows: redirected handle, then parent console via `AttachConsole`, then `MessageBox`; elsewhere: `write(2)` on file descriptor 1, or 2 for an error, never a `FileStream`, whose `pwrite` leaves the shared offset behind and lets later shell output overwrite it), never `Console.WriteLine`: the Windows exe has no console, and `System.Console` would grow the AOT exe. `--test` never starts Chrome and writes nothing. Registry tests write only under `HKCU\Software\BrowserRouterTests\<guid>`. `--config` opens `config.json` through the shell's default verb for `.json` (never a hard-coded editor such as notepad), falls back to `openas`, and never overwrites an existing file. Tests must not run `--config` itself (it would open an editor). `--set-app` edits only the text of the managed rule in `config.json` (`AppRuleEditor`: comments and formatting kept, atomic write via a temp file + `File.Replace`), prints nothing on success, and never touches `process` + `urlContains` rules. Tests call `Commands.SetApp` with a temp config directory, never the real `%APPDATA%`. `--add-context-menu` writes a static cascading menu in HKCU only (`Software\Classes\{exefile,lnkfile}\shell\BrowserRouter` + `Software\Classes\BrowserRouter.ContextMenu`, numbered keys, no COM); each entry runs `--set-app "%1"` with arguments quoted by `ContextMenu.QuoteArgument`, and names containing `%` or control characters are skipped. `--remove-context-menu` and `--unregister` delete only those keys (plus `exefile\shell` / `exefile` if left empty). `--add-modern-context-menu` writes the modern menu list in `HKCU\Software\BrowserRouter\ContextMenu` only (never a file in `%APPDATA%\BrowserRouter`); `--remove-modern-context-menu` and `--unregister` delete it (plus `Software\BrowserRouter` if left empty).
10. **Modern context menu DLL (`BrowserRouter.Shell`, loaded in `explorer.exe`):** every `IExplorerCommand` method is `[PreserveSig]`, fast (registry + `config.json` only), never throws (HRESULT instead), writes nothing, no network. Only `Invoke` starts a process: `browserrouter --set-app` with `ArgumentList` (`ModernContextMenu.SetAppArguments`). Selected items are read as raw `IShellItemArray` pointers (no RCW). `DllCanUnloadNow` always returns `S_FALSE` (Native AOT cannot unload). The identity package (`AppxManifest.xml`) is unsigned (Windows 11 `OID.2.25.311729368913984317654407730594956997722=1` publisher) and registered only by `install.ps1 -AllUsers -ModernContextMenu` (admin), removed by `install.ps1 -AllUsers -Uninstall`. Keep `ModernContextMenu.ClassId` / `PackageName` / `ShellDllName` in sync with the manifest (a test checks it).
9. **Target resolution:** a rule's `browser`, `profile`, `incognito` and the whole `default` object are optional. Rule without `browser` → browser of `default` (then `chrome`). Rule without `profile` → no profile (never inherited from `default`: profile names differ per browser). `default` absent → legacy `defaultProfile` in Chrome. Legacy `chromePath` = path of the `chrome` browser. Built-in browsers (`chrome`, `edge`, `brave`, `firefox`) need no declaration; paths: declared `path` → `App Paths` registry → Program Files / LocalAppData.

## Layout

```
src/BrowserRouter/            browserrouter.exe; Windows-only parts in *.Windows.cs (PlatformPaths, ParentProcessResolver, ConsoleOutput)
src/BrowserRouter.Shell/      BrowserRouter.Shell.dll (COM, IExplorerCommand, Native AOT) + AppxManifest.xml (sparse package)
tests/BrowserRouter.Tests/    xUnit (RuleEngine, Config, ChromeLauncher, Commands, Registration, DesktopEntry, ContextMenu, ModernContextMenu, ChromeProfiles, Platform, Linux, Win32 parent resolution)
  TestPlatform.cs             [WindowsFact] / [WindowsTheory] (skipped off Windows), [LinuxFact], [NonWindowsFact], [UnsupportedOsFact]
  TestData/                   sample Chrome "Local State" (copied to the test output)
build/                        publish.ps1 (variants single | single-r2r | single-r2r-trim | aot; -ModernContextMenu), benchmark.ps1, install.ps1 (-ModernContextMenu), install.sh (Linux)
docs/benchmark.md             generated by benchmark.ps1
.github/workflows/ci.yml      GitHub Actions: build + tests on Windows and Linux, Linux end-to-end (push/PR on main)
simulation/
  templates/*.wsb.template    Windows Sandbox configs with {{SIM_ROOT}} / {{RESULTS_DIR}} placeholders
  New-Sandbox.ps1, build.ps1  host-side scripts
  scripts/*.ps1               run INSIDE the sandbox
  scenarios/*.json            router config + test cases (caller, mode, url, expectBrowser, expectProfile, expectIncognito, skip)
  tools/SimHelper/            fake caller (renamed Postman.exe…; Linux: Postman…) and fake chrome.exe / msedge.exe / firefox.exe (Linux: google-chrome…)
  linux/e2e.sh                Linux end-to-end run (bash), scenario scenarios/linux.json
```

Generated and ignored: `publish/`, `simulation/out`, `simulation/generated`, `simulation/results`, `simulation/installers/*`.

## Conventions

- Identifiers in English. Comments and user-facing docs in French (match the existing files).
- `simulation/scripts/*.ps1` run under **Windows PowerShell 5.1** in the sandbox: **ASCII only** (5.1 reads BOM-less files as ANSI), and no PowerShell 7 syntax (`??`, ternary, `&&`). `Start-Process -ArgumentList` does not quote arguments in 5.1, so quote them yourself.
- `.wsb` files need absolute paths. Edit the templates, never `generated/`.
- Tests: add or extend xUnit tests with every behavior change. Win32 integration tests run on the real test process, so keep them fast and self-cleaning. Tests of Windows-only code (registry, Win32, `.lnk`, Windows paths) use `[WindowsFact]` / `[WindowsTheory]` and `[SupportedOSPlatform("windows")]` on the class or method; the rest must run on any OS.
- Do not commit build outputs or anything under the ignored simulation folders.
