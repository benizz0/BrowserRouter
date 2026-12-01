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

$data = Get-Content $ScenarioFile -Raw -Encoding UTF8 | ConvertFrom-Json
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

    $caller = Join-Path $callersDir $case.caller
    switch ($case.mode) {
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
            # Firefox: [-P <profile>] then -private-window <url> or -osint -url <url>; the URL is always last.
            $p = [Array]::IndexOf($browserArgs, '-P')
            if ($p -ge 0) { $actualProfile = $browserArgs[$p + 1] }
            $hasIncognito = [Array]::IndexOf($browserArgs, '-private-window') -ge 0
            $urlFlag = if ($hasIncognito) { '-private-window' } else { '-url' }
            $u = [Array]::IndexOf($browserArgs, $urlFlag)
            if (-not $hasIncognito -and [Array]::IndexOf($browserArgs, '-osint') -lt 0) { $errors.Add('-osint missing') }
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

$summary = "{0} passed, {1} failed, {2} skipped" -f $passed, $failed, $skipped
$report = @("BrowserRouter simulation - $(Split-Path $ScenarioFile -Leaf) - $(Get-Date -Format s)", '') + $lines + @('', $summary)
Set-Content -Path (Join-Path $ResultsDir 'report.txt') -Value $report -Encoding UTF8
$report | ForEach-Object { Write-Host $_ }
if ($failed -gt 0) { exit 1 }
