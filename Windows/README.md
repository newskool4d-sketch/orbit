# Orbit Windows 시험판

2026-12-08 시험판에서는 Orbit에서 Google Tasks 할 일과 Google 캘린더 일정을 직접 추가할 수 있습니다. 일정 추가는 일정 쓰기 권한에 동의한 연결에서만 동작하므로, 이전 버전에서 연결한 계정은 설정에서 한 번 다시 연결해야 합니다. 관리 중인 캘린더가 둘 이상이면 일정을 넣을 캘린더를 고를 수 있습니다. 최소화된 패널이 다시 열리지 않던 문제도 고쳤습니다. [Windows 검증 기록](VERIFICATION.md)

2026-11-29 시험판에서는 화면을 글래스 디자인으로 바꾸고 테마를 Midnight·Dusk·Pearl·Sky 네 가지로 구성했습니다. 캘린더 탭에 캘린더 종류 선택 상자를, 설정에 토글 스위치를 추가했습니다. 이전에 Moss를 쓰던 설정은 Midnight로 표시됩니다. [Windows 검증 기록](VERIFICATION.md)

2026.11.28-2부터 자동 업데이트를 지원합니다. 최초 ZIP을 전용 폴더에 풀고 평소 사용하던 EXE 또는 바로가기로 실행하세요. 앱은 시작할 때와 이후 6시간마다 새 Windows 시험판을 검색합니다. 검증한 파일은 사용자 프로필에 내려받고 다음 실행 때 적용합니다. 설정 → 앱 업데이트에서 지금 확인, 자동 다운로드 끄기, 업데이트 후 재시작을 선택할 수 있습니다. 첫 실행에 실패하면 기존 바로가기를 다시 여세요.

2026-11-28 시험판에서는 Google 연결 해제 후 자격증명 정리, D-day 동시 저장, 설정 복구, 폴더 변경 중 새로고침, Codex·Claude 최근 작업 목록과 일정 캐시 표시를 수정했습니다. [Windows 검증 기록](VERIFICATION.md)

2026-11-02 안정성 개선: 설정의 null 경로 처리, 저장 실패 시 기존 설정 보존, Claude 개별 기록 실패 격리를 보완했습니다. [검토·개선 기록](../docs/plans/2026-11-02-windows-review.md)과 [검증 기록](VERIFICATION.md)을 확인하세요.

2026-10-26 변경을 Windows에서 이어서 검증할 때는 [작업 인계 문서](../docs/plans/2026-10-26-windows-handoff.md)의 환경 확인 → 빌드·전체 gate → 실제 화면 → 패키지·설치 → 릴리스 순서를 따르세요. 아래의 2026-09-17 결과는 과거 검증이며 현재 변경의 통과를 의미하지 않습니다.

Windows 11 x64에서 원본 Orbit UI를 실행하는 WPF/WebView2 호스트입니다. 2026-09-17 현재 이 PC에서 빌드·설치본 교체·D-day와 글자 크기 복원·배율 상당 렌더링을 검증했습니다. 전체 판정은 PARTIAL이며 세부 근거는 [VERIFICATION.md](VERIFICATION.md)를 확인하세요.

## 실행
1. artifacts의 Orbit.Windows-날짜.zip을 원하는 폴더에 모두 압축 해제합니다.
2. 폴더 안의 Orbit.Windows.exe를 실행합니다. DLL과 Resources 폴더를 함께 유지하세요.
3. 알림 영역의 Orbit 아이콘으로 창을 열고 닫습니다. 오른쪽 클릭 → 종료로 끝냅니다.
4. 설정에서 Drive, Obsidian, Codex, Claude 폴더를 확인합니다. 자동 검색이 모호하면 직접 선택합니다.

.NET 런타임을 포함하므로 별도 .NET 설치는 필요하지 않습니다. Microsoft Edge WebView2 Runtime은 필요하며 자동 설치하지 않습니다. 관리자 권한·시작프로그램 등록은 사용하지 않습니다. 코드 서명 및 설치 프로그램은 포함하지 않은 로컬 시험판입니다.

## 구현 범위
- WPF 창, 알림 영역, 단일 인스턴스, 고정/숨김, WebView2 UI, 네 테마, 세 단계 글자 크기, Ctrl K.
- Google 연결 없이 사용하는 중요 날짜(D-day) 직접 등록, 편집, 중요 표시, 보관, 삭제와 로컬 저장.
- Drive/Obsidian 파일 메타데이터, Claude Code 로컬 기록, Codex SQLite 최근 작업의 제한된 읽기.
- Codex/Claude 설치 앱 열기. 기존 대화의 정확한 재개 및 같은 프로젝트 새 작업 생성은 구현하지 않았으며 카드에 작업 직접 선택을 안내합니다.
- Google OAuth PKCE, Calendar 조회·일정 추가(관리 중인 캘린더 선택, 기본값은 기본 캘린더), Tasks 조회·추가(기본 목록)·완료·다시 열기 코드. 인증 정보는 Windows Credential Manager에 보관합니다.
- Tasks 처리 중·결과 불명 상태의 중복 조작 차단과 오류 표시.

