# Compatible with Windows PowerShell 5.1 x64. Run from an extracted, hash-verified ZIP.
[CmdletBinding()]
param([switch]$CleanMachine)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$dir = $PSScriptRoot
$exe = Join-Path $dir 'CuttingOptimizer.Desktop.exe'
$report = Join-Path ([IO.Path]::GetTempPath()) ('CutCheck-' + [guid]::NewGuid().ToString('N') + '.txt')
$build = (Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion').CurrentBuild
$vc = Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\VisualStudio\14.0\VC\Runtimes\x64' -ErrorAction SilentlyContinue
$version = if ($vc) { $vc.Version } else { 'unknown' }
"Windows build $build | VC++ x64 $version | clean checks $CleanMachine"
if (![Environment]::Is64BitProcess -or $env:PROCESSOR_ARCHITECTURE -ne 'AMD64') { throw 'Use x64 Windows PowerShell.' }
if ($CleanMachine) {
    if ([int]$build -lt 22000 -or $dir -notmatch '[\u4e00-\u9fff]' -or $dir -notmatch ' ') { throw 'Use Windows 11 and a Chinese path containing a space.' }
    if ([Security.Principal.WindowsIdentity]::GetCurrent().Groups.Value -contains 'S-1-5-32-544') { throw 'Use a standard user.' }
    if (Get-NetAdapter | Where-Object Status -eq 'Up') { throw 'Disconnect network adapters first.' }
    if ((Get-Command dotnet.exe -ErrorAction SilentlyContinue) -or
        (Test-Path "$env:ProgramFiles\dotnet\sdk") -or
        (Test-Path "$env:ProgramFiles\dotnet\shared\Microsoft.WindowsDesktop.App") -or
        (Test-Path "$env:USERPROFILE\.dotnet\dotnet.exe")) { throw 'Use a fresh image without an SDK or desktop runtime.' }
}
$manifest = Get-Content -LiteralPath "$dir\files.sha256" -Encoding UTF8
$seen = @{}
foreach ($entry in $manifest) {
    $hash,$file = $entry -split '  ',2
    if ($hash -notmatch '^[a-fA-F0-9]{64}$' -or $file -match '(^[\\/]|:|(^|[\\/])\.\.([\\/]|$))' -or $seen.ContainsKey($file)) { throw 'Invalid manifest' }
    $seen[$file]=$true
    if ((Get-FileHash -LiteralPath (Join-Path $dir $file)).Hash -ne $hash) { throw "Hash mismatch $file" }
}
if (!$seen.ContainsKey('CuttingOptimizer.Desktop.exe') -or
    @(Get-ChildItem -LiteralPath $dir -File -Recurse -Force).Count -ne $manifest.Count + 1) { throw 'Unexpected package contents' }
"PASS files $($manifest.Count) SHA-256"
function Start-BundleProcess([string]$Arguments) {
    $info = New-Object Diagnostics.ProcessStartInfo
    $info.FileName = $exe
    $info.WorkingDirectory = $dir
    $info.UseShellExecute = $false
    $info.Arguments = $Arguments
    $info.EnvironmentVariables['PATH'] = "$env:SystemRoot\System32;$env:SystemRoot"
    foreach ($name in 'DOTNET_ROOT','DOTNET_ROOT_X64','NUGET_PACKAGES','DOTNET_CLI_HOME') {
        $info.EnvironmentVariables[$name] = "$report.unused"
    }
    [Diagnostics.Process]::Start($info)
}
$p = Start-BundleProcess ('--check "' + $report + '"')
try {
    if (!$p.WaitForExit(110000)) { $p.Kill(); throw 'Diagnostics timeout' }
    "Diagnostics exit $($p.ExitCode) | report $report"
    if ($p.ExitCode -ne 0 -or !(Test-Path -LiteralPath $report)) { throw 'Diagnostics failed. Check VC++ v14 x64 and report.' }
} finally { $p.Dispose() }
$p = Start-BundleProcess ''
try {
    for ($i=0; $i -lt 150; $i++) {
        $p.Refresh()
        if ($p.HasExited -or $p.MainWindowHandle -ne 0) { break }
        Start-Sleep -Milliseconds 200
    }
    if ($p.HasExited -or !$p.CloseMainWindow() -or !$p.WaitForExit(15000) -or $p.ExitCode -ne 0) { throw 'Window launch/close failed' }
} finally {
    if (!$p.HasExited) { $p.Kill() }
    $p.Dispose()
}
if (Get-Process -Name 'CuttingOptimizer.Worker','packingsolver_onedimensional' -ErrorAction SilentlyContinue |
    Where-Object { $_.Path -like "$dir\worker\*" }) { throw 'Worker still running' }
'PASS diagnostics and normal window exit'
