# 사용 안내서

## 1. 설치와 빌드

### 테스트 버전 패키지

받은 `VirtualVision-<버전>.zip`의 압축을 원하는 폴더에 풀고 `VirtualVision.exe`를 실행합니다. .NET이나 Python을 따로 설치할 필요가 없습니다. 필요 환경은 64비트 Windows 10 이상입니다.

1. 처음 실행하면 테스트 버전 이용 약관이 나옵니다. 읽고 동의해야 시작됩니다.
2. 시작 화면에서 샘플 프로젝트(`line-a`)를 열어 둘러보거나 **새로 만들기**로 빈 화면에서 시작합니다.
3. 화면 언어는 Windows 표시 언어를 따릅니다(한국어 Windows는 한국어, 그 밖에는 영어). **도움말 > 언어**에서 바꾸고 다시 시작하면 적용됩니다.

테스트 버전에는 사용 기한이 있습니다. 기한 2주 전부터 화면 위쪽에 남은 날짜가 표시되고, 기한이 지나면 프로젝트를 열고 저장할 수는 있지만 시뮬레이션은 실행되지 않습니다. 기한은 **도움말 > VirtualVision 정보**에서 확인합니다.

### 무료판과 유료판 (정식 버전)

정식 버전은 라이선스 없이 **무료판**으로 실행되며 기한이 없습니다. 라이선스를 설치하면 제한이 풀립니다. 테스트 버전과 직접 빌드한 버전에는 이 제한이 없습니다.

| 기능 | 무료판 | 유료판 (Pro, 평가판 라이선스) |
|---|---|---|
| 화면에서 설계, 수동 조작, 시나리오 실행 | ○ | ○ |
| 한 번에 실행하는 장비 | 5대까지 | 제한 없음 |
| Modbus TCP, 미쓰비시 MC, 텍스트 TCP 연결 | ○ | ○ |
| gRPC 외부 프로그램 동시 연결 | 1개 | 제한 없음 |
| STEP, IGES 가져오기 | ○ | ○ |
| 화면 없이 실행 (`vv run`, `vv soak`, `vv serve`): 자동 회귀 테스트, CI | ✗ | ○ |
| MX Component 프로그램 연결 (실행 중 자동 연결, `vv mx install`) | ✗ | ○ |

라이선스를 받는 순서:

1. **도움말 > VirtualVision 정보**에서 **PC ID 복사**를 누르거나 `vv license id`로 PC ID를 확인합니다. 라이선스는 이 PC에만 적용됩니다.
2. 구입하거나 평가판을 신청할 때 PC ID를 함께 보냅니다. 평가판 라이선스는 30일 동안 모든 기능을 쓸 수 있고, 끝나면 무료판으로 돌아갑니다.
3. 받은 `.vvlic` 파일을 **도움말 > 라이선스 설치**나 `vv license install <파일>`로 설치하고 다시 시작합니다.

구입한 라이선스는 기한 없이 쓸 수 있고, 구입 후 1년 동안 나온 버전까지 적용됩니다. 그 뒤에 나온 버전은 무료판으로 실행되므로 업데이트 기간을 연장하거나 기간 안에 나온 버전을 계속 쓰면 됩니다. 현재 에디션과 제한은 `vv license status`나 **도움말 > VirtualVision 정보**에서 확인합니다.

### 소스에서 빌드

필요 환경: Windows, .NET 10 SDK (또는 VS2026). 빌드하면 플러그인이 `artifacts/plugins/`에 만들어지고 실행 파일 옆 `plugins/`로 복사됩니다.

```bash
dotnet build VirtualVision.sln
```

테스트 버전 패키지는 `build/publish.ps1`로 만듭니다. 절차는 [배포 점검표](release-checklist.md)를 참고하세요.

## 2. 화면 사용법

```text
┌ 파일 · 실행 취소 · [설계|수동|자동] · ▶ 시작 ■ 정지 · 시간/배속 · SimTime ──────┐
│ 팔레트        │ [2D 배치] [3D 뷰] [시나리오]              │ 속성              │
│ 배치된 디바이스 │                                         │ 위치, 상태, 수동 조작 │
├──────────────┴─────────────────────────────────────────┴──────────────────┤
│ [택타임] [로그] [통신 트레이스] [알람] [외부 프로그램]                          │
└────────────────────────────────────────────────────────────────────────────┘
```

### 설계 모드

배치는 2D 배치와 3D 뷰 어디서나 바꿀 수 있습니다. 두 화면은 같은 데이터를 쓰므로 한쪽에서 옮기면 다른 쪽도 바뀌고, 모든 변경은 실행 취소할 수 있으며 프로젝트에 저장됩니다. 편집은 설계 모드에서만 되고, 실행 중에는 잠깁니다.

| 조작 | 2D 배치 | 3D 뷰 |
|---|---|---|
| 디바이스 추가 | 팔레트에서 끌어다 놓기, 또는 클릭 | (2D와 같음) |
| 선택 | 클릭, Ctrl+클릭(추가), 빈 곳 드래그(범위), 왼쪽 목록 | 왼쪽 클릭, Ctrl+클릭(추가), 빈 곳 클릭(해제) |
| 이동 | 드래그 (50mm 격자, Alt로 해제), 방향키 | 선택한 장비를 왼쪽 드래그 (바닥면을 따라 이동, 50mm 격자, Alt로 해제), 방향키 |
| 방향키 이동량 | 50mm, Shift 10mm, Ctrl 1mm. 위 방향키는 +Y | 2D와 같은 이동량. 방향은 **화면 기준**: 위 방향키는 화면 안쪽(멀어지는 쪽), 오른쪽은 화면 오른쪽. 실제로는 그 방향에 가장 가까운 X 또는 Y축으로 움직이며, 어느 축으로 몇 mm 움직였는지 왼쪽 위에 표시 |
| 회전 | 선택한 장비 앞(+X)의 ● 핸들 드래그 (15° 단위, Alt로 1°), R (15°), Shift+R (-15°) | R (15°), Shift+R (-15°) |
| 수치 입력 | 속성 패널의 X, Y, Z(받침 높이), 회전 | (2D와 같음) |
| 화면 | 휠 확대/축소, 우클릭 또는 가운데 드래그 이동, F 전체 보기 | 휠 확대/축소, 오른쪽 드래그 시점 회전, 가운데 또는 Shift+오른쪽 드래그 화면 이동, F 전체 보기, Space 선택 보기 |
| 시점 | | **전체 보기, 선택 보기, 위, 정면, 측면, 등각** 버튼 |
| 삭제 | Delete | Delete |
| 실행 취소 | Ctrl+Z / Ctrl+Y | Ctrl+Z / Ctrl+Y |

마우스 드래그는 커서가 가리키는 바닥 위치를 그대로 따라가므로, 멀리서 볼 때는 조금만 움직여도 많이 이동합니다. 정밀하게 맞출 때는 방향키(Shift 10mm, Ctrl 1mm)나 속성 패널의 수치 입력을 쓰세요. 3D에서 방향키를 쓰려면 먼저 장비를 클릭해 3D 뷰에 입력 초점을 둡니다. 선택한 장비가 없으면 방향키는 시점을 돌립니다.

3D 뷰 왼쪽 위에는 선택한 장비의 이름, 실제 크기, 위치와 회전이 표시되고, 끄는 동안에는 이동량이 함께 나옵니다. 장비 이름표는 **이름 표시**로 끄고 켭니다. 아래쪽에 바닥 격자의 실제 간격(가는 선 0.5 m, 굵은 선 1 m)과 바닥 크기가 나옵니다.

다음과 같은 경우 해당 디바이스에 빨간 점선이 표시되고 캔버스 아래에 경고가 나타납니다. 경고일 뿐 실행을 막지는 않습니다.

- **외곽이 겹칠 때**: 바닥 면적과 높이가 모두 겹칠 때만 경고합니다. 테이블 위에 올린 로봇(Z = 테이블 높이)이나 위쪽에 단 카메라는 겹침이 아닙니다.
- **바닥 아래에 있을 때**: Z가 0보다 작으면 경고합니다.

2D에서는 낮은 장비부터 그리므로 테이블 위의 로봇이 테이블 위에 보이고, 이름이 겹치면 아래로 비켜 표시합니다.

### CAD로 장비 배치

왼쪽 위 **CAD 불러오기...**로 장비를 실제 크기로 배치합니다. 이미 배치한 장비의 형상을 바꾸려면 속성 패널의 **CAD 변경**을 씁니다.

| 형식 | 단위 | 비고 |
|---|---|---|
| STEP (`.step`, `.stp`), IGES | 파일에 선언된 단위를 mm로 자동 변환 | CAD 변환기 필요 (아래 참고). 조립품의 위치 관계 유지 |
| STL, OBJ | **파일에 단위 정보가 없음.** 직접 지정 | |
| SolidWorks (`.SLDPRT`, `.SLDASM`) | **직접 읽을 수 없음** | SolidWorks에서 STEP으로 내보낸 뒤 불러오기 |

