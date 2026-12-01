<#
  Runs the cases of a scenario file against browserrouter.exe + fake chrome.exe and writes report.txt.
  Windows PowerShell 5.1 compatible, ASCII-only. Normally called by setup.ps1 inside the sandbox.

  For each case:
    caller (renamed SimHelper) -> browserrouter <url> -> fake chrome.exe (appends its args to FAKECHROME_LOG)
  Checks:
    - fake chrome received --profile-directory=<expectProfile> (or none when expectProfile is null)
    - --incognito is passed only when expectIncognito is true
    - the URL is passed after --single-argument, unchanged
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
    if (-not $entry) {
        $errors.Add('fake chrome was not started')
    }
    else {
        $chromeArgs = @($entry.args)
        $profileArg = $chromeArgs | Where-Object { $_ -like '--profile-directory=*' } | Select-Object -First 1
        if ($profileArg) { $actualProfile = $profileArg.Substring('--profile-directory='.Length) }
        if ($actualProfile -ne $case.expectProfile) {
            $errors.Add(("profile: expected '{0}', got '{1}'" -f $case.expectProfile, $actualProfile))
        }

        $hasIncognito = [Array]::IndexOf($chromeArgs, '--incognito') -ge 0
        $wantIncognito = [bool]$case.expectIncognito
        if ($hasIncognito -ne $wantIncognito) {
            $errors.Add(("incognito: expected {0}, got {1}" -f $wantIncognito, $hasIncognito))
        }

        $index = [Array]::IndexOf($chromeArgs, '--single-argument')
        if ($index -lt 0 -or $index -ne $chromeArgs.Count - 2) {
            $errors.Add('--single-argument must be the second to last argument')
        }
        elseif ($chromeArgs[$index + 1] -cne $case.url) {
            $errors.Add(("url changed: '{0}'" -f $chromeArgs[$index + 1]))
        }
    }

    $unexpected = Get-UnexpectedFiles
    if ($unexpected.Count -gt 0) { $errors.Add(("files written in {0}: {1}" -f $dataDir, ($unexpected -join ', '))) }

    if ($errors.Count -eq 0) {
        $suffix = if ($case.expectIncognito) { ' incognito' } else { '' }
        $lines.Add(("PASS  {0}  profile={1}{2}" -f $case.name, $actualProfile, $suffix))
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
