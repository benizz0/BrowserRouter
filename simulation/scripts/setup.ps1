<#
  Runs INSIDE Windows Sandbox (LogonCommand), Windows PowerShell 5.1.
  Keep this file ASCII-only: PS 5.1 reads BOM-less scripts as ANSI.

  1. Copies router + SimHelper from the read-only mapped folder to C:\SimLocal.
  2. Creates the fake callers (Postman.exe, code.exe, ...) and the fake chrome.exe.
  3. Writes %APPDATA%\BrowserRouter\config.json from scenarios\<scenario>.json,
     plus fake Chrome / Firefox profiles and .lnk shortcuts when the scenario has some.
  4. Basic  : runs the automated cases, shows report.txt.
     Modern : installs the Windows 11 modern context menu (unsigned identity package),
              runs its cases (modern-menu.ps1), shows report.txt, opens Explorer.
     Chrome : installs real Chrome, registers the router, installs the client apps of the
              scenario ("apps": VS Code, Claws Mail, Logseq... downloaded from the internet),
              then shows sample commands.

  The .wsb LogonCommand window is hidden: it only starts this script in a new, visible
  PowerShell window (-NoExit), so progress is shown live and the window stays open at the end.
#>
param(
    [ValidateSet('Basic', 'Chrome', 'Modern')]
    [string]$Scenario = 'Basic'
)

$ErrorActionPreference = 'Stop'
# Off by default: Invoke-WebRequest progress is very slow in PS 5.1. Get-Download shows its own.
$ProgressPreference = 'SilentlyContinue'

$Sim = 'C:\Sim'
$Local = 'C:\SimLocal'
$Stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$ResultsDir = Join-Path 'C:\Results' "$Stamp-$Scenario"
$ScenarioFile = Join-Path $Sim ("scenarios\{0}.json" -f $Scenario.ToLowerInvariant())
$Started = Get-Date
$Host.UI.RawUI.WindowTitle = "BrowserRouter sandbox - $Scenario"

# Progress line: elapsed time + step title.
function Write-Step([string]$Title) {
    $elapsed = (Get-Date) - $Started
    Write-Host ''
    Write-Host ('[{0:mm\:ss}] == {1} ==' -f $elapsed, $Title) -ForegroundColor Cyan
}

