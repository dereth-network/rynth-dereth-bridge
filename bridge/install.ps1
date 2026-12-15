<#
.SYNOPSIS
  Copies the Rynth Dereth Bridge package (rynth.dereth-bridge) into a Dereth client's plugins folder.

.DESCRIPTION
  For trying a build: the package is -Package, else out\rynth.dereth-bridge (what build.ps1 makes). The client's
  settings folder is -Settings, else %APPDATA%\Dereth\client, the desktop client's own. A player installs the
  released package from Dereth's launcher instead.
#>
param(
    [string]$Settings = '',
    [string]$Package = ''
)
$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
if (-not $Package) { $Package = Join-Path (Split-Path -Parent $here) 'out\rynth.dereth-bridge' }
if (-not (Test-Path (Join-Path $Package 'plugin.toml'))) { throw "no package at $Package" }
if (-not $Settings) { $Settings = Join-Path $env:APPDATA 'Dereth\client' }
$to = Join-Path $Settings 'plugins\rynth.dereth-bridge'
if (Test-Path $to) { Remove-Item -Recurse -Force $to }
New-Item -ItemType Directory -Force (Split-Path $to) | Out-Null
Copy-Item -Recurse $Package $to
Write-Host "installed in $to"
Write-Host "its settings and logs will be in $(Join-Path $Settings 'plugin-data\rynth.dereth-bridge')"
