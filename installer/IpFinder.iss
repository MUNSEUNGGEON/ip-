#ifndef AppVersion
  #error AppVersion is required
#endif
#ifndef SourceDir
  #error SourceDir is required
#endif
#ifndef OutputDir
  #error OutputDir is required
#endif
[Setup]
AppId={{B80255CF-9467-4CEC-A27D-81F118C2B563}
AppName=IP Finder
AppVersion={#AppVersion}
AppVerName=IP Finder {#AppVersion}
AppPublisher=MUNSEUNGGEON
AppPublisherURL=https://github.com/MUNSEUNGGEON/ip-
AppSupportURL=https://github.com/MUNSEUNGGEON/ip-/issues
AppUpdatesURL=https://github.com/MUNSEUNGGEON/ip-/releases/latest
DefaultDirName={localappdata}\Programs\IP Finder
DefaultGroupName=IP Finder
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
OutputDir={#OutputDir}
OutputBaseFilename=IpFinder-Setup-{#AppVersion}-win-x64
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
UninstallDisplayIcon={app}\IpFinder.exe
CloseApplications=yes
RestartApplications=no
SetupLogging=yes
VersionInfoVersion={#AppVersion}
[Languages]
Name: "korean"; MessagesFile: "compiler:Languages\Korean.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"
[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked
Name: "startup"; Description: "Windows 시작 시 바탕화면 위젯 자동 실행"; GroupDescription: "위젯 설정:"; Flags: unchecked
[Files]
Source: "{#SourceDir}\IpFinder.exe"; DestDir: "{app}"; Flags: ignoreversion
[Icons]
Name: "{group}\IP Finder"; Filename: "{app}\IpFinder.exe"
Name: "{group}\IP Finder 검색 및 설정"; Filename: "{app}\IpFinder.exe"; Parameters: "--open"
Name: "{autodesktop}\IP Finder"; Filename: "{app}\IpFinder.exe"; Tasks: desktopicon
[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "IpFinderDesktopWidget"; ValueData: """{app}\IpFinder.exe"" --widget"; Tasks: startup
[Run]
Filename: "{app}\IpFinder.exe"; Description: "{cm:LaunchProgram,IP Finder}"; Flags: nowait postinstall skipifsilent
[UninstallRun]
Filename: "{app}\IpFinder.exe"; Parameters: "--remove-startup"; Flags: runhidden waituntilterminated; RunOnceId: "RemoveWidgetStartup"