# Downloads with a live progress bar (HttpWebRequest follows redirects).
function Get-Download([string]$Url, [string]$OutFile, [string]$Label) {
    $ProgressPreference = 'Continue'
    [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
    Write-Host "  $Label : downloading $Url"
    $request = [Net.HttpWebRequest]::Create($Url)
    $request.UserAgent = 'BrowserRouter-Simulation'
    $response = $request.GetResponse()
    $total = $response.ContentLength
    $in = $response.GetResponseStream()
    $out = [IO.File]::Create($OutFile)
    try {
        $buffer = New-Object byte[] 262144
        $done = 0L
        $tick = [Diagnostics.Stopwatch]::StartNew()
        while (($read = $in.Read($buffer, 0, $buffer.Length)) -gt 0) {
            $out.Write($buffer, 0, $read)
            $done += $read
            if ($tick.ElapsedMilliseconds -ge 500) {
                $tick.Restart()
                $status = '{0:N1} MB' -f ($done / 1MB)
                if ($total -gt 0) {
                    $status = '{0:N1} / {1:N1} MB' -f ($done / 1MB), ($total / 1MB)
                    Write-Progress -Activity "Downloading $Label" -Status $status -PercentComplete ([int](100 * $done / $total))
                }
                else {
                    Write-Progress -Activity "Downloading $Label" -Status $status
                }
            }
        }
    }
    finally {
        $out.Dispose(); $in.Dispose(); $response.Close()
        Write-Progress -Activity "Downloading $Label" -Completed
    }
    Write-Host ('  {0} : {1:N1} MB downloaded' -f $Label, ($done / 1MB))
}

function Install-Chrome {
    $exe = Join-Path $env:ProgramFiles 'Google\Chrome\Application\chrome.exe'
    if (Test-Path $exe) { return $exe }

    $msi = Get-ChildItem (Join-Path $Sim 'installers') -Filter '*.msi' -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($msi) {
        $msiPath = $msi.FullName
        Write-Host "Chrome: local installer $msiPath"
    }
    else {
        $msiPath = Join-Path $env:TEMP 'chrome.msi'
        $url = 'https://dl.google.com/dl/chrome/install/googlechromestandaloneenterprise64.msi'
        Get-Download $url $msiPath 'Chrome'
    }

    Write-Host '  Chrome: installing (msiexec /qn)...'
    $p = Start-Process msiexec.exe -ArgumentList "/i `"$msiPath`" /qn /norestart" -Wait -PassThru
    if (-not (Test-Path $exe)) { throw "Chrome install failed (msiexec exit code $($p.ExitCode))" }
    return $exe
}

# Sort key for "name-1.2.3.exe": highest version first when a page lists several.
function Get-VersionKey([string]$Text) {
    if ($Text -match '(\d+(?:\.\d+)+)') {
        return [version](($Matches[1].Split('.') | Select-Object -First 4) -join '.')
    }
    return [version]'0.0'
}

# Download URL of a scenario app: "url" as is, latest GitHub release asset ("github" + "pattern"),
# or highest version link of a download page ("page" + "pattern").
function Resolve-AppUrl([object]$App) {
    if ($App.url) { return $App.url }
    if ($App.github) {
        $release = Invoke-RestMethod -UseBasicParsing -Uri "https://api.github.com/repos/$($App.github)/releases/latest" -Headers @{ 'User-Agent' = 'BrowserRouter-Simulation' }
        $asset = $release.assets | Where-Object { $_.name -match $App.pattern } | Select-Object -First 1
        if (-not $asset) { throw "no asset matching '$($App.pattern)' in $($App.github) $($release.tag_name)" }
        return $asset.browser_download_url
    }
    if ($App.page) {
        $links = (Invoke-WebRequest -UseBasicParsing -Uri $App.page).Links | ForEach-Object { $_.href } | Where-Object { $_ -match $App.pattern }
        $href = $links | Sort-Object { Get-VersionKey $_ } -Descending | Select-Object -First 1
        if (-not $href) { throw "no link matching '$($App.pattern)' on $($App.page)" }
        return ([Uri]::new([Uri]$App.page, $href)).AbsoluteUri
    }
    throw 'app needs "url", "github" or "page"'
}

# Installed exe: searched by file name where installers put apps (machine and per-user).
function Find-AppExe([string]$ExeName) {
    $roots = @($env:ProgramFiles, ${env:ProgramFiles(x86)}, (Join-Path $env:LOCALAPPDATA 'Programs')) | Where-Object { $_ -and (Test-Path $_) }
    foreach ($root in $roots) {
        $hit = Get-ChildItem -Path $root -Filter $ExeName -File -Recurse -ErrorAction SilentlyContinue | Select-Object -First 1
        if ($hit) { return $hit.FullName }
    }
    return $null
}

function Install-App([object]$App) {
    $exe = Find-AppExe $App.exe
    if ($exe) { Write-Host "  already installed: $exe"; return $exe }

    # Optional local copy in simulation\installers (git-ignored) to skip the download.
    $installer = $null
    if ($App.pattern) {
        $installer = Get-ChildItem (Join-Path $Sim 'installers') -File -ErrorAction SilentlyContinue |
            Where-Object { $_.Name -match $App.pattern -and $_.Extension -ne '.asc' } | Select-Object -First 1 | ForEach-Object { $_.FullName }
    }
    if ($installer) {
        Write-Host "  local installer: $installer"
    }
    else {
        $url = Resolve-AppUrl $App
        $dir = Join-Path $env:TEMP 'apps'
        New-Item -ItemType Directory -Force -Path $dir | Out-Null
        $extension = if ($url -match '\.msi($|\?)') { '.msi' } else { '.exe' }
        $installer = Join-Path $dir (($App.name -replace '[^A-Za-z0-9]', '') + "-setup$extension")
        Get-Download $url $installer $App.name
    }

    Write-Host "  installing ($($App.args))..."
    if ($installer -like '*.msi') {
        $p = Start-Process msiexec.exe -ArgumentList "/i `"$installer`" /qn /norestart" -Wait -PassThru
    }
    elseif ($App.args) {
        $p = Start-Process $installer -ArgumentList $App.args -Wait -PassThru
    }
    else {
        $p = Start-Process $installer -Wait -PassThru
    }

    # Some installers hand over to a child process: wait for the exe to appear.
    $deadline = (Get-Date).AddSeconds(120)
    while (-not ($exe = Find-AppExe $App.exe) -and (Get-Date) -lt $deadline) { Start-Sleep -Seconds 2 }
    if (-not $exe) { throw "$($App.exe) not found after install (exit code $($p.ExitCode))" }
    return $exe
}

