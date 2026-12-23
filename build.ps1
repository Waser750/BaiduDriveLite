param([switch]$Test,[switch]$Publish)
$ErrorActionPreference='Stop'
Set-Location $PSScriptRoot
$work=Join-Path $PSScriptRoot 'build'
$env:DOTNET_CLI_HOME=$work
$env:DOTNET_NOLOGO='1'
$env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
$env:NUGET_PACKAGES=Join-Path $work 'packages'
$env:NUGET_HTTP_CACHE_PATH=Join-Path $work 'http'
$env:TEMP=$env:TMP=$work
$env:MSBUILDDISABLENODEREUSE='1'
$feed=Join-Path $work 'feed'
[IO.Directory]::CreateDirectory($feed) | Out-Null
$package='microsoft.web.webview2.1.0.4402.50.nupkg'
$path=Join-Path $feed $package
if(!(Test-Path -LiteralPath $path)){
    node -e "fetch('https://api.nuget.org/v3-flatcontainer/microsoft.web.webview2/1.0.4402.50/'+process.argv[1]).then(async r=>{if(!r.ok)throw Error(r.status);require('fs').writeFileSync(process.argv[2],Buffer.from(await r.arrayBuffer()))})" $package $path
    if($LASTEXITCODE){throw 'Nuget download failed'}
}
if((Get-FileHash -LiteralPath $path).Hash -ne 'CE932A5FC2E49A050839434EEC3D31F8FF0B7CB8E2FFCC79CB541B256F4B1F2B'){throw 'Nuget hash mismatch'}
$project=if($Test){'tests\Checks.csproj'}else{'desktop\BaiduDriveLite.csproj'}
$mode=if($Publish){'publish'}else{'build'}
$version=([xml](Get-Content -Raw -LiteralPath "$PSScriptRoot\desktop\BaiduDriveLite.csproj")).Project.PropertyGroup.Version
if($version -notmatch '^\d+\.\d+\.\d+$'){throw 'Invalid app version'}
$output=Join-Path $PSScriptRoot "BaiduDriveLite-$version"
$extra=if($Publish){@('-o',$output)}else{@()}
dotnet $mode $project --artifacts-path "$work\artifacts" -c Release -p:RestoreSources="$feed" -p:NuGetAudit=false -p:UseSharedCompilation=false -p:DebugType=None @extra
if($LASTEXITCODE){exit $LASTEXITCODE}
if($Publish){
    foreach($name in 'LICENSE.txt','NOTICE.txt'){
        Copy-Item -LiteralPath "$work\packages\microsoft.web.webview2\1.0.4402.50\$name" -Destination "$output\WebView2-$name" -Force
    }
}
