param([string]$OutputDirectory = (Join-Path $PSScriptRoot 'bin'))

$ErrorActionPreference = 'Stop'
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319'
$compiler = Join-Path $framework 'csc.exe'
if (!(Test-Path -LiteralPath $compiler)) {
    throw 'The Windows .NET Framework 4.x compiler is required.'
}

New-Item -ItemType Directory -Force -Path $OutputDirectory | Out-Null
$exe = Join-Path (Resolve-Path -LiteralPath $OutputDirectory).Path 'RareOrganizer.exe'
$source = Join-Path $PSScriptRoot 'src'
$refs = @(
    'System.Drawing.dll'
    'System.Windows.Forms.dll'
    'System.Web.Extensions.dll'
    'System.Xaml.dll'
    'WPF\WindowsBase.dll'
    'WPF\PresentationCore.dll'
    'WPF\PresentationFramework.dll'
    'WPF\UIAutomationTypes.dll'
    'WPF\UIAutomationProvider.dll'
) | ForEach-Object { '/r:' + (Join-Path $framework $_) }

$inputs = @(
    "/win32icon:$(Join-Path $PSScriptRoot 'design\RareOrganizer.ico')"
    "/win32manifest:$(Join-Path $source 'app.manifest')"
    "/resource:$(Join-Path $source 'Main.xaml'),Main.xaml"
)
$inputs += Get-ChildItem -LiteralPath $source -Filter '*.cs' -File | ForEach-Object FullName
& $compiler /nologo /codepage:65001 /optimize+ /platform:anycpu /target:winexe "/out:$exe" $refs $inputs
if ($LASTEXITCODE) { throw 'Rare Organizer compilation failed.' }
Get-Item -LiteralPath $exe
