<#
.SYNOPSIS
    Assembles the VaM plugin into a folder you can copy to <VaM>\Custom\Scripts\VarManager.

.DESCRIPTION
    VaM compiles a plugin from the .cs files its .cslist names. The plugin's own code lives in
    src\VarManager.Plugin and the logic it shares with the desktop app in src\VarManager.Core\Shared,
    so this copies both into one folder and writes VarManager.cslist listing them. Nothing is
    copied into VaM itself: copy the output folder there, then add VarManager.cslist as a Session
    plugin.

.EXAMPLE
    pwsh tools\build-plugin.ps1
    pwsh tools\build-plugin.ps1 -Output D:\temp\VarManagerPlugin
#>
param(
    [string] $Output = (Join-Path $PSScriptRoot '..\publish\plugin\VarManager')
)
$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..')
$plugin = Join-Path $root 'src\VarManager.Plugin'
$shared = Join-Path $root 'src\VarManager.Core\Shared'

if (Test-Path $Output) { Remove-Item -Recurse -Force $Output }
New-Item -ItemType Directory -Force (Join-Path $Output 'Shared') | Out-Null

$files = @()
foreach ($file in Get-ChildItem $plugin -Filter *.cs) {
    Copy-Item $file.FullName $Output
    $files += $file.Name
}
foreach ($file in Get-ChildItem $shared -Filter *.cs | Where-Object { $_.Name -ne 'AssemblyMarker.cs' }) {
    Copy-Item $file.FullName (Join-Path $Output 'Shared')
    $files += "Shared/$($file.Name)"
}
# No BOM: VaM reads the first line as a file name.
[System.IO.File]::WriteAllLines((Join-Path $Output 'VarManager.cslist'), [string[]]$files, (New-Object System.Text.UTF8Encoding($false)))
"Plugin written to $Output ($($files.Count) files). Copy the folder to <VaM>\Custom\Scripts\ and add VarManager.cslist as a Session plugin."
