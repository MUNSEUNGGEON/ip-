param([Parameter(Mandatory)][string]$SetupPath, [Parameter(Mandatory)][string]$PublishDirectory)
$ErrorActionPreference = 'Stop'
$projectRoot = [IO.Path]::GetFullPath((Split-Path -Parent $PSScriptRoot))
$SetupPath = [IO.Path]::GetFullPath($SetupPath)
$PublishDirectory = [IO.Path]::GetFullPath($PublishDirectory)
$testRoot = [IO.Path]::GetFullPath((Join-Path $projectRoot 'artifacts/install-smoke'))
if (-not $testRoot.StartsWith($projectRoot + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) { throw '설치 시험 경로가 작업 폴더 밖입니다.' }
$key = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\{B80255CF-9467-4CEC-A27D-81F118C2B563}_is1'
if (Test-Path -LiteralPath $key) { throw 'IP Finder가 이미 설치되어 있어 기존 설치를 보호하기 위해 설치 시험을 중단했습니다.' }
$runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$runName = 'IpFinderDesktopWidget'
function Get-WidgetStartupValue {
    $entry = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey('Software\Microsoft\Windows\CurrentVersion\Run')
    try { if ($entry) { return $entry.GetValue($runName) } }
    finally { if ($entry) { $entry.Dispose() } }
}
if ($null -ne (Get-WidgetStartupValue)) { throw '기존 위젯 자동 실행 설정을 보호하기 위해 설치 시험을 중단했습니다.' }
New-Item -ItemType Directory -Path $testRoot -Force | Out-Null
$target = Join-Path $testRoot ('app-' + [guid]::NewGuid().ToString('N'))
$installed = Join-Path $target 'IpFinder.exe'
$uninstaller = Join-Path $target 'unins000.exe'
try {
    foreach ($pass in 1..2) {
        $log = Join-Path $testRoot "setup-$pass.log"
        $tasks = if ($pass -eq 2) { '/TASKS=startup' } else { '/TASKS=' }
        $process = Start-Process -FilePath $SetupPath -ArgumentList @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART','/SP-','/NOICONS',$tasks,('/DIR="' + $target + '"'),('/LOG="' + $log + '"')) -Wait -PassThru -WindowStyle Hidden
        if ($process.ExitCode -ne 0) { throw "설치 시험 실패 ($pass): $($process.ExitCode)" }
        if (-not (Test-Path -LiteralPath $installed) -or -not (Test-Path -LiteralPath $key)) { throw '실행 파일 또는 제거 등록이 없습니다.' }
        if ((Get-FileHash -LiteralPath $installed).Hash -ne (Get-FileHash -LiteralPath (Join-Path $PublishDirectory 'IpFinder.exe')).Hash) { throw '설치된 실행 파일이 배포본과 다릅니다.' }
        $startup = Get-WidgetStartupValue
        if ($pass -eq 1 -and $null -ne $startup) { throw '선택하지 않은 자동 실행이 등록되었습니다.' }
        if ($pass -eq 2 -and ($startup -ne ('"' + $installed + '" --widget'))) { throw '선택한 위젯 자동 실행이 올바르게 등록되지 않았습니다.' }
        Write-Host "PASS setup install/reinstall: $pass"
    }
    $preview = Join-Path $testRoot 'installed-preview.png'
    $app = Start-Process -FilePath $installed -ArgumentList @('--demo','--capture',('"' + $preview + '"')) -Wait -PassThru -WindowStyle Hidden
    if ($app.ExitCode -ne 0 -or -not (Test-Path -LiteralPath $preview)) { throw '설치된 앱의 화면 검증 실패' }
    Write-Host 'PASS installed WPF app demo (no network changes)'
    $widgetPreview = Join-Path $testRoot 'installed-widget-preview.png'
    $widget = Start-Process -FilePath $installed -ArgumentList @('--demo','--widget','--capture',('"' + $widgetPreview + '"')) -Wait -PassThru -WindowStyle Hidden
    if ($widget.ExitCode -ne 0 -or -not (Test-Path -LiteralPath $widgetPreview)) { throw '설치된 위젯의 실행 / 검색 창 숨김 / 재열기 검증 실패' }
    Write-Host 'PASS installed desktop widget lifecycle (no network or startup changes)'
} finally {
    if (Test-Path -LiteralPath $uninstaller) {
        $uninstallLog = Join-Path $testRoot 'uninstall.log'
        $remove = Start-Process -FilePath $uninstaller -ArgumentList @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART',('/LOG="' + $uninstallLog + '"')) -Wait -PassThru -WindowStyle Hidden
        if ($remove.ExitCode -ne 0) { throw "제거 시험 실패: $($remove.ExitCode)" }
        if ((Test-Path -LiteralPath $installed) -or (Test-Path -LiteralPath $key)) { throw '제거 후 앱 또는 제거 등록이 남아 있습니다.' }
        if ($null -ne (Get-WidgetStartupValue)) { throw '제거 후 위젯 자동 실행이 남아 있습니다.' }
        Write-Host 'PASS setup uninstall'
    }
}
