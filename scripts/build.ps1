param([switch]$SelfContained)
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
Push-Location $projectRoot
try {
    $env:DOTNET_CLI_HOME = Join-Path $projectRoot '.dotnet'
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    $env:MSBuildEnableWorkloadResolver = 'false'
    dotnet build src/IpFinder/IpFinder.csproj -c Release -p:NuGetAudit=false
    if ($LASTEXITCODE -ne 0) { throw '빌드 실패' }
    dotnet run --project tests/IpFinder.Tests/IpFinder.Tests.csproj -c Release -p:NuGetAudit=false
    if ($LASTEXITCODE -ne 0) { throw '테스트 실패' }
    & (Join-Path $PSScriptRoot 'test-settings.ps1')
    & (Join-Path $PSScriptRoot 'test-add-ip.ps1')
    & (Join-Path $PSScriptRoot 'test-delete-ip.ps1')
    if ($SelfContained) {
        dotnet publish src/IpFinder/IpFinder.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:NuGetAudit=false -o artifacts/publish/win-x64
    } else {
        dotnet publish src/IpFinder/IpFinder.csproj -c Release --self-contained false -p:NuGetAudit=false -o artifacts/publish/framework-dependent
    }
    if ($LASTEXITCODE -ne 0) { throw '게시 실패' }
} finally { Pop-Location }