# Scenario "apps": one failure does not stop the others nor the setup.
function Install-Apps([object[]]$Apps) {
    $results = New-Object System.Collections.Generic.List[object]
    $i = 0
    foreach ($app in $Apps) {
        $i++
        Write-Host ''
        Write-Host ("  [{0}/{1}] {2}" -f $i, $Apps.Count, $app.name) -ForegroundColor Yellow
        try {
            $exe = Install-App $app
            Write-Host "  OK: $exe" -ForegroundColor Green
            $results.Add([pscustomobject]@{ Name = $app.name; Status = 'OK'; Exe = $exe })
        }
        catch {
            Write-Host "  FAILED: $_" -ForegroundColor Red
            $results.Add([pscustomobject]@{ Name = $app.name; Status = 'FAILED'; Exe = "$_" })
        }
    }
    $results | Format-Table -AutoSize | Out-String -Width 200 | Set-Content -Path (Join-Path $ResultsDir 'apps.txt') -Encoding UTF8
    return $results
}

function Write-RouterConfig([object]$ConfigTemplate, [string]$ChromePath) {
    # Every property of the scenario "config" block is copied as is; chromePath is injected.
    $config = [ordered]@{ chromePath = $ChromePath }
    foreach ($property in $ConfigTemplate.PSObject.Properties) {
        if ($property.Name -ne 'chromePath') { $config[$property.Name] = $property.Value }
    }
    $dir = Join-Path $env:APPDATA 'BrowserRouter'
    New-Item -ItemType Directory -Force -Path $dir | Out-Null
    $path = Join-Path $dir 'config.json'
    $config | ConvertTo-Json -Depth 6 | Set-Content -Path $path -Encoding UTF8
    Copy-Item $path (Join-Path $ResultsDir 'config.json')
    Write-Host "Config written: $path"
}

# Fake browser profiles, read by --list-profiles and --add-context-menu (scenario "chromeProfiles" / "firefoxProfiles").
function Write-FakeProfiles([object]$Data) {
    if ($Data.chromeProfiles) {
        $cache = [ordered]@{}
        foreach ($p in $Data.chromeProfiles) { $cache[$p.directory] = @{ name = $p.name } }
        $dir = Join-Path $env:LOCALAPPDATA 'Google\Chrome\User Data'
        New-Item -ItemType Directory -Force -Path $dir | Out-Null
        @{ profile = @{ info_cache = $cache } } | ConvertTo-Json -Depth 6 | Set-Content -Path (Join-Path $dir 'Local State') -Encoding UTF8
    }
    if ($Data.firefoxProfiles) {
        $ini = New-Object System.Collections.Generic.List[string]
        $i = 0
        foreach ($p in $Data.firefoxProfiles) {
            $ini.Add("[Profile$i]"); $ini.Add("Name=$($p.name)"); $ini.Add('IsRelative=1'); $ini.Add("Path=Profiles/p$i")
            if ($p.default) { $ini.Add('Default=1') }
            $ini.Add('')
            $i++
        }
        $dir = Join-Path $env:APPDATA 'Mozilla\Firefox'
        New-Item -ItemType Directory -Force -Path $dir | Out-Null
        Set-Content -Path (Join-Path $dir 'profiles.ini') -Value $ini -Encoding UTF8
    }
}

# notepad.exe is not available in Windows 11 Sandbox (Store app): text files are printed in this
# window, which stays open (-NoExit).
function Show-File([string]$Path) {
    Write-Host ''
    Get-Content $Path -Encoding UTF8 | Out-Host
}

