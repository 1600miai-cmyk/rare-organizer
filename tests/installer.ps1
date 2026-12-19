param([Parameter(Mandatory)][string]$Installer)

$ErrorActionPreference = 'Stop'
$key = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\RareOrganizer'
if ((Test-Path -LiteralPath $key) -or (Get-Process -Name RareOrganizer -ErrorAction SilentlyContinue)) {
    throw 'Run this smoke test in a Windows test profile without Rare Organizer installed.'
}

$setup = (Resolve-Path -LiteralPath $Installer).Path
$result = Start-Process -FilePath $setup -ArgumentList '/S' -WindowStyle Hidden -Wait -PassThru
if ($result.ExitCode) { throw "Installer returned $($result.ExitCode)." }
$app = Get-ItemProperty -LiteralPath $key
$exe = Join-Path $app.InstallLocation 'RareOrganizer.exe'
$version = [Reflection.AssemblyName]::GetAssemblyName($exe).Version.ToString(3)
if ($app.DisplayVersion -ne $version) { throw 'Installed executable and registry versions differ.' }
$uninstall = Join-Path $app.InstallLocation 'RareUninstall.exe'
if (!(Test-Path -LiteralPath $uninstall) -or $app.UninstallString -notlike '*RareUninstall.exe*') {
    throw 'The shared Rare uninstaller was not registered.'
}

Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class TraySmoke
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindow(string cls, string name);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr hwnd, uint message, IntPtr w, IntPtr l);
}
'@
$worker = Start-Process -FilePath $exe -ArgumentList '--background' -WindowStyle Hidden -PassThru
try {
    $deadline = [DateTime]::UtcNow.AddSeconds(12)
    do {
        $hwnd = [TraySmoke]::FindWindow('RareOrganizer.Worker.v2', $null)
        if ($hwnd -eq [IntPtr]::Zero) { Start-Sleep -Milliseconds 100 }
    } until ($hwnd -ne [IntPtr]::Zero -or $worker.HasExited -or [DateTime]::UtcNow -ge $deadline)
    [uint32]$owner = 0
    if ($hwnd -eq [IntPtr]::Zero -or ![TraySmoke]::GetWindowThreadProcessId($hwnd, [ref]$owner) -or $owner -ne $worker.Id) {
        throw 'The installed app did not start its background worker.'
    }
    if ($worker.Modules | Where-Object ModuleName -Match 'PresentationFramework|PresentationCore|wpfgfx') {
        throw 'The background process loaded WPF.'
    }
    if (![TraySmoke]::PostMessage($hwnd, 0x8004, [IntPtr]::Zero, [IntPtr]::Zero) -or !$worker.WaitForExit(8000)) {
        throw 'The tray worker did not exit cleanly.'
    }
}
finally {
    if (!$worker.HasExited) { Stop-Process -Id $worker.Id }
    $result = Start-Process -FilePath $uninstall -ArgumentList '/S' -WindowStyle Hidden -Wait -PassThru
    if ($result.ExitCode -or (Test-Path -LiteralPath $key) -or (Test-Path -LiteralPath $exe)) {
        throw 'Silent uninstall did not remove the installed app.'
    }
}
Write-Output "PASS shared installer, worker and uninstaller on $((Get-CimInstance Win32_OperatingSystem).Caption)."
