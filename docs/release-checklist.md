# 배포 점검표

테스트 버전 패키지를 만들어 외부에 전달하기 전에 확인할 항목입니다. `build/publish.ps1`이 자동으로 확인하는 항목과 사람이 확인해야 하는 항목을 나눴습니다.

## 1. 배포 전에 정할 것 (처음 한 번)

| 항목 | 상태 | 관련 |
|---|---|---|
| `legal/test-terms.ko.txt`, `legal/test-terms.en.txt`를 법무 검토를 거친 약관으로 교체하고 첫 줄의 초안 표시 삭제 | | C35 |
| 정식 판매(`-Channel release`) 전: 판매용 약관 `legal/terms.ko.txt`, `legal/terms.en.txt` 작성. 정식 빌드는 테스트 약관을 쓰지 않으며, 이 파일이 없으면 패키지를 만들지 않습니다 | | C35 |
| 정식 판매 전: `vvlic keygen`으로 키를 만들고 공개키를 `ProductLicenseKey.PublicKeyPem`에 넣음. 개인키와 발급 기록(ledger)은 저장소 밖에 보관하고 따로 백업. 키가 없으면 정식 빌드는 라이선스를 확인하지 못해 항상 무료판입니다 ([라이선스 판매 절차](08-license-sales.md)) | | C14 |
| 정식 판매 전: 구입 안내 주소(`-PurchaseUrl`). 무료판 제한에 걸릴 때 화면과 `vv`가 이 주소를 안내합니다 | | |
| 오픈소스 고지(`THIRD-PARTY-NOTICES.txt`)와 `licenses/` 법무 확인. 특히 OpenCascade(LGPL-2.1, 예외 조항)를 포함하는 CAD 변환기 | | C34 |
| Mitsubishi 이용 약관 검토. 결과가 나오기 전이면 `-SkipMx`로 MX 대체 DLL을 빼고 배포 | | C36 |
| 문제 보고 접수 창구(메일 주소 또는 양식 주소) | | C09 |
| 테스트 기간(기본 90일)과 만료 후 동작(현재: 열기와 저장 가능, 시뮬레이션 불가) | | C07 |
| 영어 화면 문구(`src/VirtualVision.Infrastructure/Localization/en.json`)와 영어 문서(`docs/en/`) 검수 | | C24, C26 |

## 2. 패키지 만들기

빌드 PC 요건: .NET 10 SDK, Python 3.10 이상(문서 변환과 CAD 변환기 번들용, `markdown` 패키지가 있으면 문서를 HTML로 변환), MX 대체 DLL을 새로 빌드할 때만 Visual Studio C++와 ATL.

1. CAD 변환기 환경을 준비합니다. `vv cad setup`이 만든 폴더(`%AppData%\VirtualVision\cad-python`)를 그대로 쓸 수 있습니다.
2. 커밋되지 않은 변경이 없는지 확인합니다. 있으면 패키지 버전과 커밋이 어긋납니다.
3. 실행합니다.

```bash
powershell -ExecutionPolicy Bypass -File build/publish.ps1 -CadPython "%AppData%\VirtualVision\cad-python\Scripts\python.exe" -SupportContact "문제 보고를 받을 주소"
```

| 옵션 | 내용 |
|---|---|
| `-TestDays 90` / `-TestExpires 2027-02-28` | 사용 기한 |
| `-BuildNumber N` | 빌드 번호. 기본은 커밋 수 |
| `-UpdateUrl https://...` | 새 버전 확인 주소. JSON `{ "latest": "0.1.0-test.42", "download": "https://...", "notes": "..." }`을 이 주소에 올립니다 |
| `-Channel release` | 정식 버전. 사용 기한이 없고, 라이선스가 없으면 무료판으로 실행 |
| `-PurchaseUrl https://...` | 라이선스 구입 안내 주소(웹 페이지 또는 메일). 정식 버전에서 무료판 제한에 걸릴 때 표시 |
| `-Installer` | MSI 설치 프로그램도 만듭니다 (Program Files, 시작 메뉴, `.vvproj` 연결, `%ProgramData%\VirtualVision`을 관리자만 쓸 수 있게, 제거 시 MX 등록 해제). WiX SDK를 nuget.org에서 받습니다 |
| `-SkipMx` | MX 대체 DLL 제외 |
| `-SkipCad` | CAD 변환기 제외. 테스트 사용자가 STEP을 열려면 Python과 `vv cad setup`이 필요해짐 |
| `-AllowDraftTerms` | 약관이 초안이어도 진행. **내부 확인용 패키지에만** 사용 |