불러오기 화면에서 다음을 정합니다.

1. **단위**: 도면 단위를 고릅니다(mm, cm, inch, ft, m). 같은 1 m 장비는 어떤 단위의 도면이든 같은 크기로 놓입니다.
2. **위쪽 방향**: 파일의 어느 축이 위인지 고릅니다. SolidWorks는 기본이 +Y라 그대로 두면 장비가 눕습니다. 오른쪽 미리보기에서 바르게 섰는지 확인하세요.
3. **실측값으로 보정**: 단위를 모르면 아는 치수 하나만 입력합니다. 예를 들어 높이 1900 mm를 입력하면 전체 크기가 그에 맞춰집니다.

실제 크기는 mm, cm, m로 동시에 표시되고, 격자 한 칸의 실제 길이도 함께 나옵니다. 값이 비정상적이면(가장 긴 변이 5 mm 미만이거나 50 m 초과) 경고합니다. **크기를 자동으로 맞추지는 않습니다.** 모델이 이상하게 크거나 작다면 단위가 틀린 것입니다.

배치 후 크기를 바꾸려면 속성 패널의 **단위·방향**을 누릅니다. 2D 캔버스, 겹침 검사, 3D 뷰가 모두 이 크기를 사용합니다. CAD 파일이 사라져도 프로젝트에 저장된 크기로 배치는 유지되고, 3D에는 같은 크기의 상자가 표시됩니다. 프로젝트와 CAD 파일이 같은 드라이브에 있으면 상대 경로로 저장되어 폴더째 옮겨도 연결이 유지됩니다.

**CAD 변환기:** 테스트 버전 패키지에는 STEP과 IGES용 변환기가 들어 있어 설치가 필요 없습니다. 소스에서 빌드한 경우에만 아래 명령으로 한 번 설치합니다(Python 3.10 이상 필요). 설치하지 않으면 STL과 OBJ만 열리고, STEP을 열 때 이 명령을 안내하는 오류가 나옵니다.

```bash
vv cad setup
```

화면 없이 치수만 확인할 수도 있습니다.

```bash
vv cad inspect "D:/[virtual]/etc/작업테이블.STL" --up plusY
```

### 수동 모드

▶ 시작을 누르면 시뮬레이션이 돌고, 통신 포트와 gRPC가 열립니다. 디바이스를 선택하면 속성 패널에 현재 상태와 수동 명령, 오류 주입이 나타납니다.

포트가 이미 사용 중이면 앱은 계속 동작하고 알람 탭에 표시됩니다.

### 작동 상태 표시

실행 중에는 모든 장비가 세 가지 상태 중 하나로 표시됩니다. 색만으로 구분하지 않도록 기호와 글자를 함께 씁니다.

| 상태 | 기호 | 색 | 뜻 |
|---|---|---|---|
| 정상적으로 작동 | ✔ | 초록 | 시작되었고 정상 |
| 비정상 작동 | ✖ | 빨강 | 알람(예: 서보 알람, 통신 오류) 또는 모델 오류. 괄호 안에 종류 표시 |
| 작동안함 | ■ | 회색 | 시작되지 않았거나 정지됨 |

| 위치 | 표시 |
|---|---|
| 배치된 디바이스 목록 | 위쪽에 상태별 개수, 각 장비 이름 앞에 기호, 아래에 상태 글자 |
| 2D 배치 | 장비 바탕색(연한 초록, 빨강, 회색), 모서리 기호 배지, 이름 아래 상태 글자, 왼쪽 위 범례와 개수 |
| 3D 뷰 | 장비 전체를 상태 색으로 칠함, 이름표에 기호와 상태, 왼쪽 위 범례와 개수 |
| 속성 패널 맨 위 | 상태와 함께, 비정상이면 **원인**(시각, 장비가 보고한 내용). 스크롤해도 보이도록 고정 |

상태는 화면 갱신 주기마다 바로 반영됩니다. 원인은 장비가 보고한 마지막 알람을 보여 주며, 정상으로 돌아오면 지워집니다. 장비가 원인을 보고하지 않았으면 로그 탭을 보라고 안내합니다. 실행하지 않는 동안에는 목록에 ■만 표시되고, 2D와 3D는 장비 종류별 색으로 돌아갑니다.

3D 모델 파일을 읽지 못하면 같은 크기의 상자로 대신 그리고, 속성 패널의 3D 모델 아래에 원인이 빨간 글씨로 나옵니다.

### 자동 모드

시나리오 탭에서 파일을 열고 ▶ 시나리오 실행을 누릅니다. 택타임 탭에서 평균, P95, 목표 달성률, 단계별 비중, 병목, 실패 사이클을 볼 수 있습니다.

### 도움말과 문제 보고

오른쪽 위 **도움말** 메뉴에서 다음을 할 수 있습니다.

| 메뉴 | 내용 |
|---|---|
| 사용 안내서 (F1) | 이 문서를 엽니다 |
| 릴리스 노트 | 이번 버전에서 되는 것과 알려진 제한 |
| 새 버전 확인... | 누를 때만 새 버전이 있는지 확인하고, 있으면 다운로드 페이지를 엽니다. 스스로 인터넷에 접속하지 않습니다 |
| 문제 보고... | 보낼 곳과 보낼 내용을 안내하고, 진단 정보 파일을 만듭니다 |
| 진단 정보 내보내기... | 버전, Windows 정보, 설정, 최근 로그와 오류 보고서를 zip 하나로 만듭니다. 원하면 현재 프로젝트도 넣습니다. 파일은 자동으로 전송되지 않습니다 |
| 데이터 폴더 열기 | 로그, 오류 보고서, 설정이 있는 폴더 |
| 언어 | 한국어, English, Windows 설정 따르기. 다시 시작하면 적용 |
| 오픈소스 고지 | 포함된 오픈소스 구성 요소와 라이선스 |
| VirtualVision 정보 | 버전, 빌드 날짜, 사용 기한, 라이선스, PC ID. **정보 복사**로 문제 보고에 붙여 넣을 수 있습니다 |

오른쪽 위 **설정**에서는 화면 언어와 외부 프로그램용 gRPC 포트(기본 50051)를 바꾸고 데이터 폴더를 열 수 있습니다.

문제가 생기면 **문제 보고...**를 눌러 진단 정보 파일을 만들고, 무엇을 하다가 어떤 일이 생겼는지 적어 함께 보내 주세요.

### 시간 모드

| 모드 | 동작 | 언제 쓰나 | 결정론 |
|---|---|---|---|
| 실시간 | 벽시계 × 배속 | 외부 프로그램 연결. **외부 프로그램은 1배속으로** | 모델 한정 |
| 최대 속도 | 다음 이벤트로 즉시 이동 | 시나리오만으로 대량 반복. 외부 접속 불가 | 완전 |
| Lockstep | 참가자가 응답할 때까지 시간 정지 | SDK로 만든 프로그램을 재현 가능하게 실행 | 클라이언트가 결정론적이면 완전 |

배속을 올리면 시나리오 제한 시간도 벽시계 기준으로 그만큼 짧아집니다. 10배속에서 10초 제한은 실제 1초입니다.

## 3. 명령줄 `vv`

```bash
src/VirtualVision.Cli/bin/Debug/net10.0/vv.exe run samples/line-a/line-a.vvproj samples/line-a/pick-and-place.scenario.json --report artifacts/reports/pick
```

```bash
src/VirtualVision.Cli/bin/Debug/net10.0/vv.exe soak samples/line-a/line-a.vvproj samples/line-a/pick-and-place.scenario.json --cycles 20000 --report artifacts/reports/soak
```

| 명령 | 내용 |
|---|---|
| `vv run` | 최대 속도로 시나리오 실행. HTML/JSON 리포트 |
| `vv soak` | 안정화 시험. 실패율, 관리 힙 증가, 핸들 증가로 합격 판정 |
| `vv serve` | 실시간(또는 `--mode lockstep`)으로 대기. 외부 프로그램 연동 |
| `vv plugins` | 불러온 플러그인 목록. `vv plugins trust <폴더>`는 추가 플러그인을 허용(관리자) |
| `vv import` | 이전 버전 `config.json`을 프로젝트와 시나리오로 변환 |
| `vv import-source <소스폴더> <출력폴더>` | 시험할 프로그램의 C# 소스를 읽어 프로젝트, 정상·장애 시나리오 초안, 보고서(`import-report.md`)를 만듦. 화면에서는 [소스에서 가져오기] |

