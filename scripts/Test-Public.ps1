# PowerShell 7, Windows x64
[CmdletBinding()]
param([string]$Bundle,[string]$Sdk="$env:ProgramFiles\dotnet\dotnet.exe")
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$root=Split-Path $PSScriptRoot -Parent
if(!$Bundle){$Bundle=(Get-Content "$root/artifacts/current.txt" -Raw).Trim()}
$Bundle=(Resolve-Path -LiteralPath $Bundle).Path
$env:DOTNET_ROOT_X64=$env:DOTNET_ROOT=Split-Path (Resolve-Path $Sdk) -Parent
$worker=Join-Path $Bundle 'worker/CuttingOptimizer.Worker.exe'
$core=Join-Path $root 'tests/CuttingOptimizer.Core.Tests/bin/Release/net10.0-windows/win-x64'
if((Get-FileHash "$core/CuttingOptimizer.Core.dll").Hash -ne (Get-FileHash "$Bundle/CuttingOptimizer.Core.dll").Hash){throw 'Build and test binaries differ'}
$deps=Import-Csv -LiteralPath "$Bundle/licenses/OR-Tools/nuget-files.csv"
if($deps.Count -ne 12){throw 'Expected twelve Google libraries'}
foreach($item in $deps){
    if((Get-FileHash -LiteralPath (Join-Path $Bundle $item.zip)).Hash -ne $item.sha256){throw "Unexpected DLL $($item.zip)"}
}
'PASS 12 Google DLLs'
& "$Bundle/Test-Delivery.ps1" -DiagnosticsOnly
& "$core/CuttingOptimizer.Core.Tests.exe"
if($LASTEXITCODE){throw 'Core tests failed'}
& "$core/CuttingOptimizer.Core.Tests.exe" --unified-check $worker small 5
if($LASTEXITCODE){throw 'Solving failed'}
'PASS public runtime'
