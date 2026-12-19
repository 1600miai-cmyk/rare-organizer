$ErrorActionPreference = 'Stop'
$project = Split-Path $PSScriptRoot
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319'
$compiler = Join-Path $framework 'csc.exe'
$root = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
$work = Join-Path $root ('RareOrganizer-Tests-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $work | Out-Null

function Run-Test([string]$Name, [string]$EntryPoint, [string[]]$Sources, [string[]]$References) {
    $program = Join-Path $work "$Name.exe"
    $arguments = $Sources + (Join-Path $PSScriptRoot "$Name.cs") + $References
    & $compiler /nologo /codepage:65001 /target:exe "/main:$EntryPoint" "/out:$program" $arguments
    if ($LASTEXITCODE) { throw "Compilation failed for $Name." }
    & $program $work
    if ($LASTEXITCODE) { throw "$Name failed." }
}

try {
    $core = @('Organizer.cs', 'ModelBundles.cs') | ForEach-Object { Join-Path $project "src\$_" }
    Run-Test 'OrganizerTests' 'Tests' $core @()
    foreach ($name in @('TopLevelTests', 'ModelBundleTests')) {
        Run-Test $name $name $core @()
    }
    $web = '/r:' + (Join-Path $framework 'System.Web.Extensions.dll')
    Run-Test 'UpdateTests' 'RareOrganizer.UpdateTests' @((Join-Path $project 'src\Updates.cs')) @($web)
    $all = @(Get-ChildItem -LiteralPath (Join-Path $project 'src') -Filter '*.cs' | ForEach-Object FullName)
    $refs = @('System.Xaml.dll', 'WPF\WindowsBase.dll', 'WPF\PresentationCore.dll', 'WPF\PresentationFramework.dll',
        'WPF\UIAutomationTypes.dll', 'WPF\UIAutomationProvider.dll') |
        ForEach-Object { '/r:' + (Join-Path $framework $_) }
    Run-Test 'SchedulerTests' 'RareOrganizer.SchedulerTests' $all ($refs + $web)
}
finally {
    $resolved = (Resolve-Path -LiteralPath $work).Path
    if ((Split-Path $resolved) -eq $root.TrimEnd([IO.Path]::DirectorySeparatorChar) -and
        (Split-Path $resolved -Leaf) -like 'RareOrganizer-Tests-*') {
        Remove-Item -LiteralPath $resolved -Force -Recurse
    }
}
