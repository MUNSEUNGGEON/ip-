param([string]$PublishDirectory, [string]$OutputDirectory, [string]$CompilerPath)
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
if (-not $PublishDirectory) { $PublishDirectory = Join-Path $projectRoot 'artifacts/publish/win-x64' }
if (-not $OutputDirectory) { $OutputDirectory = Join-Path $projectRoot 'artifacts/installer' }
$PublishDirectory = [IO.Path]::GetFullPath($PublishDirectory)
$OutputDirectory = [IO.Path]::GetFullPath($OutputDirectory)
[xml]$project = Get-Content -LiteralPath (Join-Path $projectRoot 'src/IpFinder/IpFinder.csproj') -Raw
$version = [string]$project.Project.PropertyGroup.Version
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw '프로젝트 배포 버전을 확인하세요.' }
$binary = Join-Path $PublishDirectory 'IpFinder.exe'
if (-not (Test-Path -LiteralPath $binary)) { throw "자체 포함 게시본이 없습니다: $binary" }
if ((Get-Item -LiteralPath $binary).VersionInfo.ProductVersion -notlike "$version*") { throw '실행 파일과 프로젝트 버전이 다릅니다. 먼저 새 버전을 게시하세요.' }
if (-not $CompilerPath) {
    $candidates = @(
        (Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6/ISCC.exe'),
        (Join-Path $env:ProgramFiles 'Inno Setup 6/ISCC.exe'),
        (Join-Path $env:LOCALAPPDATA 'Programs/Inno Setup 6/ISCC.exe')
    )
    $CompilerPath = $candidates | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
}
if (-not $CompilerPath -or -not (Test-Path -LiteralPath $CompilerPath)) { throw 'Inno Setup 6의 ISCC.exe가 필요합니다. -CompilerPath로 지정할 수 있습니다.' }
New-Item -ItemType Directory -Path $OutputDirectory -Force | Out-Null
& $CompilerPath "/DAppVersion=$version" "/DSourceDir=$PublishDirectory" "/DOutputDir=$OutputDirectory" (Join-Path $projectRoot 'installer/IpFinder.iss')
if ($LASTEXITCODE -ne 0) { throw 'Setup 컴파일에 실패했습니다.' }
$setup = Join-Path $OutputDirectory "IpFinder-Setup-$version-win-x64.exe"
if (-not (Test-Path -LiteralPath $setup)) { throw 'Setup 결과 파일이 없습니다.' }
$hash = (Get-FileHash -LiteralPath $setup -Algorithm SHA256).Hash.ToLowerInvariant()
[IO.File]::WriteAllText((Join-Path $OutputDirectory 'SHA256SUMS.txt'), "$hash  $([IO.Path]::GetFileName($setup))`n", [Text.UTF8Encoding]::new($false))
Write-Host "Setup ready: $setup"