**소스에서 가져오기**: 시험할 프로그램(C#)의 소스 폴더를 읽기만 하고, 빌드나 실행은 하지 않습니다. 찾는 것은 다음과 같습니다.

- TCP 연결: 프로그램이 접속하는 장비마다 텍스트 TCP 장치를 하나씩 만듭니다. 포트는 상수, 메서드 인자, 화면 입력란의 초기값, INI 기본값을 따라가 찾고, 그 경로를 보고서에 적습니다.
- 프레이밍: 줄바꿈 단위인지(line), 읽은 덩어리 하나가 메시지인지(chunk) 판단합니다.
- 메시지: 프로그램이 보내는 말과 기다리는 말을 구분합니다. 기다리는 말은 장치 패널의 버튼(매크로)이 됩니다. PING/PONG 같은 하트비트는 자동 응답으로 넣습니다.
- 화면: 컨트롤 이름(`name:...` 선택자)과, 클릭하면 연결을 여는 버튼을 찾습니다. IP 입력란은 127.0.0.1로 바꾸는 단계를 넣습니다.
- 장비 라이브러리: Contec DIO, MX Component처럼 VirtualVision이 대신할 수 있는 것과 없는 것(모션 보드, 카메라 SDK 등)을 구분합니다.

장애 시나리오는 장치마다 끊김, 수신 누락, 지연, 패킷 분할·합침, 자동 응답 누락을 하나씩 일으키는 초안입니다. **판정 기준은 만들지 않습니다.** 장애 때 프로그램이 해야 할 일은 시험하는 사람이 정해야 하므로, 보고서의 '확인 필요'·'추정' 항목을 고치고 `waitLog`나 `waitMessage`로 판정 단계를 넣은 뒤 실행하세요. 출력 폴더는 원본 소스 폴더 밖이어야 합니다.
| `vv cad` | CAD 변환기 설치, 파일 치수 확인 |
| `vv mx` | MX Component 프로그램을 가상 PLC로 연결, 해제, 상태 확인 |
| `vv license` | PC ID 확인(`id`), 라이선스 상태(`status`), 받은 라이선스 파일 설치(`install`). 화면에서는 도움말 > 라이선스 설치 |
| `vv version` | 버전, 채널, 빌드 날짜, 사용 기한 |
| `vv diag` | 진단 정보 zip 만들기 (`--project`로 프로젝트 포함) |

종료 코드: 0 성공, 1 실행/판정 실패, 2 입력 오류, 테스트 버전 사용 기한 만료, 또는 무료판에 없는 기능. CI에서 그대로 쓸 수 있습니다. 정식 버전의 `vv run`, `vv soak`, `vv serve`, `vv mx install`에는 라이선스가 필요합니다(1장 참고).

`--junit 결과.xml`을 붙이면 Jenkins, GitHub Actions 같은 CI가 읽는 JUnit 형식으로도 결과를 씁니다. 설정 예제는 `samples/ci/`에 있습니다.

`--events 이벤트.jsonl`을 붙이면 장비가 주고받은 메시지와 장애 발생 등 모든 이벤트를 한 줄에 하나씩 JSON으로 기록합니다(시뮬레이션 시각, 실제 시각, 장비, 종류, 내용). 시험 대상 프로그램의 로그와 시각을 맞춰 보는 증거로 씁니다. 기록해도 트레이스 해시는 바뀌지 않습니다.

**반복과 증거**: `--repeat N --evidence 폴더`는 시나리오를 처음부터 N번 실행합니다(매번 장비를 새로 만들고, 시나리오가 띄운 프로그램도 새로 띄움). 실행마다 `폴더/01`, `폴더/02`…에 리포트, JUnit, `events.jsonl`이 생기고, `폴더/summary.csv`와 콘솔에 통과·실패 수, 실패율, 실패한 단계와 이유별 횟수(간헐 실패율)가 나옵니다. `--junit`을 함께 주면 실행 하나를 테스트 하나로 묶은 JUnit 파일을 씁니다. `vv run`은 시뮬레이션 시간이 정확히 반복되므로 실행마다 시드를 1씩 올립니다. `vv serve`는 같은 시드로 반복합니다.

`vv serve`에 `--evidence`를 주면(반복 없이도) 대상 프로그램의 증거를 모읍니다. 사이클마다 스레드·핸들·메모리를 `resources.csv`에 적고, 실패한 사이클(처음 3개)마다 `failure-cycle-NNNN` 폴더에 실패 내용, 실패 순간의 창 화면(PNG), 1초 간격으로 두 번 읽은 관리 코드 스택(`stacks-1.txt`, `stacks-2.txt`)을 남깁니다. 두 번 다 같은 줄에 있는 스레드는 그곳에 멈춰 있는 것입니다. 대상은 시나리오의 `launch`로 띄운 프로그램과 `--watch 프로세스이름`(또는 PID)으로 지정한 프로그램입니다. 스택은 .NET 프로그램만, 그리고 VirtualVision과 같은 비트(64비트)인 프로세스만 읽을 수 있으며, 그렇지 않으면 그 이유가 파일에 적힙니다. 스택을 읽는 동안 대상 프로세스가 잠깐 멈춥니다.

`soak` 합격 기준 옵션: `--max-failure-rate`, `--max-heap-growth-mb`, `--max-handle-growth`. 기본값은 실패율 0, 힙 50MB, 핸들 200개입니다.

## 4. 시나리오 작성

화면의 **시나리오** 탭에서 **단계 편집**으로 JSON을 직접 쓰지 않고 만들 수 있습니다. **새 시나리오**로 시작하거나 파일을 연 뒤, 왼쪽에서 이름과 사이클 규칙을, 가운데에서 단계를 추가, 이동, 복제, 삭제하고, 오른쪽에서 선택한 단계의 장비와 값을 고칩니다. **준비 단계 편집**을 켜면 첫 사이클 전에 한 번 실행하는 단계(원점 복귀 등)를 고칩니다. 양식에서 고친 내용은 바로 **JSON** 탭에 반영되고, JSON을 직접 고치면 양식이 다시 읽습니다. 양식에서 고치면 JSON의 주석은 사라지고, 동시 실행 단계의 가지는 JSON에서 고칩니다. 파일 형식은 아래와 같습니다.

```json
{
  "schema": "vv.scenario/1",
  "name": "검사 후 이송",
  "cycle": { "count": 100, "targetMs": 5200, "timeoutMs": 20000, "stepTimeoutMs": 8000 },
  "setup": [ { "type": "home", "id": "원점 X", "device": "gantry", "axis": "X" } ],
  "steps": [
    { "type": "setTag", "id": "제품 도착", "device": "plc1", "tag": "Part.Present", "value": 1 },
    { "type": "trigger", "id": "검사", "device": "cam1", "expect": "ok" },
    { "type": "move", "id": "이송", "device": "gantry", "targets": { "X": 1200 }, "velocityMmPerS": 800, "accelerationMmPerS2": 3000 }
  ]
}
```

### 단계 종류

| type | 필드 | 동작 |
|---|---|---|
| `delay` | `ms` | 시간 대기 |
| `setTag` | `device`, `tag`, `value` 또는 `text` | PLC 태그 쓰기. 문자열 태그는 `text` |
| `waitTag` | `device`, `tag`, `equalsValue` 또는 아래 조건 | 태그 값 대기. 숫자 조건: `atLeast`(이상), `atMost`(이하), `notEquals`, `bitsSet`(마스크의 비트가 모두 켜짐), `bitsClear`(모두 꺼짐). 문자열 태그 조건: `equalsText`, `startsWith`, `contains`. 여러 조건을 주면 모두 만족해야 통과. 조건을 하나도 주지 않으면 검증 오류 |
| `trigger` | `device`, `expect`(선택: ok, ng) | 촬상 후 프레임 대기. 결과가 다르면 NG |
| `home` | `device`, `axis` | 원점복귀 |
| `move` | `device`, `targets`, `velocityMmPerS`, `accelerationMmPerS2` | 이동. 여러 축이면 직선 보간 |
| `setIo` | `device`, `channel`, `output`, `level` | IO 출력 |
| `waitIo` | `device`, `channel`, `output`, `level` | IO 대기 |
| `send` | `device`, `payload` | 텍스트 송신 |
| `waitMessage` | `device`, `equals` 또는 `startsWith`, `contains`, `matches` 중 하나, `alsoCompletedBy`(선택), `absentForMs`(선택) | 텍스트 대기. 먼저 도착한 메시지도 놓치지 않음. `startsWith`는 그 글자로 시작하는 메시지(예: 값이 붙는 `CALC_DATA,...`), `contains`는 그 글자가 들어 있는 메시지, `matches`는 정규식(.NET 문법, 예: `^LOT=[A-Z]\d{4}$`)에 맞는 메시지를 받음. `absentForMs`를 주면 그 시간 동안 오지 않아야 통과 |
| `inject` | `device`, `payload` | 상대방 메시지 시뮬레이션 |
| `waitSignal` | `name` | 외부 프로그램의 `Report.Signal` 대기 |
| `fault` | `device`, `kind`, `probability`, `count`, `magnitude`, `text`, `onlyInCycle` | 오류 주입 |
| `parallel` | `branches` | 동시 실행. 첫 실패가 나머지를 취소 |
| `launch` | `program`, `path`, `arguments`, `workingDirectory`, `environment`, `waitForWindow`, `dialogs` | 시험 대상 프로그램 실행. 주 창이 뜨면 완료(`waitForWindow: false`면 시작 즉시) |
| `ui` | `program`, `action`(click, setText), `control`, `text` | 대상 프로그램의 버튼 클릭, 입력란 채우기 |
| `waitLog` | `program`, `contains`, `control` 또는 `file`, `encoding`, `absentForMs` | 대상 프로그램 로그에 문구가 나올 때까지 대기. `absentForMs`를 주면 반대로 그 시간 동안 나오지 않아야 통과 |
| `stopProgram` | `program`, `force`, `waitMs` | 대상 프로그램을 사용자처럼 닫음. `force` 없이 안 닫히면 실패 |

공통 필드: `id`(리포트 이름), `timeoutMs`, `startsCycle`.

**PLC 태그 형식**: 가상 PLC의 `tags`에서 `type`은 `bool`, `int16`, `uint16`, `int32`, `float32`, `string` 중 하나입니다. `string`은 모델 코드, 바코드, 로트 번호처럼 연속된 워드에 든 문자열이며 `length`(글자 수)가 필요합니다. 예: `{ "name": "Model", "address": "D500", "type": "string", "length": 20 }`. 한 워드에 ASCII 두 글자가 들어가고, 글자 수가 남으면 0으로 채우며, 읽을 때는 첫 0까지만 읽습니다. 워드 안 글자 순서는 `byteOrder`로 정합니다: MELSEC은 기본 `low-first`(MELSEC 문자열 명령과 같음), Modbus는 기본 `high-first`(Modbus 레지스터의 일반적인 순서). Modbus의 문자열은 `holding`이나 `input` 레지스터에만 둘 수 있습니다. MELSEC은 워드 디바이스 안의 비트 하나를 `bool` 태그로 둘 수 있습니다: `"address": "D13200.1"`(비트 번호 0~F, 16진수). PLC 신호를 D 레지스터의 비트로 주고받는 프로그램에 씁니다. 문자열 태그는 gRPC `ReadTags`, `WatchTags`에서 NaN으로 보이고 gRPC로 쓸 수 없습니다. 시나리오와 화면에서만 문자열로 다룹니다.

**대상 프로그램 단계**: `launch`, `ui`, `waitLog`, `stopProgram`은 시험하는 프로그램(고객의 비전·제어 프로그램)을 실행하고 조작합니다. 프로그램을 고치지 않고 창 메시지로 조작하므로 WinForms, MFC 등 표준 Windows 컨트롤을 쓰는 프로그램에 쓸 수 있습니다. 실제 프로세스를 다루므로 **실시간 실행**(`vv serve --mode realtime`, 화면의 실시간 실행)에서만 쓸 수 있고, `vv run`에서는 거부됩니다. 같은 시드라도 결과가 같다는 보장에서 빠집니다.

- `control`: `name:txtIp`(WinForms 컨트롤 이름, 가장 안정적), `class:EDIT#2`(창 클래스에 EDIT가 든 두 번째 컨트롤), 또는 버튼 글자(`연결`, `text:연결`. `&` 단축키 표시는 무시).
- `path`, `workingDirectory`가 상대 경로면 시나리오 파일 기준입니다. `waitLog`의 `file`은 프로그램 작업 폴더 기준이며, 한글 ANSI 로그는 `"encoding": "ks_c_5601-1987"`을 씁니다.
- `waitLog`는 `waitMessage`처럼 읽은 줄을 소비합니다. 같은 문구를 두 번 기다리면 로그에도 두 번 나와야 합니다. 화면 로그가 오래된 줄을 지워도 새 줄만 찾습니다.
- 사이클 중 대상 프로그램이 스스로 종료되면(크래시) 그 사이클은 "대상 프로그램 '이름'이 예기치 않게 종료됨 (종료 코드 n)"으로 실패합니다.
- 실행이 끝나면 시나리오가 띄운 프로그램을 닫습니다(닫기 요청 후 3초 안에 안 닫히면 강제 종료).
- `environment`: 대상 프로그램에만 줄 환경 변수입니다. 카메라 SDK를 에뮬레이션 모드로 실행하는 것처럼 프로그램 설정을 바꾸지 않고 시험 모드로 띄울 때 씁니다. 예: `"environment": { "PYLON_CAMEMU": "1", "PATH": "C:\\sdk\\bin;%PATH%", "OLD_SETTING": null }`. 값 안의 `%이름%`은 VirtualVision이 가진 값으로 바뀌고, `null`은 그 변수를 지웁니다. 나머지 환경 변수는 VirtualVision의 것을 그대로 물려받습니다. 단계 편집 화면에는 개수만 표시되며, JSON 탭에서 편집합니다.
- `dialogs`: 카메라 SDK나 라이선스 안내처럼 장비가 없어 뜨는 창에 자동으로 답합니다. 예: `"dialogs": [ { "contains": "SetResourceName", "click": "아니요(N)" } ]`. 주 창이 아닌 창의 글자에 `contains`가 들어 있으면 `click` 버튼을 누르고 트레이스에 `program.dialog`로 남깁니다. `&` 단축키 표시는 무시합니다.

```json
"setup": [
  { "type": "launch", "program": "tracking", "path": "app/tracking_test_2D.exe", "timeoutMs": 60000 },
  { "type": "ui", "program": "tracking", "action": "setText", "control": "name:txtRobotIp", "text": "127.0.0.1" },
  { "type": "ui", "program": "tracking", "control": "STRING 연결" },
  { "type": "waitLog", "program": "tracking", "control": "name:txtLog", "contains": "SESSION=LOCKED" }
]
```

`startsCycle: true`는 제품 대기 같은 시작 트리거에 씁니다. 제한 시간 없이 기다리고, **사이클 타임은 이 단계가 끝난 뒤부터** 잽니다.

`cycle` 필드: `count`, `targetMs`, `timeoutMs`, `stepTimeoutMs`, `intervalMs`, `onFailure`(continue, stop). 실패 후 다음 사이클 전에 알람 상태 디바이스를 자동으로 리셋합니다.

`abortOn`: 지정한 메시지가 오면 사이클을 중단합니다. 진행 중인 대기가 모두 취소됩니다.

### 오류 주입

| 드라이버 | kind | magnitude / text |
|---|---|---|
| PLC | `modbus-delay` | 추가 지연(ms) |
| PLC | `modbus-exception` | 예외 코드 |
| PLC | `modbus-no-response`, `modbus-disconnect` | |
| PLC | `stuck-tag` | text: 태그 이름 |
| Mitsubishi PLC | `mc-delay`, `mc-error` | 추가 지연(ms), 종단 코드 |
| Mitsubishi PLC | `mc-no-response`, `mc-disconnect`, `stuck-tag` | |
| Camera | `drop-frame`, `wrong-result`, `reject-trigger` | |
| Camera | `frame-delay` | 추가 지연(ms) |
| Motion | `servo-alarm`, `following-error`, `limit-trip` | 이동 중 발생 지점 (0~1) |
| Motion | `home-failure` | |
| Motion | `settle-delay` | 추가 지연(ms) |
| IO | `stuck-input` | 채널 번호 |
| 텍스트 TCP | `drop-inbound` | |
| 텍스트 TCP | `inbound-delay` | 추가 지연(ms) |
| 텍스트 TCP | `disconnect-after-send` | 메시지를 보낸 뒤 연결을 끊기까지의 시간(ms, 기본 100). 상위 장비가 시퀀스 중간에 끊기는 상황 |
| 텍스트 TCP | `no-auto-reply` | 자동 응답을 보내지 않음. text: 받은 메시지(없으면 모든 자동 응답) |
| 텍스트 TCP | `auto-reply-delay` | 자동 응답 지연(ms). text: 받은 메시지(없으면 모든 자동 응답) |
| 텍스트 TCP | `split-outbound` | 다음 송신 메시지를 magnitude 바이트씩(0이면 반으로) 50ms 간격으로 나눠 씀. text: 그 메시지만 |
| 텍스트 TCP | `merge-outbound` | 다음 송신 메시지를 그다음 메시지와 한 번에 씀. 다음 메시지가 magnitude ms(0이면 1000) 안에 없으면 혼자 씀. text: 그 메시지만 |

공통 필드: `probability`(회당 확률), `count`(횟수, 없으면 무제한). 확률은 시드 기반이라 재현됩니다.

### 규칙: 장비가 스스로 반응하게 하기

규칙은 시나리오와 상관없이 프로젝트가 실행되는 동안 늘 동작하는 반응입니다. 가상 PLC가 실제 PLC처럼 응답하게 하거나(요청 비트에 완료 비트, 하트비트, 에코), 장비끼리 잇는 데(PLC 비트로 카메라 촬상, PLC 레지스터로 축 이동) 씁니다. 그러면 시나리오에는 시험하려는 흐름만 남습니다.

**아직 화면 편집기가 없습니다.** 프로젝트 파일(`.vvproj`)의 `"rules"`에 직접 적습니다. 저장 형식은 그대로라 규칙이 없는 프로젝트는 예전과 같은 파일이 됩니다.

```json
"rules": [
  { "id": "검사 완료 응답",
    "when": { "type": "tag", "device": "plc1", "tag": "Insp.Req", "equalsValue": 1 },
    "delayMs": 200,
    "then": [ { "type": "setTag", "device": "plc1", "tag": "Insp.Done", "value": 1 } ] },
  { "id": "하트비트",
    "when": { "type": "every", "ms": 500 },
    "then": [ { "type": "addTag", "device": "plc1", "tag": "Heartbeat", "value": 1, "modulo": 32768 } ] },
  { "id": "위치결정 모듈",
    "when": { "type": "tag", "device": "plc1", "tag": "Axis.Start", "equalsValue": 1 },
    "then": [
      { "type": "move", "device": "gantry", "targetsFromTags": { "X": "plc1:Axis.TargetX", "Y": "plc1:Axis.TargetY" }, "velocityMmPerS": 500 },
      { "type": "setTag", "device": "plc1", "tag": "Axis.Done", "value": 1 } ] }
]
```

세 번째 예는 Mitsubishi 위치결정 모듈(RD77 등)처럼 PC가 목표 위치와 기동 비트를 PLC에 쓰면 축이 움직이고 도착하면 완료 비트를 켜는 구성입니다. 래더는 실행하지 않고, PC 프로그램이 보기에 PLC가 그렇게 반응하도록 흉내 냅니다.

| when의 type | 필드 | 언제 |
|---|---|---|
| `tag` | `device`, `tag`, 조건(`equalsValue`, `atLeast`, `atMost`, `notEquals`, `bitsSet`, `bitsClear`, 문자열 태그는 `equalsText`, `startsWith`, `contains`) | 조건이 거짓에서 참이 되는 순간. 계속 참인 동안은 다시 실행하지 않음. 실행을 시작할 때 이미 참이면 실행하지 않음 |
| `io` | `device`, `channel`, `output`(기본 false: 입력), `level`(기본 true) | 그 점이 그 레벨로 바뀔 때 |
| `message` | `device`, `equals`, `startsWith`, `contains`, `matches` 중 하나 | 텍스트 장비가 맞는 메시지를 받을 때 |
| `every` | `ms` | 실행 시작 후 `ms`마다 |

| then의 type | 필드 | 동작 |
|---|---|---|
| `delay` | `ms` | 다음 동작 전에 대기 |
| `setTag` | `device`, `tag`, `value` 또는 `text` | 태그 쓰기 |
| `addTag` | `device`, `tag`, `value`(기본 1), `modulo`(선택) | 숫자 태그에 더하기. `modulo`를 주면 0부터 그 값 미만으로 순환 |
| `copyTag` | `device`, `tag`, `fromTag`, `fromDevice`(선택, 기본 같은 장비) | 다른 태그 값을 복사(숫자끼리 또는 문자열끼리) |
| `setIo` | `device`, `channel`, `output`(기본 true), `level`(기본 true) | IO 쓰기 |
| `send`, `inject` | `device`, `payload` | 메시지 송신, 받은 것으로 처리 |
| `trigger` | `device` | 촬상. 프레임이 나온 뒤 다음 동작 |
| `home` | `device`, `axis` | 원점복귀. 끝난 뒤 다음 동작 |
| `move` | `device`, `targets` 또는 `targetsFromTags`(`"장비:태그"`), `velocityMmPerS`, `accelerationMmPerS2` | 이동. 도착한 뒤 다음 동작. `targetsFromTags`는 이동을 시작할 때 태그 값을 읽음 |

- `delayMs`는 조건이 맞은 뒤 첫 동작까지의 시간입니다. `"enabled": false`면 규칙을 파일에 둔 채 끕니다.
- 규칙은 시뮬레이션 시간으로 동작하므로 같은 시드면 결과가 같습니다. 트레이스에 `rule.fire 규칙이름`이 남습니다.
- 동작이 실패하면(축 이동 거부, 촬상 거부 등) 트레이스에 `rule.error`가 경고로 남고 그 규칙의 나머지 동작은 멈춥니다. 시나리오 사이클은 실패하지 않으니, 결과는 시나리오의 `waitTag` 등으로 확인하세요.
- 지연 없이 서로를 계속 부르는 규칙은 32번째에서 멈추고 `rule.error`를 남깁니다.
- 실행을 시작할 때 규칙의 장비, 태그, 축, 채널을 검사하고, 틀리면 실행하지 않고 이유를 모두 알려 줍니다. 프로젝트를 열 때는 검사하지 않습니다.

## 5. 외부 프로그램 연동

먼저 시뮬레이션을 대기시킵니다.

```bash
src/VirtualVision.Cli/bin/Debug/net10.0/vv.exe serve samples/line-a/line-a.vvproj --scenario samples/line-a/external-program.scenario.json
```

화면에서는 수동이나 자동 모드로 시작하면 같은 접속 지점이 열립니다.

**프로그램이 접속하지 못할 때**: 아래 **외부 프로그램** 탭의 **연결 점검**을 누릅니다. 실행 전에는 각 포트를 다른 프로그램이 쓰고 있는지, 실행 중에는 대기 중인지와 접속한 프로그램의 주소를 보여 줍니다. 주소가 이 PC의 것이 아니거나 두 장비가 같은 포트를 쓰는 경우, 다른 PC에서 접속하려면 방화벽 허용이 필요한 경우, MX Component 호출이 이 프로젝트의 PLC가 아닌 곳으로 가는 경우도 알려 주고 조치 방법을 적어 줍니다. 점검은 아무것도 바꾸지 않습니다. **결과 복사**로 문제 보고에 붙여 넣을 수 있습니다.

### 방법 A: 프로토콜 그대로 (코드 수정 없음)

실제 PLC에 접속하던 프로그램은 **IP와 포트만 바꾸면** 됩니다. 샘플 프로젝트 주소는 Modbus TCP `127.0.0.1:1502`, 텍스트 TCP `127.0.0.1:30000`입니다. Mitsubishi MC 프로토콜(SLMP)은 팔레트의 **PLC (Mitsubishi MELSEC)**를 쓰며 기본 포트는 `5000`입니다. 벤더별 현황은 [벤더 연결 방안](06-vendor-connection.md)을 참고하세요.

**구조체(바이너리)로 주고받는 장비**: C 구조체를 그대로 보내는 프로그램(C#의 `[StructLayout(Sequential)]` 클래스 등)은 텍스트 TCP 접속 지점의 설정에 `"framing": "struct"`와 필드 목록을 적습니다. 시나리오와 로그에서는 메시지를 `이름=값;이름=값`으로 쓰고, 빠진 필드는 기본값이 됩니다. 받은 메시지도 같은 형식으로 보여 줍니다. 숫자 필드는 항상 보이고, `default`를 적은 필드만 그 값일 때 생략합니다. 빈 텍스트도 생략합니다. 그래서 메시지 번호 0처럼 의미 있는 0은 그대로 보입니다.

```json
"faces": [ { "protocol": "text-tcp", "settings": { "mode": "client", "port": 5000, "framing": "struct", "fields": [
  { "name": "messageIndex", "type": "int32" },
  { "name": "index1", "type": "int32", "default": "-1" },
  { "name": "recipeName", "type": "text", "length": 512 }
] } } ]
```

필드 형식: `int8`, `uint8`, `int16`, `uint16`, `int32`, `uint32`, `int64`, `float32`, `float64`, `text`(바이트 길이 고정, 끝의 0 제거), `bytes`(16진수). 숫자는 기본이 리틀 엔디언이며 `"bigEndian": true`로 바꿉니다. 텍스트 인코딩은 `"textEncoding"`(기본 `utf-8`, 한글 코드 페이지는 `ks_c_5601-1987`)입니다.

**끝 표시 없이 단어만 보내는 장비**: `READY`처럼 줄바꿈 없이 보내고, 소켓에서 한 번 읽은 내용을 명령 하나로 처리하는 프로그램은 `"framing": "chunk"`를 적습니다. 한 번 읽은 바이트가 메시지 하나가 되고, 보낼 때도 끝 표시를 붙이지 않습니다. 두 메시지를 짧은 간격으로 보내면 상대 프로그램처럼 한 메시지로 붙어 보일 수 있습니다. 인코딩은 `"textEncoding"`으로 정합니다.

**자동 응답**: 상대가 0.5초마다 `PING`을 보내고 `PONG`을 기다리는 경우처럼, 정해진 메시지에 장비가 스스로 답하게 하려면 장비 설정에 `"replies"`를 적습니다. 자동으로 답한 메시지는 시나리오로 전달되지 않습니다. 장애 `no-auto-reply`, `auto-reply-delay`로 응답 누락과 지연을 시험합니다.

```json
"settings": { "replies": [ { "when": "PING", "send": "PONG" } ] }
```

### Contec DIO 프로그램 연결 (코드 수정 없음)

CONTEC API-DIO(`cdio.dll`)로 IO 보드를 다루는 프로그램은 보드 없이 가상 IO에 연결할 수 있습니다. **프로그램 사본 폴더**에 VirtualVision의 `cdio.dll`을 넣습니다. Windows는 프로그램 폴더의 DLL을 먼저 쓰므로, 폴더 밖(레지스트리, 시스템 DLL)은 바뀌지 않습니다. 폴더에 원래 `cdio.dll`이 있었으면 `cdio.dll.vv-original`로 보관했다가 제거할 때 되돌립니다.

```bash
vv cdio install <프로그램 폴더> [--endpoint 127.0.0.1:50300]
vv cdio status <프로그램 폴더>
vv cdio uninstall <프로그램 폴더>
```

프로젝트에는 `io.virtual` 장치에 `cdio` 통신면을 둡니다. 프로그램이 `DioInit`에 넘기는 이름이 `deviceName`과 같아야 합니다(`*`이면 아무 이름이나).

```json
{ "id": "dio", "type": "io.virtual", "settings": { "inputs": 16, "outputs": 16 },
  "faces": [ { "protocol": "cdio", "settings": { "port": 50300, "deviceName": "DIO000" } } ] }
```

프로그램이 읽는 입력은 시나리오의 `setIo`(`output: false`)로 바꾸고, 프로그램이 쓴 출력은 `waitIo`(`output: true`)로 기다립니다. 비트·포트 번호는 0부터, 포트 하나에 8비트입니다. 32비트·64비트는 프로그램 실행 파일을 보고 고르며 `--arch`로 지정할 수도 있습니다. 개발 환경에서는 `tools/cdio/build.ps1`로 DLL을 먼저 빌드하세요.

### Intel RealSense 프로그램 연결 (코드 수정 없음)

Intel RealSense .NET 래퍼(`Intel.RealSense.dll`)로 카메라를 다루는 프로그램은 카메라 없이 이미지 파일을 받을 수 있습니다. **프로그램 사본 폴더**에 VirtualVision의 `Intel.RealSense.dll`을 넣습니다. 원래 래퍼는 `Intel.RealSense.dll.vv-original`로 보관했다가 제거할 때 되돌립니다. 폴더 밖은 바뀌지 않습니다.

```bash
vv realsense install <프로그램 폴더> --frames <이미지 폴더> [--set 키=값]...
vv realsense status <프로그램 폴더>
vv realsense uninstall <프로그램 폴더>
```

프로그램에는 카메라 한 대(`deviceName`, `serial`)가 보이고, 컬러 프레임은 이미지 폴더의 파일을 파일 이름 앞의 숫자 순서로 보냅니다. 깊이는 실제 측정값이 아니라 `depthMm` 거리의 평면이며, 이미지와 같은 이름의 YOLO 분할 라벨(`.txt`)이 있으면 그 다각형만 `objectHeightMm`만큼 가깝게 만듭니다. `--set`으로 바꿀 수 있는 값:

| 키 | 기본값 | 뜻 |
|---|---|---|
| `pattern` | `*.png` | 이미지 파일 이름 패턴 |
| `holdMs` | 3000 | 이미지 한 장을 보여 주는 시간 |
| `advanceOnTimeoutMs` | 0 | 0이 아니면 시간 대신, 이 제한 시간으로 프레임을 받을 때마다 다음 이미지로 넘어갑니다. 검사용 촬상과 화면 표시용 촬상의 제한 시간이 다른 프로그램에서 검사 한 번에 이미지 한 장씩 보내는 데 씁니다 |
| `depthMm`, `objectHeightMm` | 800, 40 | 배경 거리와 라벨 물체 높이(mm) |
| `fx` | 910 | 1280 폭 기준 초점 거리(픽셀) |
| `deviceName`, `serial` | `Intel RealSense D435I`, `VV0000000001` | 프로그램에 보이는 장치 이름과 시리얼 |
| `labels` | `true` | `false`면 라벨을 무시합니다 |

어느 검사가 어느 이미지를 받았는지는 프로그램 폴더의 `realsense.vv.log`에 남습니다. 대체본은 .NET Framework 4.8 프로그램용입니다.

### DALSA Sapera 카메라 프로그램 연결 (코드 수정 없음)

Teledyne DALSA Sapera LT의 .NET 클래스(`DALSA.SaperaLT.SapClassBasic.dll`)로 카메라를 다루는 프로그램은 카메라와 프레임 그래버 없이 이미지 폴더의 이미지를 카메라 영상으로 받습니다. **프로그램 사본 폴더**에 VirtualVision의 `DALSA.SaperaLT.SapClassBasic.dll`을 넣습니다. 원래 DLL은 `DALSA.SaperaLT.SapClassBasic.dll.vv-original`로 보관했다가 제거할 때 되돌립니다.

```
vv sapera install <프로그램 폴더> --frames <이미지 폴더> [--endpoint 127.0.0.1:30100] [--set 키=값]...
vv sapera status <프로그램 폴더>
vv sapera uninstall <프로그램 폴더>
```

- 이미지는 하위 폴더까지 포함해 이름 순서로 보냅니다. 숫자는 숫자로 비교합니다(`OK (2)`가 `OK (10)`보다 앞). bmp, png, jpg, tif를 읽고, 프로그램에는 RGB8888(BGRX) 프레임으로 전달합니다.
- **트리거**: `--endpoint`를 주면 대체 DLL이 그 주소의 VirtualVision 텍스트 장치(`tcp.text`, 서버 모드, 줄 단위)에 접속합니다. 시나리오의 `send`로 `TRIGGER`를 보내면 다음 이미지를 보내고 `FRAME 3/114 NG\3.bmp`로 답합니다. 그랩 중이 아니면 `NOFRAME not grabbing`으로 답합니다. `TRIGGER 5`는 다섯 번째, `TRIGGER NG\3.bmp`는 그 파일을 보냅니다. 실제 라인의 센서 트리거에 해당합니다.
- 프로그램 자신의 소프트웨어 트리거(`SoftwareTrigger`)에는 VirtualVision에 답하지 않습니다. 동작은 설정 `softwareTrigger`로 정합니다.
- 어느 프레임에 어느 이미지를 보냈는지는 프로그램 폴더의 `sapera.vv.log`에 남습니다.

| 설정 (`--set`) | 기본값 | 의미 |
|---|---|---|
| `softwareTrigger` | `next` | 프로그램의 소프트웨어 트리거: `next` 다음 이미지, `repeat` 현재 이미지 다시(처음엔 첫 이미지, 순서를 넘기지 않음), `ignore` 무시. 초기화 때 한 장 찍고 버리는 프로그램은 `repeat` |
| `autoTriggerMs` | `0` | 0보다 크면 그랩 중에 이 간격으로 스스로 트리거(VirtualVision 없이 쓸 때) |
| `loop` | `true` | 마지막 이미지 뒤에 처음부터 다시. `false`면 `NOFRAME no image` |
| `pattern` | `*.bmp;*.png;*.jpg;*.jpeg;*.tif;*.tiff` | 읽을 파일 |
| `recursive` | `true` | 하위 폴더 포함 |

**제한**
- 진짜 DLL과 같은 이름, 버전, 공개키를 쓰지만 DALSA의 서명은 없습니다. .NET Framework는 완전 신뢰 프로그램이 자기 폴더에서 읽는 어셈블리의 서명을 검사하지 않으므로 로드됩니다. Sapera DLL이 GAC에 설치된 PC에서는 GAC의 것이 먼저 쓰여 동작하지 않습니다(`vv sapera status`로 설치 여부만 보이므로, 영상이 오지 않으면 `sapera.vv.log`가 생겼는지 확인하세요).
- 구현한 것은 영상 취득에 쓰는 클래스(SapLocation, SapAcquisition, SapAcqDevice, SapBuffer, SapBufferWithTrash, SapBufferRoi, SapTransfer, SapAcqToBuf, SapXferPair, SapColorConversion, SapProcessing, SapPerformance 등)의 주요 멤버입니다. 없는 멤버를 부르는 프로그램은 그 지점에서 `MissingMethodException`으로 멈춥니다.
- 카메라 기능 값(`SetFeatureValue`)은 기록만 하고 영상에 반영하지 않습니다. 64비트 .NET Framework 프로그램용입니다.
- 검사 라이브러리(VisionPro, ViDi 등)는 대신하지 않습니다. 그 라이선스와 런타임은 PC에 있어야 합니다.

### DVP2 카메라 프로그램 연결 (코드 수정 없음)

Do3think DVP2 SDK(`DVPCamera64.dll`, .NET 래퍼 `DVPCameraCS64.dll`)를 쓰는 프로그램의 영상을 파일 이미지로 대체합니다. **실카메라 연결을 유지하는 모드**와 **카메라 없이 가상으로 취득하는 모드**가 있습니다. 원래 DLL은 `DVPCamera64.dll.vv-original`로 보관했다가 제거할 때 되돌립니다.

#### 화면에서 실카메라 영상 대체 설정

1. 대상 검사 프로그램을 종료하고 VirtualVision의 **설정 → DVP 영상 대체**를 엽니다.
2. 대상 프로그램의 `.exe`와 원본 `DVPCamera64.dll`이 있는 실행 폴더를 선택합니다. ColorMonitoring과 MonoInspect는 각자의 실행 폴더에 따로 적용합니다.
3. 대체 이미지 폴더를 선택하고 **실카메라 연결 + 파일 영상 대체**를 고릅니다. 기본값인 **카메라와 크기가 다르면 오류**는 카메라 ROI와 같은 크기의 이미지만 허용합니다. 크기를 맞추려면 **카메라 크기로 자르기 / 검정 채우기**를 선택합니다. 배율 변경은 하지 않습니다.
4. 반복과 하위 폴더 포함 여부를 정하고 **적용**을 누른 뒤 대상 프로그램을 다시 실행합니다. **상태 읽기**로 프로그램별 설정을 다시 불러오고 **원본 SDK 복원**으로 해제할 수 있습니다.

실카메라 모드(`mode=real`)에서는 검색·식별·연결·설정·트리거·취득·프레임 계수 호출을 원본 SDK에 전달합니다. 실제 `STREAM_EVENT_PROCESSED` 프레임이 들어올 때만 자연수 이름 순서(2, 3, 10)의 파일 영상을 전달합니다. 원본의 크기, 프레임 번호, 타임스탬프, 노출과 트리거 번호를 유지하고 영상 바이트만 교체합니다. 같은 프레임을 여러 콜백이 받으면 같은 대체 영상을 받습니다. 조명은 기존 검사 프로그램으로 실제 연결합니다.

이미지가 없거나 읽을 수 없거나, 크기 정책을 위반하거나, 반복을 끈 상태에서 파일을 모두 사용하면 실제 카메라 영상으로 되돌아가지 않습니다. 해당 프레임은 전달하지 않고 프레임 손실 이벤트와 `dvp.vv.log`에 원인을 남깁니다. 실카메라 모드에서는 `TRIGGER`, `DISCONNECT` 같은 가상 명령과 가상 취득 타이머를 사용하지 않습니다. VisionPro 런타임·라이선스·VPP 및 실제 카메라 드라이버는 그대로 필요합니다.

CLI에서 같은 설정을 적용할 수도 있습니다:

```
vv dvp install <프로그램 폴더> --frames <이미지 폴더> --set mode=real --set sizePolicy=exact --set loop=true
```

아래의 가상 카메라 동작은 CLI 기본값(`mode=virtual`) 또는 화면에서 **가상 카메라 + 파일 영상**을 선택했을 때에만 적용됩니다.

```
vv dvp install <프로그램 폴더> --frames <이미지 폴더> [--endpoint 127.0.0.1:30200] [--set 키=값]...
vv dvp status <프로그램 폴더>
vv dvp uninstall <프로그램 폴더>
```

- 프로그램에는 카메라 한 대가 보입니다. 이름, 시리얼, 사용자 ID는 설정으로 정합니다. 프로그램이 이 값 중 하나로 카메라를 열면 프로그램 설정과 같은 값으로 맞춥니다.
- 이미지는 하위 폴더까지 포함해 이름 순서로 보냅니다. 숫자는 숫자로 비교합니다. bmp, png, jpg, tif를 읽고 프로그램이 선택한 Mono8·BGR24·RGB24 프레임으로 전달합니다. 첫 이미지의 크기가 센서 폭과 ROI 높이가 됩니다. `sizePolicy=fit`은 좌측 상단 기준으로 자르거나 검게 채우고 `exact`는 다른 크기를 거부합니다.
- **트리거**: `--endpoint`를 주면 대체 DLL이 그 주소의 VirtualVision 텍스트 장치(`tcp.text`, 서버 모드, 줄 단위)에 접속합니다. 프로그램이 외부 트리거(LINE1~8)로 취득 중일 때 시나리오의 `send`로 `TRIGGER`를 보내면 다음 이미지를 보내고 `FRAME 3/6 name.bmp`로 답합니다. 실제 라인의 센서 신호에 해당합니다. `TRIGGER 5`는 다섯 번째, `TRIGGER 파일이름`은 그 파일을 보냅니다.
- 보낼 수 없으면 `NOFRAME 이유`로 답합니다: `camera offline`, `camera not open`, `not grabbing`, `frame trigger off`, `trigger source is software`, `no image`.
- 프로그램이 트리거를 끄고 취득하면 `continuousMs` 간격으로 이미지를 계속 보냅니다. 프로그램 자신의 소프트웨어 트리거(`dvpTriggerFire`)는 `softwareTrigger` 설정을 따릅니다.
- **카메라 이상 재현**: `DISCONNECT`는 카메라 연결 끊김(연결 끊김 이벤트, `dvpIsOnline` 거짓, 장치 목록에서 사라짐), `RECONNECT`는 복구, `FRAMELOST`는 프레임 손실 이벤트입니다. 각각 `OK DISCONNECT`처럼 답합니다. `STATUS`는 `STATUS online=1 open=1 grabbing=1 trigger=line3 images=6 next=2`처럼 현재 상태를 답합니다.
- 어느 트리거에 어느 이미지를 보냈는지와 받은 명령은 프로그램 폴더의 `dvp.vv.log`에 남습니다.

시나리오 예 (카메라 장치 `cam`이 `tcp.text` 서버 `127.0.0.1:30200`일 때):

```jsonc
{ "type": "send", "id": "센서 감지: TRIGGER", "device": "cam", "payload": "TRIGGER" },
{ "type": "waitMessage", "id": "이미지 취득", "device": "cam", "startsWith": "FRAME", "timeoutMs": 10000 },
{ "type": "waitTag", "id": "검사 시작 (VISION_READY OFF)", "device": "plc", "tag": "VISION_READY", "equalsValue": 0, "timeoutMs": 5000 }
```

| 설정 (`--set`) | 기본값 | 의미 |
|---|---|---|
| `softwareTrigger` | `next` | 프로그램의 소프트웨어 트리거: `next` 다음 이미지, `repeat` 현재 이미지 다시, `ignore` 무시 |
| `autoTriggerMs` | `0` | 0보다 크면 외부 트리거로 취득 중일 때 이 간격으로 스스로 트리거(VirtualVision 없이 쓸 때) |
| `continuousMs` | `200` | 트리거를 끄고 취득할 때 프레임 간격 |
| `loop` | `true` | 마지막 이미지 뒤에 처음부터 다시. `false`면 `NOFRAME no image` |
| `pattern` | `*.bmp;*.png;*.jpg;*.jpeg;*.tif;*.tiff` | 읽을 파일 |
| `recursive` | `true` | 하위 폴더 포함 |
| `model`, `friendlyName`, `serial`, `originalSerial`, `userId` | `DSR8KM`, `DSR8KM-169.254.92.100`, `GL81600005255`, 시리얼과 같음, `VirtualVision` | 프로그램에 보이는 카메라 정보 |

**제한**
- 64비트 프로그램용입니다. 프로그램이 IP 주소나 MAC 주소로 실제 네트워크에서 카메라를 찾으면 대체 DLL과 상관없이 실패하므로, 시험할 때는 그런 설정을 비워 둡니다.
- 노출, 게인, 라인 레이트, ROI 같은 카메라 설정 값은 저장했다가 돌려주기만 하고 영상에는 반영하지 않습니다. 트리거 지연은 반영합니다.
- 구현한 것은 영상 취득에 쓰는 함수입니다(장치 찾기와 열기, 스트림과 이벤트 콜백, 취득 시작과 정지, 트리거, 노출·게인·ROI·라인 레이트, 열거형 설정 값). 없는 함수를 부르는 프로그램은 그 지점에서 `EntryPointNotFoundException`으로 멈춥니다.
- 검사 라이브러리(VisionPro 등)는 대신하지 않습니다. 그 라이선스와 런타임은 PC에 있어야 합니다.
- 소스에서 빌드할 때는 Visual Studio C++ 빌드 도구가 있는 PC에서 `tools/dvp/build.ps1`을 실행합니다. 결과는 `artifacts/dvp/x64/DVPCamera64.dll`입니다.
- `dvpGetBufferConfig`, `dvpSetBufferConfig`, `dvpGetBufferQueueSizeDescr`, `dvpGetFrameCount`를 지원합니다. 가상 FIFO는 1~64개의 대기 요청을 유지하며 가득 찼을 때 새 요청 폐기/오래된 요청 교체 설정을 따릅니다. 프레임은 512 MiB 이하이며 버퍼 설정과 출력 형식은 취득을 정지한 상태에서 바꿉니다. 실카메라 모드의 버퍼 설정·계수는 원본 SDK의 값을 사용합니다.
- 네이티브 DLL이 빌드되어 있으면 GUI/CLI 빌드와 `dotnet publish` 출력의 `dvp/x64`에 복사됩니다. `build/publish.ps1`은 기본적으로 DVP DLL을 다시 빌드해 패키지에 포함합니다(`-SkipDvp`로 제외).

### MX Component 프로그램 연결 (코드와 설정 수정 없음)

MX Component(`ActUtlType`, `ActProgType`, 64비트 `ActUtlType64`, `ActProgType64`)를 쓰는 프로그램은 다시 빌드하지 않고 가상 PLC에 연결합니다. 같은 인터페이스를 가진 대체 DLL이 MC 프로토콜로 가상 PLC에 접속합니다.

**설치할 것이 없습니다.** 프로젝트에 가상 MELSEC PLC가 있으면 실행(앱의 **▶ 시작** 또는 `vv serve`)하는 동안 MX Component 호출이 그 PLC로 가고, 실행이 끝나면 원래대로 돌아갑니다.

1. 가상 PLC가 있는 프로젝트를 실행합니다. 예제: `vv serve samples/mx/mx-demo.vvproj` (포트 5000). "이번 실행 동안 MX Component 호출을 가상 PLC 127.0.0.1:5000(으)로 연결했습니다"가 표시됩니다.
2. 고객 프로그램을 그대로 실행합니다. `Open()`이 가상 PLC에 연결됩니다.
3. 실행을 끝내면 연결이 해제됩니다. MX Component 자체 등록은 건드리지 않으므로 원래대로 동작합니다.

동작 방식: 현재 사용자 단위로 등록(관리자 권한 불필요)하고, 실행이 끝나면 등록과 복사한 DLL을 지우고 `mxshim.ini`를 실행 전 내용으로 되돌립니다. VirtualVision이 비정상 종료해 연결이 남으면 다음에 실행하거나 앱을 시작할 때 해제됩니다. `vv mx install`로 직접 연결해 둔 상태면 그대로 두고 해제하지 않습니다. 자동 연결을 끄려면 `vv serve`에 `--no-mx`를 붙입니다.

연결하지 못하면(무료판, 대체 DLL 없음, 다른 프로그램이 DLL을 사용 중, `--no-mx` 등) 실행은 계속되지만 원인과 경고가 표시되고, 그 실행에서는 시나리오의 `launch` 단계가 MX Component를 쓰는 프로그램을 시작하지 않고 실패로 처리합니다. 그대로 시작하면 실제 MX Component 설정을 따라 **실제 PLC에 접속할 수 있기 때문**입니다. 프로그램 파일과 같은 폴더의 DLL에서 MX Component 클래스 이름(`ActUtlType`, `ActProgType`)을 찾아 판단합니다. 직접 실행한 프로그램은 막을 수 없으니, 경고가 보이면 MX Component 프로그램을 실행하지 마세요.

`vv mx install`은 다음 경우에만 씁니다.

| 경우 | 명령 |
|---|---|
| 관리자 권한으로 실행되는 고객 프로그램 (사용자 단위 등록이 보이지 않음) | 관리자 권한 명령창에서 `vv mx install --all-users` |
| 실행과 상관없이 계속 연결해 두거나, 국번·호스트별 연결 대상을 직접 정할 때 | `vv mx install --station 1=127.0.0.1:5000`, 끝나면 `vv mx uninstall` |

| 항목 | 내용 |
|---|---|
| 연결 대상 | `mxshim.ini`. `ActUtlType`은 논리 국번(`[station]`), `ActProgType`은 `ActHostAddress`(`[host]`)로 찾고, 없으면 `[default] endpoint` 사용. `[station]`을 적으면 목록에 없는 국번은 실제처럼 `0xF0000002`로 실패 |
| 관리자 권한 프로그램 | 사용자 단위 등록이 보이지 않습니다. 관리자 권한 명령창에서 `--all-users`로 설치 |
| 상태 확인 | `vv mx status`. 호출 기록과 미지원 호출은 `%LocalAppData%\VirtualVision\logs\mxshim-날짜.log` |
| 지원 | 디바이스 읽기/쓰기 전 함수(Block, Random, Get/Set, `2` 계열), K 자릿수 지정, 워드 디바이스의 비트 지정(`D100.F`, `GetDevice`/`SetDevice`만), `GetCpuType`, `EntryDeviceStatus`/`OnDeviceStatus`, 폼에 붙인 컨트롤 |
| 미지원 (`0xF0000007` 반환, 기록) | 버퍼 메모리(`ReadBuffer`, `U\G`), FX/FY/FD, LTN 등 롱 타이머, 직접 지정(`J\`), `CheckDeviceString`, `GetCpuListOnEther` |
| 그 밖의 차이 | `SetCpuStatus`는 가상 PLC가 원격 RUN/STOP을 지원하지 않아 CPU 오류 코드를 돌려줍니다. 시계는 PC 시계 기준입니다. FX의 8진수 X/Y는 지원하지 않습니다 |

**생산 PC에서 실행하지 마세요.** 연결되어 있는 동안(실행 중, 또는 `vv mx install` 후) 그 PC의 모든 MX Component 프로그램이 실제 PLC 대신 가상 PLC에 연결됩니다.

[sdk/cpp/modbus_client.cpp](../sdk/cpp/modbus_client.cpp)는 라이브러리 없이 Winsock만 쓰는 C++ 예제입니다. Visual Studio 개발자 프롬프트에서 빌드합니다.

```bash
cl /EHsc /std:c++17 sdk/cpp/modbus_client.cpp ws2_32.lib
```

### 방법 B: gRPC

기본 주소는 `http://127.0.0.1:50051`입니다. API는 [virtualvision.proto](../sdk/proto/virtualvision/v1/virtualvision.proto)에 있습니다.

**C#**

```bash
dotnet run --project sdk/csharp/samples/PickAndPlaceClient
```

**Python**

```bash
cd sdk/python && pip install -r requirements.txt && python generate.py && python pick_and_place.py
```

**C++** (vcpkg로 gRPC 설치 필요. 이 샘플은 아직 빌드 검증하지 못했습니다.)

```bash
cmake -S sdk/cpp -B build/cpp -DCMAKE_TOOLCHAIN_FILE=<vcpkg>/scripts/buildsystems/vcpkg.cmake
```

### 재현 가능한 실행 (Lockstep)

`vv serve --mode lockstep`으로 시작하고 `Simulation.JoinLockstep`에 참가하면, 프로그램이 틱에 응답할 때까지 시뮬레이션 시간이 멈춥니다. 틱을 받은 뒤 명령을 보내고 응답하면, 그 명령은 시간이 흐르기 전에 적용됩니다.

## 6. 이전 버전에서 이관

```bash
src/VirtualVision.Cli/bin/Debug/net10.0/vv.exe import path/to/config.json imported
```

화면에서는 도구 모음의 **가져오기** 버튼을 사용합니다. 장비는 텍스트 TCP 디바이스로, 고정 5단계 시퀀스는 시나리오 파일로 변환됩니다.

**동작 변경**: Server 모드는 이제 설정한 `Host`에 바인딩합니다. 기존 기본값은 `127.0.0.1`이라 다른 PC에서는 접속할 수 없습니다. 원격 접속이 필요하면 설정에서 `0.0.0.0` 또는 해당 IP로 지정하세요. 이 포트들은 인증이 없으므로 공장망 노출에 주의해야 합니다.

## 7. 파일 위치

| 내용 | 위치 |
|---|---|
| 프로젝트, 시나리오 | 사용자가 지정 (`.vvproj`, `.json`) |
| 로그 | `%AppData%\VirtualVision\logs` (14일 보관) |
| 크래시 리포트 | `%AppData%\VirtualVision\crash` |
| CAD 변환기 | 패키지: 설치 폴더의 `tools\cad\runtime`. 소스 빌드: `%AppData%\VirtualVision\cad-python` |
| CAD 변환 캐시 | `%AppData%\VirtualVision\cad-cache` |
| 설정 | `%AppData%\VirtualVision\settings.json` (`bridgePort`, `language` 등) |
| 라이선스 | `%ProgramData%\VirtualVision\license.vvlic` |
| 추가 플러그인 | `%ProgramData%\VirtualVision\plugins`. 관리자가 `vv plugins trust`로 허용한 그대로일 때만 불러옵니다(파일이 바뀌면 다시 허용). 허용 목록은 `plugins-allowed.json` |

`VIRTUALVISION_DATA` 환경 변수를 설정하면 모든 위치를 한 폴더로 옮길 수 있습니다.

## 8. 측정값의 한계

Windows는 실시간 OS가 아닙니다. 실시간 모드의 타이밍 지터는 상태 표시줄과 리포트에 표시되며, 이 실행 환경에서는 최대 수십 ms까지 관찰되었습니다. 택타임 결과는 로직과 통신 대기 시간 검증용으로 쓰고, PLC 스캔 수준의 하드 리얼타임 검증에는 쓰지 마세요.

첫 사이클은 외부 프로그램이 접속하기까지의 시간을 포함할 수 있으니, 시나리오에 `startsCycle` 또는 준비 단계를 두면 좋습니다.
