<#
  Runs the cases of a scenario file against browserrouter.exe + fake browsers and writes report.txt.
  Windows PowerShell 5.1 compatible, ASCII-only. Normally called by setup.ps1 inside the sandbox.

  For each case:
    caller (renamed SimHelper) -> browserrouter <url> -> fake chrome.exe / msedge.exe / firefox.exe
    (SimHelper copies that append their args to FAKECHROME_LOG)
  Checks:
    - the expected browser exe was started (expectBrowser, default chrome.exe)
    - profile: --profile-directory=<p> (Chrome/Edge) or -P <p> (Firefox), none when expectProfile is null
    - private window only when expectIncognito: --incognito / --inprivate / -private-window
    - the URL is passed last and unchanged (after --single-argument, -url or -private-window)
    - privacy: nothing but config.json is written to %APPDATA%\BrowserRouter (no log, no history)

  Context menu cases (the real classic menu of a file, built by the shell through IContextMenu, see ShellMenu.cs):
    - menutree    : BrowserRouter listed once for "target", expectItems present, expectMissing absent
    - contextmenu : clicks "menu" on "target" (--set-app writes config.json), then routes like "exec"
    - removemenu  : --remove-context-menu, then no BrowserRouter key nor menu item left
#>
param(
    [Parameter(Mandatory)][string]$ScenarioFile,
    [Parameter(Mandatory)][string]$ResultsDir,
    [string]$LocalRoot = 'C:\SimLocal'
)

$ErrorActionPreference = 'Stop'

$router = Join-Path $LocalRoot 'router\browserrouter.exe'
$callersDir = Join-Path $LocalRoot 'callers'
$fakeLog = Join-Path $ResultsDir 'fakechrome.jsonl'
$dataDir = Join-Path $env:APPDATA 'BrowserRouter'
$env:FAKECHROME_LOG = $fakeLog   # inherited: caller -> router -> fake chrome

function Get-LineCount([string]$Path) {
    if (Test-Path $Path) { return @(Get-Content $Path -Encoding UTF8).Count }
    return 0
}

# Privacy guard: the router must not leave any trace of URLs or callers on disk.
function Get-UnexpectedFiles {
    if (-not (Test-Path $dataDir)) { return @() }
    return @(Get-ChildItem $dataDir -File -Recurse | Where-Object { $_.Name -ne 'config.json' } | ForEach-Object { $_.Name })
}

function Quote([string]$Value) { return '"' + $Value + '"' }

function Get-ConfigText {
    try { return [IO.File]::ReadAllText($configPath) } catch { return $null }
}

$data = Get-Content $ScenarioFile -Raw -Encoding UTF8 | ConvertFrom-Json
$configPath = Join-Path $dataDir 'config.json'

# Context menu: created once, before the cases; menu trees saved for the report.
$menuCases = @($data.cases | Where-Object { @('menutree', 'contextmenu', 'removemenu') -contains $_.mode -and -not $_.skip })
if ($menuCases.Count -gt 0) {
    Add-Type -Path (Join-Path $PSScriptRoot 'ShellMenu.cs')
    & $router --add-context-menu | Out-File -FilePath (Join-Path $ResultsDir 'context-menu.txt') -Encoding UTF8
    $tree = foreach ($target in @($menuCases | ForEach-Object { $_.target } | Select-Object -Unique)) {
        "== $target"
        try { [ShellMenu]::Dump((Join-Path $callersDir $target)) } catch { "ERROR: $($_.Exception.Message)" }
    }
    Set-Content -Path (Join-Path $ResultsDir 'context-menu-tree.txt') -Value $tree -Encoding UTF8
}
$lines = New-Object System.Collections.Generic.List[string]
$passed = 0; $failed = 0; $skipped = 0