결과: `artifacts/publish/VirtualVision-<버전>/`과 같은 이름의 zip.

## 3. 스크립트가 자동으로 확인하는 것

- 약관이 초안이 아님 (`-AllowDraftTerms`가 없을 때)
- 앱과 `vv`가 .NET 없이 실행되도록 런타임 포함 게시
- 번들한 CAD 변환기로 STEP 파일을 실제로 변환
- 패키지 안의 `vv.exe`로 플러그인 7개 로드, 샘플 시나리오 3사이클 실행, `vv cad inspect`로 STEP 치수 확인
- 정식 버전은 샘플 실행 대신, 라이선스 없이 `vv run`이 무료판 제한으로 거부되는지(종료 코드 2) 확인
- 오픈소스 고지 생성과 라이선스 파일 복사

## 4. 사람이 확인할 것

깨끗한 PC나 가상 머신(.NET, Python, MX Component가 없는 Windows 10/11)에서 확인합니다.

| 항목 | 확인 |
|---|---|
| zip을 풀고 `VirtualVision.exe` 실행. SmartScreen 경고가 나오면 릴리스 노트의 안내대로 실행되는지 | |
| 첫 실행에 약관이 나오고, 동의하지 않으면 종료, 동의하면 시작 화면 | |
| 한국어 Windows에서 한국어, 영어 Windows에서 영어. 도움말 > 언어로 바꾼 뒤 다시 시작하면 적용 | |
| 시작 화면에서 샘플 `line-a` 열기 → 수동 모드 시작 → 카메라 트리거 → 자동 모드에서 시나리오 실행, 완료 | |
| CAD 불러오기로 STEP 파일 배치 (변환기 설치 안내 없이 열림) | |
| 도움말 > 사용 안내서, 릴리스 노트, 오픈소스 고지가 열림 | |
| 도움말 > VirtualVision 정보에 버전, 사용 기한, 문제 보고 주소가 맞게 표시 | |
| 도움말 > 문제 보고 → 진단 정보 zip이 만들어지고 탐색기에서 선택됨 | |
| `vv mx install` → MX Component 샘플 연결 → `vv mx uninstall` 후 레지스트리가 원래대로 (MX 포함 시) | |
| MSI로 설치 → 시작 메뉴로 실행 → `.vvproj` 더블클릭으로 열림 → 일반 사용자 계정으로 `%ProgramData%\VirtualVision`에 쓸 수 없음 → 제거 후 Program Files 폴더와 MX 등록이 남지 않음 (`-Installer`로 만든 경우) | |
| PC 날짜를 사용 기한 다음 날로 바꾸면 경고 후 시뮬레이션이 실행되지 않음 (확인 후 날짜 원복) | |
| 정식 버전: 제목 표시줄에 "무료판", 장비 6대 프로젝트는 실행이 거부되고 구입 주소가 나옴, 평가판 라이선스를 설치하고 다시 시작하면 `vv run`과 `vv mx install`이 됨 | |

## 5. 전달

- zip과 함께 릴리스 노트(`docs/ko/release-notes.html`)를 안내합니다.
- 전달한 버전, 날짜, 받은 사람을 기록합니다. 문제 보고의 진단 정보에 있는 버전과 대조할 때 씁니다.
