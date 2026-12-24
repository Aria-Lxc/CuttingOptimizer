$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
$dir=Join-Path $root '.local/feed'
New-Item -ItemType Directory -Force $dir | Out-Null
foreach($line in Get-Content (Join-Path $root 'dependencies.sha256')){
    if($line -notmatch '^([A-F0-9]{64})  feed/([a-z0-9.-]+?)\.(\d+\.\d+\.\d+)\.nupkg$'){continue}
    $hash,$id,$version=$Matches[1],$Matches[2],$Matches[3]
    $name="$id.$version.nupkg"
    $path=Join-Path $dir $name
    if(!(Test-Path $path)){
        $tmp="$path.$([guid]::NewGuid()).tmp"
        Invoke-WebRequest "https://api.nuget.org/v3-flatcontainer/$id/$version/$name" -OutFile $tmp
        if((Get-FileHash $tmp).Hash -ne $hash){throw "Unexpected package $name"}
        Move-Item -LiteralPath $tmp -Destination $path
    }
    if((Get-FileHash $path).Hash -ne $hash){throw "Unexpected package $name"}
    Write-Output "OK $name"
}