foreach ($case in $data.cases) {
    if ($case.skip) {
        $lines.Add(("SKIP  {0}  ({1})" -f $case.name, $case.skip))
        $skipped++
        continue
    }

    $errors = New-Object System.Collections.Generic.List[string]

    # dryrun: browserrouter --test <url> through a pipe. Checks the printed profile and that Chrome is NOT started.
    if ($case.mode -eq 'dryrun') {
        $before = Get-LineCount $fakeLog
        $output = & $router --test $case.url | Out-String
        $expected = if ($case.expectProfile) { $case.expectProfile } else { '(aucun)' }
        if ($output -notmatch ('Profil\s+:\s+' + [regex]::Escape($expected) + '\s*(\r?\n|$)')) {
            $errors.Add(("--test output does not show profile '{0}'" -f $expected))
        }
        Start-Sleep -Milliseconds 500
        if ((Get-LineCount $fakeLog) -ne $before) { $errors.Add('--test started chrome') }
        $unexpected = Get-UnexpectedFiles
        if ($unexpected.Count -gt 0) { $errors.Add(("files written in {0}: {1}" -f $dataDir, ($unexpected -join ', '))) }
        if ($errors.Count -eq 0) { $lines.Add(("PASS  {0}  profile={1}" -f $case.name, $expected)); $passed++ }
        else { $lines.Add(("FAIL  {0}  {1}" -f $case.name, ($errors -join '; '))); $failed++ }
        continue
    }

    if ($case.mode -eq 'menutree' -or $case.mode -eq 'removemenu') {
        $target = Join-Path $callersDir $case.target
        try {
            if ($case.mode -eq 'removemenu') {
                & $router --remove-context-menu | Out-Null
                foreach ($key in 'HKCU:\Software\Classes\BrowserRouter.ContextMenu', 'HKCU:\Software\Classes\exefile\shell\BrowserRouter', 'HKCU:\Software\Classes\lnkfile\shell\BrowserRouter') {
                    if (Test-Path $key) { $errors.Add("still present: $key") }
                }
                if ([ShellMenu]::Count($target, 'BrowserRouter') -ne 0) { $errors.Add('BrowserRouter still in the menu') }
            }
            else {
                $count = [ShellMenu]::Count($target, 'BrowserRouter')
                if ($count -ne 1) { $errors.Add(("BrowserRouter listed {0} time(s), expected 1" -f $count)) }
                if ($case.expectItems) {
                    foreach ($path in @($case.expectItems)) {
                        if (-not [ShellMenu]::Has($target, [string[]]$path)) { $errors.Add('missing: ' + ($path -join ' > ')) }
                    }
                }
                if ($case.expectMissing) {
                    foreach ($path in @($case.expectMissing)) {
                        if ([ShellMenu]::Has($target, [string[]]$path)) { $errors.Add('unexpected: ' + ($path -join ' > ')) }
                    }
                }
            }
        }
        catch { $errors.Add(("shell menu: {0}" -f $_.Exception.Message)) }
        $unexpected = Get-UnexpectedFiles
        if ($unexpected.Count -gt 0) { $errors.Add(("files written in {0}: {1}" -f $dataDir, ($unexpected -join ', '))) }
        if ($errors.Count -eq 0) { $lines.Add(("PASS  {0}  {1}" -f $case.name, $case.target)); $passed++ }
        else { $lines.Add(("FAIL  {0}  {1}" -f $case.name, ($errors -join '; '))); $failed++ }
        continue
    }

    $routeMode = $case.mode
    if ($case.mode -eq 'contextmenu') {
        # Click in the real menu; the shell starts "browserrouter --set-app <file> ..." which rewrites config.json.
        $routeMode = 'exec'
        $configBefore = Get-ConfigText
        try {
            [ShellMenu]::Invoke((Join-Path $callersDir $case.target), [string[]]$case.menu)
            $deadline = (Get-Date).AddSeconds(10)
            while ((Get-Date) -lt $deadline) {
                $running = @(Get-Process browserrouter -ErrorAction SilentlyContinue).Count -gt 0
                if (-not $running -and (Get-ConfigText) -cne $configBefore) { break }
                Start-Sleep -Milliseconds 200
            }
            if ((Get-ConfigText) -ceq $configBefore) { $errors.Add('config.json not changed by the menu click') }
        }
        catch { $errors.Add(("shell menu: {0}" -f $_.Exception.Message)) }
    }

    $caller = Join-Path $callersDir $case.caller
    switch ($routeMode) {
        'exec'  { $argList = @('call', '--exec', $router, $case.url) }
        'cmd'   { $argList = @('call', '--cmd', $router, $case.url) }
        'shell' { $argList = @('call', '--shell', $case.url) }
        default { throw "Unknown mode '$($case.mode)' in case $($case.name)" }
    }

    $before = Get-LineCount $fakeLog
    # PS 5.1 joins ArgumentList without quoting: quote each argument ourselves.
    Start-Process -FilePath $caller -ArgumentList (($argList | ForEach-Object { Quote $_ }) -join ' ') -Wait

    # Fake chrome is started asynchronously by the router: wait for its line.
    $entry = $null
    $deadline = (Get-Date).AddSeconds(10)
    while ((Get-Date) -lt $deadline) {
        # @(...) around the whole if: a one-line file would otherwise become a string, and [-1] its last char.
        $all = @(if (Test-Path $fakeLog) { Get-Content $fakeLog -Encoding UTF8 })
        if ($all.Count -gt $before) { $entry = $all[-1] | ConvertFrom-Json; break }
        Start-Sleep -Milliseconds 200
    }

    $actualProfile = $null
    $actualExe = $null
    if (-not $entry) {
        $errors.Add('fake browser was not started')
    }
    else {
        $browserArgs = @($entry.args)
        $actualExe = Split-Path $entry.exe -Leaf
        $expectedExe = if ($case.expectBrowser) { $case.expectBrowser } else { 'chrome.exe' }
        if ($actualExe -ne $expectedExe) { $errors.Add(("browser: expected {0}, got {1}" -f $expectedExe, $actualExe)) }
        $wantIncognito = [bool]$case.expectIncognito

        if ($actualExe -eq 'firefox.exe') {
            # Firefox: [-P <profile>] -private-window <url>, -P <profile> -url <url>, or -osint -url <url>; the URL is
            # always last. The real Firefox exits (code 127) unless -osint is the first argument: never with -P.
            $p = [Array]::IndexOf($browserArgs, '-P')
            if ($p -ge 0) { $actualProfile = $browserArgs[$p + 1] }
            $hasIncognito = [Array]::IndexOf($browserArgs, '-private-window') -ge 0
            $urlFlag = if ($hasIncognito) { '-private-window' } else { '-url' }
            $u = [Array]::IndexOf($browserArgs, $urlFlag)
            $osint = [Array]::IndexOf($browserArgs, '-osint')
            if (-not $hasIncognito -and $p -lt 0) {
                if ($osint -ne 0) { $errors.Add('-osint must be the first argument') }
            }
            elseif ($osint -ge 0) { $errors.Add('unexpected -osint') }
            if ($u -lt 0 -or $u -ne $browserArgs.Count - 2) { $errors.Add("$urlFlag must be the second to last argument") }
            elseif ($browserArgs[$u + 1] -cne $case.url) { $errors.Add(("url changed: '{0}'" -f $browserArgs[$u + 1])) }
        }
        else {
            # Chrome / Edge: [--profile-directory=<p>] [--incognito | --inprivate] --single-argument <url>.
            $profileArg = $browserArgs | Where-Object { $_ -like '--profile-directory=*' } | Select-Object -First 1
            if ($profileArg) { $actualProfile = $profileArg.Substring('--profile-directory='.Length) }
            $privateFlag = if ($actualExe -eq 'msedge.exe') { '--inprivate' } else { '--incognito' }
            $hasIncognito = [Array]::IndexOf($browserArgs, $privateFlag) -ge 0
            $index = [Array]::IndexOf($browserArgs, '--single-argument')
            if ($index -lt 0 -or $index -ne $browserArgs.Count - 2) {
                $errors.Add('--single-argument must be the second to last argument')
            }
            elseif ($browserArgs[$index + 1] -cne $case.url) {
                $errors.Add(("url changed: '{0}'" -f $browserArgs[$index + 1]))
            }
        }

        if ($actualProfile -ne $case.expectProfile) {
            $errors.Add(("profile: expected '{0}', got '{1}'" -f $case.expectProfile, $actualProfile))
        }
        if ($hasIncognito -ne $wantIncognito) {
            $errors.Add(("private window: expected {0}, got {1}" -f $wantIncognito, $hasIncognito))
        }
    }

    $unexpected = Get-UnexpectedFiles
    if ($unexpected.Count -gt 0) { $errors.Add(("files written in {0}: {1}" -f $dataDir, ($unexpected -join ', '))) }

    if ($errors.Count -eq 0) {
        $suffix = if ($case.expectIncognito) { ' private' } else { '' }
        $lines.Add(("PASS  {0}  {1} profile={2}{3}" -f $case.name, $actualExe, $actualProfile, $suffix))
        $passed++
    }
    else {
        $lines.Add(("FAIL  {0}  {1}" -f $case.name, ($errors -join '; ')))
        $failed++
    }
}

if (Test-Path $configPath) { Copy-Item $configPath (Join-Path $ResultsDir 'config-after.json') }

$summary = "{0} passed, {1} failed, {2} skipped" -f $passed, $failed, $skipped
$report = @("BrowserRouter simulation - $(Split-Path $ScenarioFile -Leaf) - $(Get-Date -Format s)", '') + $lines + @('', $summary)
Set-Content -Path (Join-Path $ResultsDir 'report.txt') -Value $report -Encoding UTF8
$report | ForEach-Object { Write-Host $_ }
if ($failed -gt 0) { exit 1 }
