<#
.SYNOPSIS
  Mesure le temps de démarrage de router.exe pour chaque variante publiée (publish\<variante>\router.exe).
.DESCRIPTION
  Chaque mesure = temps mur entre Process.Start et la fin du processus, pour
    router.exe --test <url>
  --test fait le même travail qu'un clic (lecture de la config, chaîne des parents, règles),
  sans lancer Chrome ni écrire le log : aucun effet de bord. La sortie est redirigée (pipe).
  Les variantes sont exécutées à tour de rôle pour que le bruit système les touche toutes.
  Les premiers lancements (Warmup) sont exclus : scan antivirus, cache disque.
.EXAMPLE
  build\publish.ps1 -Variant single,single-r2r,single-r2r-trim,aot
  build\benchmark.ps1 -Iterations 40 -OutFile docs\benchmark.md
#>
#Requires -Version 7
[CmdletBinding()]
param(
    [string[]]$Variant = @('single', 'single-r2r', 'single-r2r-trim', 'aot'),
    [int]$Iterations = 30,
    [int]$Warmup = 3,
    [string]$Url = 'https://example.com/benchmark',
    [string]$OutFile
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent

$targets = foreach ($name in $Variant) {
    $exe = Join-Path $root "publish\$name\router.exe"
    if (Test-Path $exe) { [pscustomobject]@{ Name = $name; Exe = $exe; Times = [System.Collections.Generic.List[double]]::new() } }
    else { Write-Warning "$name ignorée : $exe absent (lancer build\publish.ps1 -Variant $name)" }
}
if (-not $targets) { throw 'Aucune variante publiée.' }

function Measure-Start([string]$Exe) {
    $startInfo = [System.Diagnostics.ProcessStartInfo]::new($Exe)
    $startInfo.ArgumentList.Add('--test')
    $startInfo.ArgumentList.Add($Url)
    $startInfo.UseShellExecute = $false
    $startInfo.RedirectStandardOutput = $true
    $startInfo.CreateNoWindow = $true
    $watch = [System.Diagnostics.Stopwatch]::StartNew()
    $process = [System.Diagnostics.Process]::Start($startInfo)
    $null = $process.StandardOutput.ReadToEnd()
    $process.WaitForExit()
    $watch.Stop()
    if ($process.ExitCode -ne 0) { throw "$Exe a renvoyé $($process.ExitCode)" }
    $process.Dispose()
    return $watch.Elapsed.TotalMilliseconds
}

function Get-Percentile([double[]]$Sorted, [double]$P) {
    $index = [Math]::Min($Sorted.Count - 1, [Math]::Max(0, [int][Math]::Ceiling($P * $Sorted.Count) - 1))
    return $Sorted[$index]
}

foreach ($t in $targets) { 1..$Warmup | ForEach-Object { $null = Measure-Start $t.Exe } }
for ($i = 0; $i -lt $Iterations; $i++) {
    foreach ($t in $targets) { $t.Times.Add((Measure-Start $t.Exe)) }
}

$rows = foreach ($t in $targets) {
    $sorted = [double[]]($t.Times | Sort-Object)
    [pscustomobject]@{
        Variante   = $t.Name
        'Taille Mo' = [Math]::Round((Get-Item $t.Exe).Length / 1MB, 1)
        'Min ms'   = [Math]::Round($sorted[0], 1)
        'Médiane ms' = [Math]::Round((Get-Percentile $sorted 0.5), 1)
        'P90 ms'   = [Math]::Round((Get-Percentile $sorted 0.9), 1)
        'Moyenne ms' = [Math]::Round(($sorted | Measure-Object -Average).Average, 1)
    }
}
$rows | Format-Table -AutoSize | Out-Host

if ($OutFile) {
    $columns = @($rows[0].PSObject.Properties.Name)
    $table = [System.Collections.Generic.List[string]]::new()
    $table.Add('| ' + ($columns -join ' | ') + ' |')
    $table.Add('|' + (($columns | ForEach-Object { '---' }) -join '|') + '|')
    foreach ($r in $rows) {
        $cells = foreach ($c in $columns) { if ($r.$c -is [double]) { '{0:N1}' -f $r.$c } else { $r.$c } }
        $table.Add('| ' + ($cells -join ' | ') + ' |')
    }
    $sdk = (dotnet --version)
    $cpu = (Get-CimInstance Win32_Processor | Select-Object -First 1).Name.Trim()
    $content = @(
        '# Démarrage de router.exe',
        '',
        "Mesuré le $(Get-Date -Format 'yyyy-MM-dd') avec ``build\benchmark.ps1 -Iterations $Iterations -Warmup $Warmup``.",
        "Machine : $cpu, $([Environment]::OSVersion.VersionString), SDK .NET $sdk, cible net8.0-windows win-x64.",
        '',
        'Temps mur de `router.exe --test <url>` : de `Process.Start` à la fin du processus, sortie redirigée.',
        'Même travail qu''un clic (config, chaîne des parents, règles) sans lancer Chrome ni écrire le log.',
        'Ces temps incluent la création du processus par Windows, la même pour toutes les variantes.',
        ''
    ) + $table
    Set-Content -Path (Join-Path $root $OutFile) -Value $content -Encoding UTF8
    Write-Host "Écrit : $OutFile"
}
