<#
.SYNOPSIS
  Builds and tests the Rynth Dereth Bridge, the Dereth plugin package rynth.dereth-bridge, for one Rynth release.

.DESCRIPTION
  On Windows, with git (Git for Windows' bash), the .NET 10 SDK, Rust with the i686-pc-windows-msvc target
  (and Visual Studio's C++ tools), and Dereth's plugin author's tool, dereth-plugin. In order:

    1. RynthCore and RynthSuite at the release -Pins names, fetched into third_party\, with the patches
       applied (patches\apply.sh). A patch that no longer applies stops the build and names it.
    2. The release's plugin API must be one the bridge serves (DerethBridge.HighestApi), else it stops: its
       plugins would not load.
    3. The faces (faces\generator\run.sh): with --check for the repository's own pins; for another release
       the carried and boundary lists are written again and their changes shown.
    4. The tests: the sidecar's and the faces generator's (skipped with -SkipTests).
    5. The sidecar, self-contained for win-x86 (the installed Rynth is 32-bit), zipped as sidecar.zip, since
       the whole of it is more than a Dereth package may hold; and the launcher, rynth-dereth-bridge.exe, 32-bit.
    6. The package, in <Out>\rynth.dereth-bridge: those two, plugin.toml (its version from -Release), the README,
       the licenses and notices. dereth-plugin checks it as Dereth's hosts check a package, and packs it.
    7. In <Out>: rynth.dereth-bridge-<version>.zip and its .sha256, plugins.json (the plugin list naming the zip,
       at the GitHub release of -Repository and -Release when they're given, else beside the list),
       notes.md and pins.

  -Release is this repository's release, <Rynth release>-<n> (2026.12.13.1-2). The package's version is
  its numbers fitted into SemVer, so that each release is newer than the last: year.(month*100+day).
  (count*100+n), 2026.1213.102 for 2026.12.13.1-2. Without -Release, plugin.toml's own version is kept.
#>
[CmdletBinding()]
param(
    [string]$Pins = '',
    [string]$Release = '',
    [string]$Repository = '',
    [string]$DerethPlugin = 'dereth-plugin',
    [string]$Out = '',
    [switch]$SkipTests
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$Here = $PSScriptRoot
$Root = Split-Path -Parent $Here
$ThirdParty = Join-Path $Root 'third_party'
$RepoPins = Join-Path $Root 'pins'
if (-not $Pins) { $Pins = $RepoPins }
$Pins = (Resolve-Path $Pins).Path
if (-not $Out) { $Out = Join-Path $Root 'out' }
New-Item -ItemType Directory -Force $Out | Out-Null
$Out = (Resolve-Path $Out).Path
$Build = Join-Path $ThirdParty 'build\bridge'
$Pkg = Join-Path $Out 'rynth.dereth-bridge'
$Id = 'rynth.dereth-bridge'

function Step([string]$t) { Write-Host "== $t" -ForegroundColor Cyan }
function Fail([string]$title, [string]$t) {
    if ($env:GITHUB_ACTIONS -eq 'true') { Write-Host "::error title=$title::$t" }
    throw $t
}
function Run([string]$exe, [string[]]$arguments, [string]$cwd) {
    Push-Location $cwd
    try {
        & $exe @arguments
        if ($LASTEXITCODE -ne 0) { throw "$exe $($arguments -join ' ') failed ($LASTEXITCODE)" }
    } finally { Pop-Location }
}
function Pin([string]$file, [string]$key) {
    $m = Select-String -LiteralPath $file -Pattern "^\s*$key\s*=\s*([0-9.]+)\s*(#.*)?$" | Select-Object -Last 1
    if (-not $m) { throw "$file names no $key release" }
    return $m.Matches[0].Groups[1].Value
}
# 2026.12.13.1-2 -> 2026.1213.102
function Version-Of([string]$release) {
    if ($release -notmatch '^(\d{4})\.(\d{1,2})\.(\d{1,2})\.(\d+)-(\d+)$') {
        throw "-Release $release is not <Rynth release>-<n>, such as 2026.12.13.1-1"
    }
    $n = [int]$Matches[5]
    if ($n -lt 1 -or $n -gt 99) { throw "-Release $release`: n must be 1 to 99" }
    return '{0}.{1}.{2}' -f [int]$Matches[1], ([int]$Matches[2] * 100 + [int]$Matches[3]), ([int]$Matches[4] * 100 + $n)
}

$core = Pin $Pins 'rynthcore'
$suite = Pin $Pins 'rynthsuite'
$own = ((Pin $RepoPins 'rynthcore') -eq $core) -and ((Pin $RepoPins 'rynthsuite') -eq $suite)
$version = if ($Release) { Version-Of $Release } else { '' }
Write-Host "Rynth $core (RynthSuite $suite)$(if ($own) { ', the pinned release' })$(if ($Release) { "; release $Release, version $version" })"

$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'; $env:DOTNET_NOLOGO = '1'; $env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1'
$env:NUGET_PACKAGES = Join-Path $ThirdParty 'nuget'
$env:MSBUILDDISABLENODEREUSE = '1'; $env:UseSharedCompilation = 'false'; $env:DOTNET_CLI_USE_MSBUILD_SERVER = '0'
$bash = Join-Path (Split-Path (Split-Path (Get-Command git).Source)) 'bin\bash.exe'
if (-not (Test-Path $bash)) { $bash = 'bash' }
$tool = (Get-Command $DerethPlugin -ErrorAction SilentlyContinue).Source
if (-not $tool) { throw "no ${DerethPlugin}: Dereth's plugin author's tool, from a Dereth release (-DerethPlugin names it)" }
Write-Host "author's tool: $((& $tool --version) -join ' ')"

Step "RynthCore $core with the patches"
Run $bash @('bridge/patches/apply.sh', '--pins', ($Pins -replace '\\', '/')) $Root

Step 'The plugin API'
$contract = Join-Path $ThirdParty 'RynthCore\src\RynthCore.Engine\Plugins\PluginContractVersion.cs'
$api = Select-String -LiteralPath $contract -Pattern 'public const uint Current = (\d+);' | Select-Object -First 1
$serves = Select-String -LiteralPath (Join-Path $Here 'sidecar\DerethBridge.cs') -Pattern 'public const uint HighestApi = (\d+);' | Select-Object -First 1
if (-not $api -or -not $serves) { Fail 'Plugin API' "can't read Rynth $core's plugin API ($contract) or the bridge's (DerethBridge.HighestApi)" }
$api = [int]$api.Matches[0].Groups[1].Value; $serves = [int]$serves.Matches[0].Groups[1].Value
Write-Host "  Rynth $core's plugin API is $api; the bridge serves up to $serves"
if ($api -gt $serves) {
    Fail 'Plugin API' "Rynth $core's plugin API is $api, newer than the $serves the bridge serves: its plugins would not load. RynthCore's headless host and the sidecar's table (bridge/sidecar/BridgeTable.cs) need the new version's entries, and DerethBridge.HighestApi moved to $api."
}

Step 'The faces'
Copy-Item (Join-Path $Here 'faces\carried.txt'), (Join-Path $Here 'faces\boundary.txt') $Out -Force
if ($own) {
    Run $bash @('bridge/faces/generator/run.sh', '--check') $Root
} else {
    Run $bash @('bridge/faces/generator/run.sh') $Root
    foreach ($list in 'carried.txt', 'boundary.txt') {
        $diff = & git -C $Root diff --no-index --stat -- (Join-Path $Out $list) (Join-Path $Here "faces\$list")
        Write-Host "  $list against the pinned release's: $(if ($diff) { ($diff | Select-Object -Last 1).Trim() } else { 'the same' })"
        & git -C $Root diff --no-index -- (Join-Path $Out $list) (Join-Path $Here "faces\$list") > (Join-Path $Out "$list.diff")
    }
}
Remove-Item (Join-Path $Out 'carried.txt'), (Join-Path $Out 'boundary.txt') -Force

if (-not $SkipTests) {
    Step 'The tests'
    Run 'dotnet' @('test', (Join-Path $Here 'faces\generator.tests\generator.tests.csproj'), '-c', 'Release', '-nologo',
        '--artifacts-path', (Join-Path $Build 'art-generator-tests'), '-nodeReuse:false', '--disable-build-servers') $Root
    Run 'dotnet' @('test', (Join-Path $Here 'tests\RynthSidecar.Tests.csproj'), '-c', 'Release', '-nologo',
        '--artifacts-path', (Join-Path $Build 'art-tests'), '-nodeReuse:false', '--disable-build-servers') $Root
}

Step 'The sidecar, win-x86, self-contained'
$sidecar = Join-Path $Build 'sidecar'
if (Test-Path $sidecar) { Remove-Item -Recurse -Force $sidecar }
Run 'dotnet' @('publish', (Join-Path $Here 'sidecar\rynth-sidecar.csproj'), '-c', 'Release', '-r', 'win-x86',
    '--self-contained', 'true', '--artifacts-path', (Join-Path $Build 'art-sidecar'), '-o', $sidecar,
    '-nologo', '-nodeReuse:false', '--disable-build-servers') $Root
# No game data, ever; and no debug symbols in the package.
Get-ChildItem $sidecar -Recurse -File | Where-Object { $_.Extension -in '.dat', '.pdb', '.xml' } | Remove-Item -Force
# The sidecar is 32-bit, and so must be the cimgui beside it (RynthCore.HostUi brings an x64 one; the sidecar's
# project puts ImGui.NET's back).
$pe = [IO.File]::ReadAllBytes((Join-Path $sidecar 'cimgui.dll'))
if ([BitConverter]::ToUInt16($pe, [BitConverter]::ToInt32($pe, 0x3C) + 4) -ne 0x14C) { Fail 'Sidecar' "the sidecar's cimgui.dll is not 32-bit" }

Step 'The launcher, i686'
$env:CARGO_TARGET_DIR = Join-Path $Build 'launcher-target'
Remove-Item Env:RUSTC_WRAPPER -ErrorAction SilentlyContinue
Run 'cargo' @('build', '--release', '--locked', '--target', 'i686-pc-windows-msvc') (Join-Path $Here 'launcher')

Step "The package"
if (Test-Path $Pkg) { Remove-Item -Recurse -Force $Pkg }
New-Item -ItemType Directory -Force (Join-Path $Pkg 'licenses') | Out-Null
Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::CreateFromDirectory($sidecar, (Join-Path $Pkg 'sidecar.zip'), [System.IO.Compression.CompressionLevel]::Optimal, $false)
Copy-Item (Join-Path $env:CARGO_TARGET_DIR 'i686-pc-windows-msvc\release\rynth-dereth-bridge.exe') $Pkg
# The .NET runtime the sidecar carries, as its publish names it.
$deps = [System.IO.File]::ReadAllText((Join-Path $sidecar 'rynth-sidecar.deps.json'))
if ($deps -notmatch 'runtimepack\.Microsoft\.NETCore\.App\.Runtime\.win-x86/([0-9][^"]*)"') { throw "the sidecar's deps.json names no .NET runtime pack" }
$dotnet = $Matches[1]
$runtime = Join-Path $ThirdParty "nuget\microsoft.netcore.app.runtime.win-x86\$($dotnet.ToLower())"
$utf8 = New-Object System.Text.UTF8Encoding($false)
foreach ($f in 'plugin.toml', 'LICENSE', 'THIRD-PARTY-NOTICES.md', 'README.md') {
    $text = [System.IO.File]::ReadAllText((Join-Path $Here "package\$f")).Replace('@RYNTH@', $core).Replace('@DOTNET@', $dotnet)
    if ($f -eq 'plugin.toml' -and $version) {
        $text = [regex]::Replace($text, '(?m)^version = "[^"]*"', "version = `"$version`"")
    }
    if ($f -eq 'plugin.toml' -and $Repository -and $text -notmatch '(?m)^homepage = ') {
        $text = [regex]::Replace($text, '(?m)^(license = .*)$', "`$1`nhomepage = `"https://github.com/$Repository`"")
    }
    [System.IO.File]::WriteAllText((Join-Path $Pkg $f), $text, $utf8)
}
$fonts = Join-Path $ThirdParty 'RynthCore\src\RynthCore.Engine\Assets\Fonts'
Copy-Item (Join-Path $fonts 'Phosphor.LICENSE'), (Join-Path $fonts 'Barlow.LICENSE') (Join-Path $Pkg 'licenses')
Copy-Item (Join-Path $runtime 'LICENSE.TXT') (Join-Path $Pkg 'licenses\dotnet-LICENSE.TXT')
Copy-Item (Join-Path $runtime 'THIRD-PARTY-NOTICES.TXT') (Join-Path $Pkg 'licenses\dotnet-THIRD-PARTY-NOTICES.TXT')

$files = @(Get-ChildItem $Pkg -Recurse -File)
$bytes = ($files | Measure-Object Length -Sum).Sum
Write-Host ("  {0} files, {1:N1} MiB (sidecar.zip {2:N1} MiB, unpacked {3:N1} MiB in {4} files)" -f $files.Count, ($bytes / 1MB),
    ((Get-Item (Join-Path $Pkg 'sidecar.zip')).Length / 1MB), ((Get-ChildItem $sidecar -Recurse -File | Measure-Object Length -Sum).Sum / 1MB),
    (Get-ChildItem $sidecar -Recurse -File).Count)
if ($files | Where-Object { $_.Extension -eq '.dat' }) { Fail 'Package' 'the package holds a game data file' }
if ($files.Count -gt 2000 -or $bytes -gt 64MB) { Fail 'Package' "the package is over Dereth's limits (2,000 files, 64 MiB)" }
Run $tool @('check', $Pkg) $Root
$pkgVersion = (Select-String -LiteralPath (Join-Path $Pkg 'plugin.toml') -Pattern '^version = "([^"]+)"').Matches[0].Groups[1].Value
$zipName = "$Id-$pkgVersion.zip"
$zip = Join-Path $Out $zipName
Remove-Item $zip, "$zip.sha256", (Join-Path $Out 'plugins.json') -Force -ErrorAction SilentlyContinue
Run $tool @('pack', $Pkg, $zip) $Root
$sha = (Get-FileHash -Algorithm SHA256 $zip).Hash.ToLower()
[System.IO.File]::WriteAllText("$zip.sha256", "$sha  $zipName`n", $utf8)

Step 'The plugin list'
$notes = Join-Path $Out 'notes.md'
$said = "For Rynth $core. Runs your own Rynth install's plugins (RynthAi and the rest) in Dereth."
[System.IO.File]::WriteAllText($notes, "$said`n", $utf8)
$url = if ($Repository -and $Release) { "https://github.com/$Repository/releases/download/$Release/$zipName" } else { $zipName }
Run $tool @('add', (Join-Path $Out 'plugins.json'), $zip, $url, '--notes', $notes, '--name', 'Rynth Dereth Bridge') $Root
Copy-Item $Pins (Join-Path $Out 'pins') -Force -ErrorAction SilentlyContinue
Write-Host "  $zipName sha256 $sha"
Write-Host "  plugins.json lists it at $url"
