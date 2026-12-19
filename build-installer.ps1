param(
    [string]$Compiler = 'makensis.exe',
    [string]$OutputDirectory = (Join-Path $PSScriptRoot 'bin'),
    [string]$LauncherSource,
    [switch]$EngineOnly
)

$ErrorActionPreference = 'Stop'
if (!$EngineOnly -and !$LauncherSource) {
    throw 'Pass -LauncherSource pointing to the Rare Launcher repository, or use -EngineOnly before wrapping with its publish script.'
}
$payload = & (Join-Path $PSScriptRoot 'build.ps1') -OutputDirectory $OutputDirectory
$version = [Reflection.AssemblyName]::GetAssemblyName($payload.FullName).Version.ToString(3)
New-Item -ItemType Directory -Force -Path $OutputDirectory | Out-Null
$directory = (Resolve-Path -LiteralPath $OutputDirectory).Path
$installer = Join-Path $directory "RareOrganizer-Setup-$version.exe"
$script = Join-Path $PSScriptRoot 'installer\app.nsi'
$engine = if ($EngineOnly) { $installer } else { "$installer.engine" }

& $Compiler '/V2' "/DVERSION=$version" "/DPAYLOAD=$($payload.FullName)" "/DOUTPUT=$engine" $script
if ($LASTEXITCODE) { throw 'Rare Organizer installer compilation failed.' }
if (!$EngineOnly) {
    try {
        . (Join-Path (Resolve-Path -LiteralPath $LauncherSource).Path 'tools\installer.ps1')
        $app = [pscustomobject]@{ id = 'rare-organizer'; name = 'Rare Organizer'; type = 'nsis'; uninstallKey = 'RareOrganizer'; exe = 'RareOrganizer.exe'; background = '--background'; windows = 17763 }
        $icon = Join-Path $PSScriptRoot 'design\RareOrganizer.ico'
        New-StyledInstaller $app $version $engine $icon $installer
    }
    finally {
        Remove-Item -LiteralPath $engine
    }
}
$checksum = (Get-FileHash -LiteralPath $installer -Algorithm SHA256).Hash.ToLowerInvariant()
"$checksum  $([IO.Path]::GetFileName($installer))" | Set-Content -LiteralPath (Join-Path $directory 'SHA256SUMS.txt') -Encoding ASCII
Get-Item -LiteralPath $installer
