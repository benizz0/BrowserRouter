<#
  Runs INSIDE Windows Sandbox (setup.ps1 -Scenario Modern), Windows PowerShell 5.1, as administrator.
  Keep this file ASCII-only: PS 5.1 reads BOM-less scripts as ANSI (non-ASCII labels come from the
  scenario JSON, read as UTF-8).

  Prototype of the Windows 11 modern context menu (step 5c):
    1. Copies browserrouter.exe, BrowserRouter.Shell.dll / .msix and browserrouter.png to
       C:\Program Files\BrowserRouter, like build\install.ps1 -AllUsers -ModernContextMenu.
    2. Registers the unsigned identity package: Add-AppxPackage -AllowUnsigned -ExternalLocation.
    3. browserrouter --add-modern-context-menu (list in HKCU).
    4. Cases: check mark and --set-app through the classic menu built by the shell (ShellMenu.cs),
       which also lists the packaged IExplorerCommand verbs.
    5. Opens Explorer on the callers folder: right-click an exe to see the modern menu.
  Results: report.txt, package.txt, modern-menu.txt, modern-menu-tree.txt, config-after.json.
#>
param(
    [Parameter(Mandatory)][string]$ScenarioFile,
    [Parameter(Mandatory)][string]$ResultsDir,
    [Parameter(Mandatory)][string]$LocalRoot
)

$ErrorActionPreference = 'Stop'
$data = Get-Content $ScenarioFile -Raw -Encoding UTF8 | ConvertFrom-Json
$callersDir = Join-Path $LocalRoot 'callers'
$installDir = Join-Path $env:ProgramFiles 'BrowserRouter'
$router = Join-Path $installDir 'browserrouter.exe'
$configPath = Join-Path $env:APPDATA 'BrowserRouter\config.json'
$lines = New-Object System.Collections.Generic.List[string]
$failed = 0

function Add-Result([string]$Name, [bool]$Ok, [string]$Detail) {
    $status = if ($Ok) { 'PASS' } else { 'FAIL' }
    if (-not $Ok) { $script:failed++ }
    $script:lines.Add(('{0}  {1,-28} {2}' -f $status, $Name, $Detail))
    $color = if ($Ok) { 'Green' } else { 'Red' }
    Write-Host ('  {0} {1} {2}' -f $status, $Name, $Detail) -ForegroundColor $color
}

# Rule managed by --set-app for this exe name: "process" equal to it, no "urlContains".
function Get-AppRule([string]$ExeName) {
    $config = Get-Content $configPath -Raw -Encoding UTF8 | ConvertFrom-Json
    return @($config.rules | Where-Object { $_.process -eq $ExeName -and -not $_.urlContains }) | Select-Object -First 1
}

# Entries of the BrowserRouter submenu with a check mark.
function Get-CheckedLabels([string]$Target, [string[]]$Labels) {
    return @($Labels | Where-Object { [ShellMenu]::IsChecked($Target, [string[]]@('BrowserRouter', $_)) })
}

# 1. Files
New-Item -ItemType Directory -Force -Path $installDir | Out-Null
foreach ($name in 'browserrouter.exe', 'BrowserRouter.Shell.dll', 'BrowserRouter.Shell.msix', 'browserrouter.png') {
    Copy-Item (Join-Path $LocalRoot "router\$name") $installDir -Force
}

# 2. Unsigned identity package (admin)
try {
    Add-AppxPackage -Path (Join-Path $installDir 'BrowserRouter.Shell.msix') -ExternalLocation $installDir -AllowUnsigned
    $package = Get-AppxPackage -Name 'BrowserRouter.ContextMenu'
    $package | Format-List | Out-File -FilePath (Join-Path $ResultsDir 'package.txt') -Encoding UTF8
    Add-Result 'package-unsigned-external' ($null -ne $package) ("{0}" -f $package.PackageFullName)
}
catch {
    Add-Result 'package-unsigned-external' $false "$_"
}

# 3. Menu list
& $router --add-modern-context-menu | Out-File -FilePath (Join-Path $ResultsDir 'modern-menu.txt') -Encoding UTF8
$listKey = 'HKCU:\Software\BrowserRouter\ContextMenu'
$labels = @(Get-ChildItem $listKey -ErrorAction SilentlyContinue | ForEach-Object { (Get-ItemProperty $_.PSPath).Label })
Add-Result 'list-written' ($labels.Count -gt 0) ("{0} entries" -f $labels.Count)

# 4. Menu built by the shell
Add-Type -Path (Join-Path $PSScriptRoot 'ShellMenu.cs')
$tree = foreach ($target in @($data.callers) + @($data.shortcuts | ForEach-Object { $_.name })) {
    "== $target"
    try { [ShellMenu]::Dump((Join-Path $callersDir $target)) } catch { "ERROR: $($_.Exception.Message)" }
}
Set-Content -Path (Join-Path $ResultsDir 'modern-menu-tree.txt') -Value $tree -Encoding UTF8

foreach ($case in $data.cases) {
    $target = Join-Path $callersDir $case.target
    try {
        if ($case.invoke) {
            $before = (Get-Item $configPath).LastWriteTimeUtc
            [ShellMenu]::Invoke($target, [string[]]@('BrowserRouter', $case.invoke))
            # The DLL starts "browserrouter --set-app" and returns: wait for config.json to change.
            $deadline = (Get-Date).AddSeconds(15)
            while ((Get-Item $configPath).LastWriteTimeUtc -eq $before -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 200 }
            Start-Sleep -Milliseconds 300
            $rule = Get-AppRule ([IO.Path]::GetFileName($target))
            if ($case.expectNoRule) {
                Add-Result "$($case.name)/rule" ($null -eq $rule) 'no rule left'
            }
            else {
                $incognito = [bool]$rule.incognito
                $ok = $rule -and $rule.browser -eq $case.expectRule.browser -and $rule.profile -eq $case.expectRule.profile -and $incognito -eq [bool]$case.expectRule.incognito
                Add-Result "$($case.name)/rule" ([bool]$ok) ("browser={0} profile={1} incognito={2}" -f $rule.browser, $rule.profile, $incognito)
            }
        }
        $checked = @(Get-CheckedLabels $target $labels)
        $ok = $checked.Count -eq 1 -and $checked[0] -eq $case.expectChecked
        Add-Result $case.name $ok ("checked: {0}" -f ($checked -join ' | '))
    }
    catch {
        Add-Result $case.name $false "$($_.Exception.Message)"
    }
}

Copy-Item $configPath (Join-Path $ResultsDir 'config-after.json') -ErrorAction SilentlyContinue
$lines.Insert(0, ("Modern context menu: {0} failed, {1} lines" -f $failed, $lines.Count))
$lines.Add('')
$lines.Add('Visual check: Explorer is open on ' + $callersDir + ', right-click Postman.exe (modern menu, first level).')
Set-Content -Path (Join-Path $ResultsDir 'report.txt') -Value $lines -Encoding UTF8

# 5. Visual check of the modern flyout
Start-Process explorer.exe $callersDir
