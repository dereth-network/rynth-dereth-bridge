<#
  Builds the bridge and installs it as a Dereth plugin package: <Settings>\plugins\rynthlink.bridge\.

    .\install.ps1 -Settings <a Dereth settings folder> [-Plugins RynthSort,RynthTracker] [-DatDir <dats>]
                   [-Discovery <the link.json rynth-host writes>]

  -Settings  the client's settings folder: DERETH_SETTINGS_DIR when it is set for the client, else
             %APPDATA%\Dereth\client.
  -Plugins   the optional plugins to ask rynth-host for (it always runs the ones it was given with --plugin).
  -DatDir    the dat folder to tell rynth-host (its own --ac-folder wins).
  -Discovery where rynth-host writes its port and token (its --discovery); by default its own default,
             %LOCALAPPDATA%\RynthCore\link.json.
  -NoBuild   install what bin\publish already holds.

  Then, in the client: /plugin enable rynthlink.bridge (once; the client remembers it).
#>
param(
    [Parameter(Mandatory)][string]$Settings,
    [string[]]$Plugins = @(),
    [string]$DatDir = '',
    [string]$Discovery = '',
    [switch]$NoBuild
)
$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$publish = Join-Path $here 'bin\publish'
if (-not $NoBuild) {
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'; $env:DOTNET_NOLOGO = '1'
    & dotnet publish (Join-Path $here 'src\RynthLinkBridge\RynthLinkBridge.csproj') -c Release -r win-x64 --self-contained false -o $publish
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed ($LASTEXITCODE)" }
}
$package = Join-Path (Join-Path $Settings 'plugins') 'rynthlink.bridge'
New-Item -ItemType Directory -Force $package | Out-Null
Copy-Item -Path (Join-Path $publish '*') -Destination $package -Recurse -Force
Copy-Item -LiteralPath (Join-Path $here 'LICENSE'), (Join-Path $here 'THIRD-PARTY-NOTICES.md') -Destination $package -Force
Copy-Item -LiteralPath (Join-Path $here 'package\plugin.toml') -Destination $package -Force
$config = [ordered]@{ plugins = @($Plugins | ForEach-Object { $_ -split ',' } | Where-Object { $_ }) }
if ($DatDir) { $config.datDir = $DatDir }
if ($Discovery) { $config.discovery = $Discovery }
[System.IO.File]::WriteAllText((Join-Path $package 'bridge.json'), ($config | ConvertTo-Json))
Write-Host "installed in $package"