Google 실제 계정 연동은 사용자 보고로만 확인했습니다(검증 기록의 2026-12-08 절). 클라이언트 파일 가져오기만으로 실제 API 검증이 완료되지는 않습니다.

## Google 설정
Google Cloud 프로젝트에서 Calendar API와 Tasks API 및 OAuth 동의 화면을 준비하고 Desktop 유형 OAuth 클라이언트 JSON을 발급받습니다. 설정에서 JSON을 가져오고 연결을 누른 뒤 시스템 브라우저에서 동의합니다. Calendar 읽기, 본인 소유 캘린더의 일정 쓰기(`calendar.events.owned`, 선택), Tasks 권한을 요청합니다. 일정 추가 기능 이전에 연결했거나 일정 쓰기를 허용하지 않은 연결은 조회만 동작하며, 설정에서 다시 연결하면 일정 추가를 쓸 수 있습니다. JSON 내용이나 토큰을 채팅에 붙이지 마세요.

실제 Tasks 완료·다시 열기 검증은 사용자가 지정한 시험 항목으로만 수행합니다. 연결 해제는 Orbit의 저장 자격증명을 제거하며 Google 계정 전체 권한 철회는 Google 계정 설정에서 별도로 관리합니다.

## 저장 위치와 제한
- 설정: %LOCALAPPDATA%/Orbit/settings.json
- 중요 날짜: %LOCALAPPDATA%/Orbit/ddays.json
- WebView2 프로필: %LOCALAPPDATA%/Orbit/WebView2 (InPrivate 사용)
- 자격증명: 현재 Windows 사용자의 Orbit.Windows/v1/ 접두사 항목
- 개발 SDK·캐시: %LOCALAPPDATA%/OrbitDevelopment (배포판 실행에 불필요)

현재 Codex 읽기는 Windows PC에서 읽기 전용 검사(쓰기 I/O 0, DB/WAL/SHM 해시 불변)를 통과한 winsqlite3 3.51.1·3.53.4에 한정됩니다. 다른 버전은 읽기를 중단하고 오류 상태를 표시합니다. WAL이 있고 SHM이 없는 경우도 읽지 않습니다. 스캔은 깊이·항목 수·시간을 제한하므로 모든 기록을 보여 주지는 않습니다. 100·125·150·200% 상당 렌더링 40조합과 Resume 처리 함수는 통과했으며, 실제 디스플레이 설정 전환·물리적 절전·다중 모니터 배치는 추가 수동 검증이 필요합니다.

앱을 종료한 뒤 배포 폴더를 삭제하면 실행 파일을 제거할 수 있습니다. 설정·자격증명은 자동 삭제하지 않습니다. 원본 macOS Sources와 build.sh는 유지했습니다. 공용 UI 변경의 macOS 실제 실행은 미검증입니다.

## 개발
Windows/scripts/build.ps1: 잠금 파일 기반 복원 및 Release 빌드.
Windows/scripts/test.ps1 -NativeUi -Credential: JS, 네이티브, 합성 WAL, WebView2 및 별도 시험 자격증명 검증.
Windows/scripts/test.ps1 -SourceOnly: 공용 UI 로직과 현재 C# D-day 저장소·브리지 정책을 시험합니다. C# 단독 시험에는 .NET 10 기반 PowerShell이 필요하며 WPF 앱 전체 빌드를 대체하지 않습니다. 네이티브 시험은 소스보다 오래된 실행 파일을 거부합니다.
Windows/scripts/package.ps1: self-contained ZIP 생성 및 배포 실행 파일 검사.

배포용 ZIP을 만들 때는 `./Windows/scripts/package.ps1 -ReleaseTag windows-YYYY.MM.DD-N`으로 GitHub에 게시할 태그를 지정하세요. 패키지 검사는 격리된 구버전에서 ZIP을 적용하고 새 EXE의 자체 시험과 이전 버전 복귀 조건을 검증합니다.

SDK 10.0.400과 WebView2 SDK 1.0.4191.47을 고정했습니다. 개발 스크립트는 SDK 최초 실행 인증서 생성을 비활성화합니다. 업데이트와 배포는 별도 작업입니다.
