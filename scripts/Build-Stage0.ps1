[CmdletBinding()]
param([string]$Sdk = "$env:ProgramFiles\dotnet\dotnet.exe")
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$root = Split-Path $PSScriptRoot -Parent
Set-Location -LiteralPath $root
if (!(Test-Path -LiteralPath $Sdk -PathType Leaf)) { throw '请用 -Sdk 指定 .NET 10.0.404 的 dotnet.exe 路径' }
$env:DOTNET_ROOT_X64=$env:DOTNET_ROOT=Split-Path (Resolve-Path $Sdk) -Parent
$env:APPDATA = "$root\.local\profile"
$env:DOTNET_CLI_HOME = $env:APPDATA
$env:NUGET_PACKAGES = "$root\.local\packages"
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE = '1'
$env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
$env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'

function Invoke-ProjectSdk {
    & $Sdk @args
    if ($LASTEXITCODE -ne 0) { throw "SDK 失败，退出码 $LASTEXITCODE" }
}
$locked = Get-Content -LiteralPath dependencies.sha256
if ($locked.Count -ne 8) { throw '依赖清单条目数量异常' }
foreach ($entry in $locked) {
    $hash,$file = $entry -split '  ',2
    if ($file -notmatch '^(feed|engine)/[a-zA-Z0-9_.-]+$') { throw "清单路径错误 $file" }
    if ((Get-FileHash -LiteralPath ".local/$file" -Algorithm SHA256).Hash -ne $hash) {
        throw "依赖摘要不匹配 $file"
    }
}
$feed = Get-ChildItem -LiteralPath .local/feed -File -Filter '*.nupkg'
if ($feed.Count -ne 7) { throw '离线源必须仅含锁定的 7 个包' }
Write-Host "SHA-256 OK ($($locked.Count))"
Invoke-ProjectSdk restore CuttingOptimizer.slnx --locked-mode --configfile NuGet.Config
Invoke-ProjectSdk build CuttingOptimizer.slnx -c Release --no-restore
$version = ([xml](Get-Content Directory.Build.props -Raw)).Project.PropertyGroup.Version
$path = Join-Path $root ("artifacts\型材下料优化 $version-" + [guid]::NewGuid().ToString('N').Substring(0,8))
Invoke-ProjectSdk publish src/CuttingOptimizer.Desktop -c Release --no-build --self-contained false -o $path
Invoke-ProjectSdk publish src/CuttingOptimizer.Worker -c Release --no-build --self-contained false -o "$path\worker"
Copy-Item -LiteralPath NOTICE.md -Destination $path
Copy-Item -LiteralPath licenses -Destination "$path\licenses" -Recurse
Copy-Item -LiteralPath dependencies.sha256 -Destination $path
Copy-Item -LiteralPath scripts/Test-Delivery.ps1 -Destination $path
Copy-Item -LiteralPath QUICKSTART.txt -Destination "$path\使用说明.txt"
if (Test-Path -LiteralPath THIRD_PARTY.md) { Copy-Item -LiteralPath THIRD_PARTY.md -Destination $path }
if (Get-ChildItem -LiteralPath $path -File -Recurse | Where-Object Name -Match '^(?:coreclr|hostfxr|hostpolicy|PresentationFramework|Microsoft\.DiaSymReader.*|.*_cor3|System\..*)\.dll$|\.pdb$') {throw '意外的运行库或符号文件'}
Get-ChildItem -LiteralPath $path -File -Recurse | Sort-Object FullName | ForEach-Object {
    "$((Get-FileHash -LiteralPath $_.FullName).Hash)  $([IO.Path]::GetRelativePath($path,$_.FullName))"
} | Set-Content -LiteralPath "$path\files.sha256" -Encoding utf8
Set-Content -LiteralPath artifacts/current.txt -Value $path -Encoding utf8
Write-Host "Desktop bundle $path"


