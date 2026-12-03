# IP Finder

Windows용 IPv4 검색 및 내 PC IP 변경 프로그램입니다. C# / .NET 10 / WPF로 구현했으며, 디자인 시안 01번 워크스페이스를 적용했습니다.

![IP Finder 실제 WPF 화면 — 예시 데이터](docs/app-preview.png)

## 실행

- **[최신 Setup 다운로드](https://github.com/MUNSEUNGGEON/ip-/releases/latest)**에서 `IpFinder-Setup-버전-win-x64.exe`를 받아 실행하세요. [v1.3.1 Setup 바로 받기](https://github.com/MUNSEUNGGEON/ip-/releases/download/v1.3.1/IpFinder-Setup-1.3.1-win-x64.exe)
- 설치는 현재 사용자 계정에 진행하며 시작 메뉴 바로가기를 만듭니다. 바탕화면 바로가기는 선택할 수 있습니다. Windows 설정 → 앱 → 설치된 앱에서 제거합니다. 제거해도 저장된 프로필은 유지합니다.
- Windows 10/11 x64에서 사용합니다.
- 자체 포함 게시본 `IpFinder.exe`는 .NET을 따로 설치하지 않고 실행할 수 있습니다. 소스 빌드와 프레임워크 종속 게시본에는 각각 .NET 10 SDK와 .NET 10 Desktop Runtime이 필요합니다.
- 조회와 기존 대역 검색은 일반 권한으로 사용할 수 있습니다. 임시 IP 추가와 고정 IP/DHCP 변경은 앱 왼쪽 아래 **관리자 권한으로 실행**을 누르세요.

## IP 검색

### 바탕화면 위젯

![바탕화면 위젯 — 예시 데이터](docs/widget-preview.png)

- 프로그램을 실행하면 312×190 크기의 위젯이 열립니다. 현재 IP와 연결 상태를 15초 간격으로 조회하며, 위젯 자체가 IP 검색이나 네트워크 변경을 자동 실행하지는 않습니다.
- 위쪽 제목을 드래그해 위치를 옮기고 **검색 · IP 설정 열기**를 클릭해 작업 화면을 엽니다. 작업 화면을 닫아도 위젯은 남으며 진행 중인 검색은 계속됩니다.
- `⋯` 메뉴에서 **항상 위에 표시**, **Windows 시작 시 자동 실행**, **위치 초기화**, **IP Finder 완전 종료**를 선택합니다. 자동 실행은 사용자가 켜야 등록됩니다.
- 완전 종료는 기존 검색 취소 및 임시 IP 정리 흐름을 따릅니다. 정리 실패 시 작업 화면에서 다시 정리할 수 있도록 종료를 보류합니다.
- 위치와 선택한 어댑터, 항상 위 표시 여부는 `%LOCALAPPDATA%\IpFinder\widget.json`에 저장합니다. 화면 구성이 바뀌면 가까운 모니터의 작업 영역 안으로 위치를 조정합니다.
- 중복 실행은 같은 Windows 사용자/세션에서 기존 앱에 열기 신호를 전달합니다. 관리자 권한 전환은 기존 앱을 종료한 뒤 새 프로세스로 연결합니다.
- `--open`으로 실행하거나 시작 메뉴의 **IP Finder 검색 및 설정**을 선택하면 작업 화면도 바로 엽니다.

1. 검색할 Ethernet/Wi-Fi 어댑터를 선택합니다.
2. 대역을 CIDR 형식으로 입력합니다. 예: `192.168.0.0/24`.
3. **없는 대역은 임시 IP 자동 추가 · 검색 후 삭제** 옵션을 켜고 검색합니다.
4. 응답/ARP가 확인된 장비만 표시합니다. 내 PC의 기존 주소와 검색용 임시 주소는 제외합니다.
5. 검색 완료, 중지, 오류 및 정상적인 앱 종료 시 앱이 추가한 임시 IP만 삭제합니다. 기존 IP를 사용했다면 삭제하지 않습니다.

예를 들어 내 PC가 `192.168.10.20/24`여도 `192.168.0.0/24`를 입력하면, 필요할 때 선택한 어댑터에 `192.168.0.254/24` 같은 임시 주소를 추가하고 검색합니다. 중복 주소 검사를 통과한 뒤 사용하며, 충돌 시 마지막 호스트 주소부터 최대 16개 후보를 시도합니다. 검색 종료 후 임시 주소는 삭제됩니다.

- 검색은 선택한 소스 IPv4를 지정한 ICMP 및 ARP 방식입니다. 응답이 없다고 장비가 없는 것은 아닙니다. ARP 결과는 Windows ARP 확인 결과이며 캐시나 프록시 ARP의 영향을 받을 수 있습니다.
- `/20`~`/30`, 최대 4,094개 호스트를 지원합니다. 주소는 양끝에서 번갈아 중복 없이 검사합니다. `/24`라면 `.1, .254, .2, .253, …, .127, .128` 순서로 작업에 배정하며, 응답이 돌아오는 순서는 달라질 수 있습니다.
- **동시 검색**은 16/32/64/128개, **ICMP 대기**는 350/700/1500ms 중 선택합니다. 기본값은 기존과 같은 32개/700ms입니다. 실행 중에는 설정이 고정됩니다. 호스트명 조회는 선택 기능입니다.
- 빠른 확인이 필요하면 동시 검색 64개와 ICMP 350ms를 시험할 수 있습니다. 짧은 대기 시간은 느린 장비를 놓칠 수 있고, 높은 동시 검색 수는 장비/네트워크에 따라 효과가 다릅니다. 전체 시간이 일정 비율로 줄어드는 것은 보장하지 않습니다.
- **ARP / MAC 확인**을 끄면 ICMP 응답만 표시합니다. Windows가 관리하는 ARP 추가 대기를 줄일 수 있지만 ICMP를 차단한 장비와 MAC 주소는 확인하지 않습니다. ICMP 대기 설정은 ARP 대기 시간에 적용되지 않습니다.
- 보조 IP 추가는 **같은 물리 네트워크/L2에 있는 다른 IPv4 대역**을 검색하는 용도입니다. VLAN이나 물리적으로 분리된 망을 연결하지 않습니다.
- 기존 주소/게이트웨이/DNS를 의도적으로 교체하지 않습니다. DHCP 상태와 기존 설정 변화를 확인하고 이상이 있으면 임시 IP를 정리하고 검색을 중단합니다.
- 임시 IP 삭제 실패 시 성공으로 표시하지 않으며 **임시 IP 정리** 버튼으로 다시 삭제합니다. 정리가 안 되면 정상 종료도 보류합니다.
- Windows의 중복 주소 검사(DAD)가 꺼진 어댑터에서는 자동 주소 추가를 중단합니다. 기존 Windows 검사 설정을 앱이 임의로 바꾸지 않습니다.
- 작업 관리자 강제 종료, 프로세스 충돌, 정전에서는 `finally`가 실행되지 않을 수 있습니다. 이 경우 임시 주소가 남을 수 있으며 어댑터 재시작 또는 재부팅으로 사라집니다. 임시 주소는 영구 설정으로 저장하지 않습니다.
- 검색 후 보조 IP가 삭제되므로, 발견한 다른 대역의 장비와 계속 통신하려면 별도로 적절한 IP를 설정해야 합니다.

## IP 변경 / 프로필

- 오른쪽 작업 선택에서 **기존 IP 변경** 또는 **IP 추가 (기존 IP 유지)**를 선택합니다.
- **IP 추가**는 IP 주소와 서브넷 마스크만 사용합니다. 기존 IP·DHCP·기본 게이트웨이·DNS를 유지하고 주소를 영구 추가합니다. 검색용 임시 IP와 달리 검색 종료 또는 앱 종료 시 삭제하지 않으며 재부팅 후에도 유지합니다.
- DHCP 어댑터에는 Windows의 DHCP/고정 IP 공존 옵션을 활성화한 후 추가합니다. 이 옵션은 추가 실패 시에도 활성화 상태로 남을 수 있습니다. 지원하지 않는 환경에서는 기존 IP를 교체하지 않고 오류를 표시합니다.
- 이미 PC에 설정된 IP는 다시 추가하지 않습니다. DAD가 꺼져 있거나 주소 중복이 감지되면 중단하고, 추가 후 오류가 발생하면 해당 추가 주소만 정리합니다.
- 선택한 내 PC 어댑터의 고정 IP, 마스크, 게이트웨이, DNS를 적용하거나 IP와 DNS를 DHCP 자동 설정으로 돌립니다.
- **설정 적용**은 기존 고정 IPv4와 기본 게이트웨이를 교체하는 별도 작업입니다. 적용 전에 대상과 변경 내용을 표시합니다.
- 변경 전 설정을 `%LOCALAPPDATA%\IpFinder\backup-*.json`에 저장합니다. 적용에 실패하면 이전 IP/기본 경로/DNS 복원을 시도하고 실패 원인을 표시합니다. 복원은 자동 시도이며 외부 정책/어댑터 제거 등의 상황에서 실패할 수 있습니다.
- 프로필은 `%LOCALAPPDATA%\IpFinder\profiles.json`에 저장합니다. 프로필 불러오기는 입력창만 채우며 실제 변경은 **설정 적용** 시 실행합니다.
- 추가 모드로 저장한 프로필은 다시 불러올 때 추가 모드도 함께 복원합니다. 실제 추가는 **IP 추가**를 눌러야 실행됩니다.
- 검색 결과는 CSV로 내보낼 수 있습니다. 로그 화면은 이번 실행의 작업을 표시합니다.

## 개발 및 검증

```powershell
# 빌드 + 코어 검증 + PowerShell 설정 트랜잭션 모의 검증 + 게시
.\scripts\build.ps1

# .NET 런타임 포함 Windows x64 단일 실행 파일 생성
.\scripts\build.ps1 -SelfContained

# 실제 네트워크 작업 없는 예시 화면
.\src\IpFinder\bin\Release\net10.0-windows\IpFinder.exe --demo
```

- 게시 위치: `artifacts/publish/framework-dependent` 또는 `artifacts/publish/win-x64`.
- Setup 생성에는 Inno Setup 6이 필요합니다. 자체 포함 게시 후 `./scripts/build-installer.ps1`을 실행하면 `artifacts/installer/IpFinder-Setup-버전-win-x64.exe`와 `SHA256SUMS.txt`를 만듭니다. 다른 게시 경로는 `-PublishDirectory`로 지정합니다.
- `scripts/test-installer.ps1 -SetupPath 설치파일경로 -PublishDirectory 게시폴더`는 작업 폴더의 시험 경로에 설치/재설치하고 예시 화면 실행 및 제거를 검사합니다. 기존 설치가 있으면 시험을 중단합니다. 실제 네트워크 설정은 바꾸지 않습니다.
- 버전 배포 시 프로젝트 버전과 `docs/releases/v버전.md`를 갱신한 뒤 `v버전` 태그를 푸시합니다. GitHub Actions가 빌드·자동 검증·설치 시험을 마치면 Setup과 체크섬을 GitHub Releases에 게시합니다.
- 테스트는 NuGet 테스트 프레임워크 없이 실행하는 콘솔 검증입니다. CIDR/설정값 검증, 임시 IP 생성/정리, 응답 없는 주소 제외, 취소, 검색 오류, 정리 오류, 어댑터 상태/소스 선택을 검사합니다.
- `scripts/test-settings.ps1`은 실제 네트워크 명령을 모의 경계로 교체하여 설정 적용, DHCP 전환, DNS 실패 복원, IP 중복 복원을 검증합니다.
- `scripts/test-add-ip.ps1`은 기존 주소 보존, DHCP 공존, 중복 주소/기존 로컬 주소 거부, DAD 비활성화, 게이트웨이 없음, 지원하지 않는 공존 옵션, 명령 실패 시 동작을 모의 검증합니다.
- `--demo --capture 절대경로.png`는 실제 WPF 화면을 이미지로 저장하고 종료합니다. 필터, DHCP 입력 모드, 화면 전환도 검사합니다.
- `--diagnose 결과.json`은 어댑터 조회와 루프백 ICMP만 검사하며 설정을 변경하지 않습니다.
- `--demo --widget --capture 절대경로.png`는 예시 위젯을 열고 작업 화면 열기/숨김/재열기/종료를 검증한 뒤 이미지를 저장합니다. 사용자 설정과 자동 실행은 변경하지 않습니다.
- `--instance-check 결과.json`은 무작위 이름의 검증용 잠금/파이프에서 중복 실행 차단 및 열기 신호를 검증합니다. 실행 중인 일반 앱에는 연결하지 않습니다.
- 실제 NIC에 임시 IP를 추가/삭제하는 시험과 실제 고정 IP/DHCP 전환 시험은 별도 시험망에서 확인해야 합니다. 자동 검증은 실제 NIC 변경 성공을 보장하지 않습니다.

## 구성

| 경로 | 내용 |
| --- | --- |
| `src/IpFinder` | WPF UI, Windows IP Helper API, 설정 적용 |
| `src/IpFinder.Core` | IPv4 모델, 검색 수명/정리 흐름 |
| `tests/IpFinder.Tests` | 코어 자동 검증 |
| `scripts` | 빌드 및 설정 트랜잭션 검증 |
| `design-mockups` | 비교 이미지 및 10개 HTML/PNG 시안 |

## 사용한 Windows API

- [AddIPAddress / 임시 IPv4 추가](https://learn.microsoft.com/en-us/windows/win32/api/iphlpapi/nf-iphlpapi-addipaddress)
- [DeleteIPAddress / 추가한 주소 삭제](https://learn.microsoft.com/en-us/windows/win32/api/iphlpapi/nf-iphlpapi-deleteipaddress)
- [IcmpSendEcho2Ex / 소스 주소 지정](https://learn.microsoft.com/en-us/windows/win32/api/icmpapi/nf-icmpapi-icmpsendecho2ex)
- [SendARP](https://learn.microsoft.com/en-us/windows/win32/api/iphlpapi/nf-iphlpapi-sendarp)