New-Item -ItemType Directory -Force -Path $ResultsDir | Out-Null
Start-Transcript -Path (Join-Path $ResultsDir 'setup.log') | Out-Null
try {
    Write-Host "BrowserRouter sandbox - scenario $Scenario"
    Write-Host "Results: $ResultsDir"
    $data = Get-Content $ScenarioFile -Raw -Encoding UTF8 | ConvertFrom-Json

    # 1-2. Local copies (mapped folders are read-only; renamed exes must live somewhere writable)
    Write-Step 'Copying router, fake callers and fake browsers'
    $routerDir = Join-Path $Local 'router'
    $callersDir = Join-Path $Local 'callers'
    $fakeChromeDir = Join-Path $Local 'fakechrome'
    New-Item -ItemType Directory -Force -Path $routerDir, $callersDir, $fakeChromeDir | Out-Null
    Copy-Item (Join-Path $Sim 'out\router\*') $routerDir -Recurse -Force
    $helper = Join-Path $Sim 'out\simhelper\SimHelper.exe'
    foreach ($caller in $data.callers) {
        Copy-Item $helper (Join-Path $callersDir $caller) -Force
    }
    foreach ($fakeBrowser in 'chrome.exe', 'msedge.exe', 'firefox.exe') {
        Copy-Item $helper (Join-Path $fakeChromeDir $fakeBrowser) -Force
    }
    # Shortcuts to callers (scenario "shortcuts"), for the context menu of .lnk files
    if ($data.shortcuts) {
        $wsh = New-Object -ComObject WScript.Shell
        foreach ($shortcut in $data.shortcuts) {
            $lnk = $wsh.CreateShortcut((Join-Path $callersDir $shortcut.name))
            $lnk.TargetPath = Join-Path $callersDir $shortcut.target
            $lnk.Save()
        }
    }
    Write-FakeProfiles $data

    # 3. Router config
    if ($Scenario -eq 'Chrome') {
        Write-Step 'Installing Google Chrome'
        $chromePath = Install-Chrome
    }
    else {
        $chromePath = Join-Path $fakeChromeDir 'chrome.exe'
    }
    Write-Step 'Writing router config'
    Write-RouterConfig $data.config $chromePath

    # 4. Run
    if ($Scenario -eq 'Basic') {
        Write-Step 'Running test cases'
        & (Join-Path $Sim 'scripts\run-scenarios.ps1') -ScenarioFile $ScenarioFile -ResultsDir $ResultsDir -LocalRoot $Local
        Show-File (Join-Path $ResultsDir 'report.txt')
    }
    elseif ($Scenario -eq 'Modern') {
        Write-Step 'Modern context menu: identity package, list, cases'
        & (Join-Path $Sim 'scripts\modern-menu.ps1') -ScenarioFile $ScenarioFile -ResultsDir $ResultsDir -LocalRoot $Local
        Show-File (Join-Path $ResultsDir 'report.txt')
    }
    else {
        $router = Join-Path $routerDir 'browserrouter.exe'
        # Registers BrowserRouter and opens Settings: pick BrowserRouter for HTTP/HTTPS by hand.
        # --machine (HKLM): Windows 11 24H2+ Settings only lists machine-registered browsers. Sandbox user is admin.
        Write-Step 'Registering BrowserRouter (Settings opens: pick it for HTTP/HTTPS)'
        & $router --register --machine | Out-File -FilePath (Join-Path $ResultsDir 'register.txt') -Encoding UTF8

        # Real client apps that open links (rules for their exe in scenarios\chrome.json).
        $appLines = ''
        if ($data.apps) {
            Write-Step ("Installing {0} client apps (internet download)" -f @($data.apps).Count)
            $installed = @(Install-Apps @($data.apps))
            $appLines = ($installed | ForEach-Object { '  {0,-12} {1,-7} {2}' -f $_.Name, $_.Status, $_.Exe }) -join "`r`n"
        }
        $help = @"
BrowserRouter sandbox - real Chrome
  Router : $router
  Config : $env:APPDATA\BrowserRouter\config.json
  (no log: use --test to see why a link goes to a profile)

1. In the Settings window: Default apps > BrowserRouter > set HTTP and HTTPS to BrowserRouter.
2. Through the default browser (ShellExecute, like a real app):
  & '$callersDir\Postman.exe' call --shell 'https://example.com/?via=shell'
  & '$router' --test 'https://login.microsoftonline.com/' | Out-Host
  & '$router' --list-profiles | Out-Host

Direct calls (no association needed):
  & '$callersDir\Postman.exe' call --exec '$router' 'https://example.com/?from=postman'
  & '$callersDir\code.exe'    call --exec '$router' 'https://example.com/?from=code'
  & '$callersDir\Unknown.exe' call --exec '$router' 'https://example.com/?from=unknown'
  & '$callersDir\Postman.exe' call --cmd  '$router' 'https://example.com/?via=cmd'
  & '$callersDir\Unknown.exe' call --exec '$router' 'https://login.microsoftonline.com/'

3. Client apps (Start menu): open a link from inside the app (Help > website, a link in
   a note or a mail). The rule of its exe picks the Chrome profile.
$appLines
"@
        $helpFile = Join-Path $Local 'HELP.txt'
        Set-Content -Path $helpFile -Value $help -Encoding UTF8
        Show-File $helpFile
    }
    Write-Step 'Setup done (this window stays open)'
}
catch {
    Write-Host "SETUP FAILED: $_" -ForegroundColor Red
    Set-Content -Path (Join-Path $ResultsDir 'report.txt') -Value "SETUP FAILED: $_`r`n$($_.ScriptStackTrace)"
    Show-File (Join-Path $ResultsDir 'report.txt')
}
finally {
    Stop-Transcript | Out-Null
}
