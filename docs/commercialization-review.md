# 상용화 검토 보고서

기준일: 2026-11-15. 브랜치 `feature/platform-foundation`, 커밋 `a7e98c2`.
독자: 개발자 본인. 판매 형태(파일럿 납품, 정식 패키지 판매)는 아직 정해지지 않았으므로 두 경우를 나눠 판단했습니다.

[상용화 점검 목록](07-commercialization.md)(2026-11-10 기준)을 출발점으로 삼았습니다. 그 문서가 "완료"로 적은 항목을 코드와 테스트로 다시 확인하고, 그 문서에 없는 위험과 경쟁 제품과의 차이를 더했습니다.

표기:
- **[확인]** 코드, 테스트, 실행 결과로 직접 확인한 사실
- **[추정]** 코드에서 추론했지만 실제 환경에서 확인하지 못한 내용
- **[판단]** 사실을 바탕으로 한 의견
- 심각도: **차단**(이것 없이는 해당 단계로 출시 불가) / **높음** / **중간** / **낮음**
- 작업 규모: **S** 하루 안팎 / **M** 며칠 / **L** 1주 이상 (추정)

---

## 요약

1. **기술 기반은 판매 수준에 가깝습니다.** 경고 0개 빌드(`TreatWarningsAsErrors`), 테스트 618건 중 615건 통과(3건은 실제 CAD 파일이 있어야 실행), 결정론을 빌드 오류로 강제하는 분석기, 30분 실시간 측정과 메모리 누수 수정 기록까지 있습니다.
2. **판매를 막는 것은 코드보다 법무와 키입니다.** MX 대체 DLL의 Mitsubishi 약관 검토, 판매용 약관, 라이선스 공개키(현재 `null`), 코드 서명 인증서가 모두 없습니다.
3. **새로 찾은 안전 위험이 하나 있습니다.** MX 자동 연결이 실패하거나 무료판이라 거부되어도 실행은 그대로 진행되고, 상태 표시줄 메시지만 남습니다. 고객 프로그램이 진짜 MX Component로 실제 PLC에 접속할 수 있는 상태에서 시나리오가 돌 수 있습니다. (2026-11-15 부분 조치: 이 상태에서는 시나리오의 `launch` 단계가 MX Component 프로그램을 시작하지 않고, 경고를 표시합니다. 직접 실행한 프로그램은 막지 못합니다. R05 참고)
4. **이 저장소에는 CI가 없습니다.** 1인 개발에서 회귀를 잡는 장치가 개발 PC의 수동 `dotnet test`뿐입니다. 고객용 CI 예제(`samples/ci`)는 있습니다.
5. **경쟁 제품과는 겨루는 영역이 다릅니다.** 대형 제품(Siemens, Rockwell, Visual Components, Mitsubishi Gemini)은 PLC 로직과 3D 물리를 검증합니다. VirtualVision의 강점은 PC 쪽 장비 프로그램(MX Component, RealSense, 텍스트 TCP)을 **다시 빌드하지 않고** 연결하고, 결정론적으로 무인 반복 실행하는 것입니다. 이 방향을 유지하는 것이 유리합니다 [판단].
6. **판매 첫 라이선스를 발급하기 전에 PC ID 형식을 확정해야 합니다.** PC 이름이 들어가 있어 이름만 바꿔도 라이선스가 무효가 되며, 발급 후에 바꾸면 호환 처리가 필요합니다.

### 영역별 상태

| 영역 | 파일럿 납품 기준 | 정식 판매 기준 | 핵심 근거 |
|---|---|---|---|
| 기능 완성도 | 준비됨 | 보완 필요 | 7개 드라이버 동작. OPC UA, S7, 로봇 동작, GenICam 카메라 없음 |
| 안정성과 정확성 | 보완 필요 | 보완 필요 | MX 자동 연결 실패 시 실행 계속(R05), 실제 PLC 대조 없음(R07) |
| 테스트와 품질 | 보완 필요 | 보완 필요 | 618건 테스트, CI 없음(R06), 버전 간 트레이스 해시 고정 테스트 없음(R16) |
| 성능 | 준비됨 | 보완 필요 | 30분 실시간과 100대 화면 측정 있음. 8시간 측정과 합격 기준 없음(R18) |
| 보안 | 준비됨 | 보완 필요 | loopback 고정, 플러그인 허용 목록. 서명 없음(R04) |
| 배포와 운영 | 보완 필요 | 차단 요소 | 서명 없음(R04), 깨끗한 PC 설치 미확인(R08), 공개키 없음(R02) |
| 법무와 라이선스 | 차단 요소 | 차단 요소 | Mitsubishi 약관 검토(R01), 약관 초안(R03) |
| 사용성과 문서 | 준비됨 | 보완 필요 | 한/영 화면과 문서, 영어 검수 전. 문서 수치 일부 오래됨(R22) |
| 유지보수성 | 보완 필요 | 보완 필요 | 1,000줄이 넘는 클래스 3개(R15) |

---

## 1. 검증 결과

이번 검토에서 직접 실행했습니다 [확인].

| 항목 | 결과 |
|---|---|
| `dotnet build VirtualVision.sln` | 성공. 경고 0개, 오류 0개, 29초 |
| `dotnet test VirtualVision.sln` | 전체 618건: 통과 615, 실패 0, 건너뜀 3 |
| 건너뛴 테스트 | `RealCadFileTests.Step_D555_MatchesPublishedSize`, `Kernel_ConvertsEveryDeclaredUnitToMillimeters`, `Step_MG400Assembly_MatchesPublishedBase` (실제 CAD 파일과 변환기가 있어야 실행) |
| MX 대체 DLL 테스트 | 건너뛰지 않고 실행됨 (`artifacts/mxshim/x86`, `x64`가 빌드되어 있음) |

프로젝트별 테스트 수: Engine 22, App 119, Bridge 14, Application 192, RealSense 4(net48), Drivers 157, Infrastructure 110.

확인하지 못한 것: 깨끗한 PC에서의 MSI 설치와 제거, 실제 Mitsubishi PLC 대조, 코드 서명 후 SmartScreen과 백신 동작, 8시간 실시간 실행. 모두 하드웨어, 인증서, 별도 PC가 필요합니다.

---

## 2. 현재 구성

### 2.1 구성도

```mermaid
flowchart TB
    subgraph Hosts["실행 호스트"]
        App["App.Wpf<br/>VirtualVision.exe"]
        Cli["Cli<br/>vv.exe"]
    end
    subgraph Core["핵심 계층"]
        Bridge["Bridge.Grpc<br/>gRPC 서버 (loopback)"]
        Appl["Application<br/>프로젝트, 시나리오, 실행 제어,<br/>CAD, 소스 분석(Roslyn)"]
        Infra["Infrastructure<br/>플러그인 로더, 라이선스, 로그,<br/>MX 등록, 외부 프로그램 호스트"]
        Engine["Engine<br/>결정론적 이벤트 루프"]
        Abs["Abstractions<br/>계약 (의존성 없음)"]
    end
    subgraph Plugins["plugins/ (런타임 로드, 각자 AssemblyLoadContext)"]
        P1["Plc.Modbus"]
        P2["Plc.Melsec (MC 3E/4E)"]
        P3["Motion.Virtual"]
        P4["Camera.Virtual"]
        P5["Io.Virtual (+Cdio Face)"]
        P6["GenericTcp"]
        P7["Equipment"]
    end
    subgraph Standins["고객 프로그램 쪽 대체 모듈"]
        Mx["MxShim (C++/ATL COM)<br/>MX Component 대체"]
        Rs["RealSense (net48)<br/>Intel.RealSense.dll 대체"]
        Cdio["Cdio (C++)<br/>Contec DIO 대체"]
    end
    subgraph Ext["외부 프로그램"]
        Sdk["SDK 클라이언트<br/>C#, Python, C++"]
        Cust["고객 장비 프로그램"]
    end
    Tools["판매자 도구 vvlic<br/>(패키지 제외)"]

    App --> Bridge
    App --> Appl
    Cli --> Bridge
    Cli --> Appl
    Bridge --> Appl
    Appl --> Engine
    Appl --> Infra
    Engine --> Abs
    Infra --> Abs
    Plugins -.->|"Abstractions만 참조"| Abs
    Infra -.->|"런타임 로드"| Plugins
    Sdk -->|gRPC| Bridge
    Cust -->|"Modbus / MC / 텍스트 TCP"| Plugins
    Cust -->|COM 호출| Mx
    Mx -->|MC 프로토콜| P2
    Cust --> Rs
    Cust --> Cdio
    Cdio -->|TCP| P5
    Tools --> Infra
```

### 2.2 프로젝트와 규모

전체 약 47,000줄(생성 코드 포함) [확인].

| 프로젝트 | 역할 | 비고 |
|---|---|---|
| `Abstractions` | 디바이스, 드라이버, Capability, Face 계약 | 외부 의존성 없음 [확인] |
| `Engine` | 이벤트 루프, 가상 시간, 오류 주입 | `EnforceDeterminism` 적용 |
| `Application` | 프로젝트, 시나리오, 통계, 실행 제어, CAD, 소스 분석 | `EnforceDeterminism` 적용. `Infrastructure`와 `Microsoft.CodeAnalysis.CSharp`(Roslyn) 참조 |
| `Infrastructure` | 플러그인, 라이선스, 로그(Serilog), MX 등록, 외부 프로그램 실행과 증거 수집(ClrMD) | |
| `Bridge.Grpc` | 외부 프로그램용 gRPC API(ASP.NET Core) | |
| `App.Wpf` | 화면(CommunityToolkit.Mvvm, HelixToolkit 3.x) | |
| `Cli` | `vv` (run, soak, serve, mx, cad, diag, license 등) | |
| `RealSense` | Intel RealSense .NET 래퍼 대체(net48) | 어떤 호스트도 참조하지 않는 독립 DLL |
| `native/MxShim`, `native/Cdio` | MX Component, Contec DIO 대체 네이티브 DLL | `tools/mxshim/build.ps1`로 별도 빌드 |
| `plugins/*` (7개) | 가상 장비 드라이버 | `artifacts/plugins/`로 빌드, 결정론 분석기 적용 |
| `tools/license` | `vvlic` 라이선스 발급 | 패키지에 넣지 않음 |

### 2.3 의존 방향

- 설계 문서의 규칙("안쪽 `Abstractions`, `Engine`은 UI, 네트워크, 벤더 SDK를 참조하지 않음", [02-architecture-design.md:78](02-architecture-design.md))은 지켜지고 있습니다 [확인]. `Engine`은 `Abstractions`만 참조합니다.
- 플러그인은 `Abstractions`를 `Private="false" ExcludeAssets="runtime"`으로 참조해, 호스트의 단일 사본을 공유합니다(`Directory.Build.targets:9-12`) [확인].
- 호스트(App, Cli)가 플러그인을 참조하는 것은 빌드 순서용이며 `ReferenceOutputAssembly="false"`입니다(`App.Wpf.csproj:25-32`) [확인]. 플러그인 구조가 실제로 런타임 로드로 동작합니다.
- 일반적인 계층 구조와 다른 점: `Application`이 `Infrastructure`를 직접 참조합니다. 지금 규모에서는 문제가 되지 않지만, 라이선스나 MX 등록 같은 Windows 전용 코드가 `Application`의 테스트와 실행 경로에 섞입니다(R26) [판단].

### 2.4 플러그인 로딩

- 플러그인마다 `AssemblyLoadContext`를 두고, 실패한 플러그인은 건너뛰고 이유를 보고합니다(`PluginLoader.cs:50-56`) [확인].
- 같은 프로세스에서 격리 없이 실행됩니다. 네이티브 충돌을 일으킬 수 있는 벤더 SDK는 별도 프로세스 호스트가 필요하지만 아직 없습니다(C37) [확인].
- 기계 공용 폴더(`%ProgramData%\VirtualVision\plugins`)의 플러그인은 `vv plugins trust`로 허용한 파일 그대로일 때만 로드합니다(`PluginLoader.LoadAll`의 `allowList`) [확인].
- `plugin.json`의 `RequiredLicenseFeature`로 라이선스별 플러그인 제한이 가능합니다(`LicenseService.cs:140-144`) [확인].

### 2.5 빌드, 패키지, 설치

- `build/publish.ps1`: Release, `win-x64`, self-contained 게시(`publish.ps1:125`), MX 대체 DLL, CAD 변환기 런타임, 문서, 약관, 고지문을 모아 zip을 만들고 `-Installer`로 MSI를 만듭니다 [확인].
- 약관 파일이 초안이면 패키지를 만들지 않습니다. `-AllowDraftTerms`로만 내부 빌드 가능(`publish.ps1:78-85`) [확인]. 좋은 안전장치입니다.
- MSI(`installer/Package.wxs`): `perMachine` 설치, `MajorUpgrade`, 설치 폴더 권한 제한(`Package.wxs:54`), 제거 시 `vv mx uninstall`과 `--all-users` 실행(`Package.wxs:72-74`) [확인].
- 코드 서명 단계는 스크립트에 없습니다 [확인].
- 이전 패키지 3개(`test.38`, `test.48`, `test.63`)가 `artifacts/publish`에 남아 있습니다. `.gitignore` 대상이라 저장소에는 들어가지 않습니다 [확인].

### 2.6 라이선스 흐름

```mermaid
flowchart LR
    Seller["판매자: vvlic keygen / sign<br/>(개인키는 저장소 밖)"] -->|license.vvlic| Customer["고객: vv license install<br/>또는 도움말 > 라이선스 설치"]
    Customer --> File["%ProgramData%\VirtualVision\license.vvlic"]
    File --> Svc["SignedLicenseService<br/>RSA-PSS SHA-256 서명 확인<br/>PC ID, 만료일, 업데이트 기간"]
    Key["ProductLicenseKey.PublicKeyPem<br/>(현재 null)"] --> Svc
    Svc --> Policy["ILicensePolicy<br/>정식: FreeEditionPolicy<br/>테스트/개발: EvaluationFirstPolicy"]
    Policy --> Ed["ProductEdition<br/>장비 5대, gRPC 1개, 기능 제한"]
```

- 서명 방식(RSA 3072, PSS, 페이로드를 바이트 그대로 서명)은 적절합니다(`LicenseService.cs:151-170`) [확인].
- 공개키가 `null`이라 현재 어떤 빌드도 라이선스를 인정하지 않습니다(`LicenseService.cs:239`) [확인].
- 코드 주석이 이미 밝히듯 .NET 프로그램은 패치로 우회할 수 있으므로 "정직한 고객용" 장치입니다(`LicenseService.cs:100-101`) [확인]. 이 판단에 동의합니다 [판단].

---

## 3. 영역별 분석

### 3.1 기능 완성도

[확인]
- 가상 장비 7종: Modbus TCP PLC(FC 1, 2, 3, 4, 5, 6, 15, 16), Mitsubishi MC(3E/4E, 바이너리/ASCII), 모션, 카메라, 디지털 IO(Contec DIO Face 포함), 텍스트 TCP, 일반 장비.
- 고객 프로그램 쪽 대체 모듈 3종: MX Component(COM, x86/x64), RealSense(.NET), Contec DIO(네이티브).
- 시나리오 실행, 반복, 안정화(`soak`), JUnit 출력, HTML 리포트, 고장 주입, 소스 분석으로 연결 정보 추출.
- 미완성 표시(`TODO`, `NotImplementedException`)는 소스에 없습니다. `NotSupportedException`은 WPF 변환기의 `ConvertBack`과 알 수 없는 단계 처리에만 있습니다.

없는 것 ([05-status.md](05-status.md) 미구현 표와 일치) [확인]:
- 별도 프로세스 드라이버 호스트(32비트, net48 벤더 SDK 격리)
- 로봇, 컨베이어 동작 모델, 물리, 로봇 도달 범위
- OPC UA, Siemens S7, EtherNet/IP (Q11 미정)
- GenICam/GigE Vision 카메라 에뮬레이션 (목표 고객의 카메라가 DALSA, Basler임, Q5)
- 트레이스 파일 저장과 재생, 실시간 입력 기록

### 3.2 안정성과 정확성

**MX 자동 연결이 실패해도 실행이 계속됨 (R05, 높음)** [확인]
- `MxAutoConnect.Begin`은 다른 프로그램의 리디렉션, DLL 없음, DLL 사용 중, 등록 실패 때 `connected: false`와 메시지를 돌려줍니다(`MxAutoConnect.cs:65-95`).
- 앱은 이 메시지를 상태 표시줄과 로그에만 남기고 실행을 계속합니다(`App.xaml.cs:238-245`). CLI도 콘솔에 한 줄 쓰고 계속합니다(`Cli/Program.cs:532-538`).
- 무료판에서 MX 기능이 거부될 때도 같습니다(`App.xaml.cs:232-236`).
- [추정] 이때 고객의 MX Component 프로그램은 진짜 MX Component로 연결됩니다. 그 PC에 실제 PLC로 가는 통신 설정이 있으면, 사용자는 가상 PLC를 시험한다고 생각하는 동안 실제 설비에 명령을 보낼 수 있습니다. 릴리스 노트는 반대 방향 위험(생산 PC에 설치하면 모든 MX 프로그램이 가상으로 감, `release-notes.md:38`)만 경고합니다.
- 조치: 프로젝트에 가상 MELSEC PLC가 있고 외부 프로그램이 MX를 쓰는데 연결이 되지 않았으면, 실행을 막거나 명시적 확인을 받습니다. 가능하면 외부 프로그램 호스트(`Win32ProgramHost`)가 실행한 프로세스에 대체 DLL이 실제로 로드되었는지 모듈 목록으로 확인한 뒤 시나리오를 시작합니다.

**결정론** [확인]
- `BannedSymbols.txt`가 `DateTime.Now`, `Stopwatch`, `Task.Delay`, `Random`, `Guid.NewGuid`를 Engine, Application, 플러그인에서 빌드 오류로 막습니다.
- 같은 빌드 안에서 같은 시드면 해시가 같은지는 여러 테스트가 확인합니다.
- **버전 간 해시 고정은 확인하지 않습니다(R16, 중간).** 테스트에 고정된 기대 해시 값이 없습니다. 고객이 CI에서 트레이스 해시를 기준값으로 쓰면, 엔진이나 드라이버의 이벤트 문자열이 바뀌는 업데이트마다 고객 CI가 깨집니다. 해시가 바뀌는 변경을 잡아내는 고정 해시 테스트를 두고, 바뀔 때는 릴리스 노트에 적는 규칙이 필요합니다 [판단].

**오류 처리** [확인]
- 모든 예외를 삼키는 `catch`는 소스 전체에 1곳뿐이고, 대부분 `catch (Exception ex) when (ex is ...)`로 범위를 좁혔습니다.
- `async void`는 3곳(WPF 이벤트 처리기)입니다.
- 동기 대기(`GetAwaiter().GetResult()`)는 CLI 진입점과 `SimulationEngine.cs:310`(Dispose 경로)에만 있습니다. UI 스레드 교착 위험은 보이지 않습니다.
- 원자적 저장, 1분 복구본, 비정상 종료 후 안내가 구현되어 있습니다(07 문서 C10, C18).

**실기 대조** [확인]: Mitsubishi MC와 MX 대체는 매뉴얼과 제3자 클라이언트로만 검증했습니다([05-status.md:109-112](05-status.md)). 판매 주장("다시 빌드하지 않고 연결")의 핵심이라 정식 판매 전 필수입니다(R07).

### 3.3 테스트와 품질

[확인]
- 618건 테스트, 경고를 오류로 처리, 공개 멤버 XML 문서 필수, NuGet 감사(`NuGetAudit`) 켜짐(`Directory.Build.props`).
- UI 스모크 테스트(`tools/smoke`, 한/영)와 성능 도구(`tools/perf`)가 있으나 수동 실행입니다.
- **저장소 CI 없음 (R06, 높음).** `.github/` 등 CI 설정이 없습니다. 고객용 예제(`samples/ci/github-actions.yml`, `Jenkinsfile`)만 있습니다.
- 간헐 실패 테스트 `GenericTcpTests.Heartbeat_Answered_StaysHealthy`(`GenericTcpTests.cs:345`)는 30ms 간격 실제 TCP 타이밍에 의존합니다. 이번 실행에서는 통과했습니다. CI를 붙이면 가장 먼저 문제가 될 테스트입니다(R17).
- `Engine.Tests`는 22건으로 적지만, 결정론 검증은 Application과 Drivers 테스트에도 퍼져 있습니다 [판단: 당장 문제는 아님].

### 3.4 성능

[확인] [perf-results.md](perf-results.md) 기준
- 30분 실시간(1배속) 실행: 347사이클 모두 성공, 지터 평균 0.05ms, 최대 36ms, private 메모리 14→31.6MB. Modbus 요청마다 메모리가 쌓이던 누수를 측정으로 찾아 고친 기록이 있습니다(커밋 `282705a`).
- 부하: Modbus TCP 50연결, gRPC 10클라이언트, 60초.
- 화면: 장비 100대, 100만 삼각형 메시 10대.
- README의 "28시간 분량을 2초 안에"는 `vv soak` 20,000사이클 1.6초 결과가 뒷받침합니다(05-status 검증 표).

남은 것: 8시간 실시간 측정, 합격 기준(Q7), 다른 PC에서의 접속(R18). Windows 지터 때문에 PLC 스캔 수준 검증에 쓰지 말라는 제한은 릴리스 노트에 이미 있습니다(`release-notes.md:37`).

### 3.5 보안

[확인]
- gRPC는 loopback에만 바인딩하고 인증이 없습니다(`GrpcBridgeHost.cs:57-59`). 무료판 동시 연결 제한은 HTTP/2 연결 수로 셉니다(`GrpcBridgeHost.cs:71`).
- 장비 Face(Modbus, MC, 텍스트 TCP, Cdio)는 설정한 주소에 바인딩하며 기본값은 loopback입니다(B9). 사용자가 `0.0.0.0`으로 바꾸면 인증 없는 장비 에뮬레이터가 공장망에 열립니다. 원래 프로토콜에 인증이 없으므로 제품 결함은 아니지만, 연결 점검 화면에서 경고를 띄우는 것이 좋습니다(R21) [판단].
- 플러그인: 허용 목록 방식, 서명 검증은 인증서 확보 후(07 문서 C29).
- 라이선스: PC ID가 `PC 이름 + MachineGuid`의 해시입니다(`LicenseService.cs:87-96`). 만료 판정은 PC 시계 기준이라 시계를 되돌리면 평가판 30일을 늘릴 수 있습니다(`LicenseService.cs:209`) (R11).
- **백신과 EDR 오탐 위험 (R04의 일부)** [추정]: 이 제품은 HKCU에 COM `TreatAs` 리디렉션을 쓰고(`MxAutoConnect`), 다른 프로세스를 잠깐 멈추고 스택을 읽고(`ProcessEvidence`, ClrMD), 네이티브 대체 DLL을 고객 프로세스에 로드시킵니다. 서명 없이 이 동작들이 겹치면 기업 보안 솔루션에 차단될 가능성이 높습니다. 07 문서는 코드 서명을 P1로 두었지만, 고객 회사 PC에서 쓰는 파일럿에도 사실상 필요합니다 [판단].

### 3.6 배포와 운영

[확인]
- self-contained 게시라 .NET 설치가 필요 없습니다. zip 243MB, 풀면 약 780MB이며 대부분 CAD 변환기입니다(05-status:26).
- 버전, 빌드 번호, 커밋이 제목, 정보 창, 로그, 크래시 보고서, `vv version`에 나옵니다.
- 진단 zip(`vv diag`), 문제 보고 메뉴, 수동 새 버전 확인이 있습니다. 문제 보고 창구(`-SupportContact`)와 업데이트 피드(`-UpdateUrl`)는 미정입니다.
- 깨끗한 PC 설치, MSI 실제 설치와 제거는 확인하지 않았습니다([05-status.md:118,123](05-status.md)) (R08).
- [추정] MSI 제거 시 `vv mx uninstall`(사용자 단위)은 제거를 실행한 사용자 기준으로 동작합니다. 다른 Windows 사용자가 자동 연결 중 비정상 종료로 남긴 등록은 그 사용자가 다음에 VirtualVision을 실행해야 정리되는데, 제거된 뒤에는 실행할 수 없습니다(R24).
- 사용 통계가 전혀 없습니다. 오프라인 공장을 고려한 의도적 선택입니다. 다만 무료판으로 사용자를 모으는 판매 계획(07 문서)에서는 무료판 사용자 수와 전환율을 알 방법이 없습니다(R25) [판단].

### 3.7 법무와 라이선스

[확인] 코드와 문서 기준. 법률 판단은 아닙니다.
- MX 대체 DLL은 MX Component의 인터페이스 ID, DISPID, 함수 이름을 그대로 씁니다(제품 코드는 포함하지 않음). Mitsubishi 약관 검토가 미착수입니다(C36) (R01).
- 공개 자료로 확인한 관련 사실: Mitsubishi는 MX Component가 동작하는 모든 PC에 런타임 라이선스가 필요하다고 안내합니다([Mitsubishi FAQ](https://www.mitsubishielectric.com/fa/products/software/data-sharing-software/index.html)). 또 다른 Mitsubishi 소프트웨어 사용권 계약에는 리버스 엔지니어링, 디컴파일, 디스어셈블 금지 조항이 있습니다([계약서 예 1](https://www.mitsubishielectric.co.jp/dl/fa/software/trial/plc/0000000475/o_file/bcnp59991563.pdf), [예 2](https://www.mitsubishielectric.com/dl/fa/document/manual/plc/bcn-p5999-1388/bcnp59991388e.pdf)). MX Component 자체의 약관 원문은 찾지 못했습니다. 법무 검토 때 다음을 함께 물어야 합니다 [판단]:
  - 인터페이스 호환 구현이 그 약관의 금지 범위에 들어가는지 (구현 과정에서 제품 바이너리를 분석했는지 여부 포함)
  - MX Component가 설치되지 않은 PC에서 대체 DLL만 등록해 쓰는 경로(05-status:111)가 런타임 라이선스 요구와 충돌하는지
- RealSense 대체 DLL은 어셈블리 이름을 `Intel.RealSense`로 씁니다(`RealSense.csproj:9-10`). Intel 래퍼의 라이선스(오픈소스 여부)와 상표 표기를 같은 검토에 넣어야 합니다 [추정: 원 래퍼가 Apache-2.0일 가능성이 있으나 확인하지 않음].
- 테스트 약관(`legal/test-terms.*.txt`)은 초안이고, 판매 약관(`legal/terms.*.txt`)은 없습니다(R03).
- 오픈소스 고지는 패키지 메타데이터로 자동 생성합니다(`build/third-party-notices.ps1`). CAD 변환기를 포함하면 OpenCascade(LGPL-2.1 예외 조항) 의무가 붙습니다. 법무 확인 전입니다.

### 3.8 사용성과 문서

[확인]
- 시작 화면, 도움말 메뉴, 설정 창, 시나리오 단계 편집기, 연결 점검 화면, 장비 제조사용 따라 하기가 있습니다.
- 한국어와 영어 화면, 영어 문서(`docs/en/`). 원어민 검수 전입니다.
- 문서 수치가 일부 오래되었습니다(R22): [05-status.md:9](05-status.md)의 "461건 중 458건"은 지금 618건입니다. 05-status는 2026-11-09 기준이라 이후 추가된 RealSense 대체, MX 자동 연결이 미구현과 검증 표에 반영되지 않았습니다.
- `ProductLicenseKey` 주석이 키 생성 명령을 `vv license keygen`으로 안내하지만 이 명령은 `vvlic`로 옮겨졌습니다(`LicenseService.cs:235`) (R23).

### 3.9 유지보수성

[확인] 큰 파일:

| 파일 | 줄 수 | 문제 |
|---|---|---|
| `App.Wpf/ViewModels/ShellViewModel.cs` | 1,799 | 화면 전체 상태, 실행, 저장, 장비 목록이 한 클래스에 있음 |
| `Application/Scenarios/ScenarioRunner.cs` | 1,220 | 단계 종류별 실행이 한 클래스에 있음. 새 단계 추가 시 이 파일을 계속 키움 |
| `Cli/Program.cs` | 1,190 | 모든 하위 명령이 한 파일 |
| `native/VirtualVision.MxShim/MxCore.cpp` | 1,541 | 대응 함수가 많아 자연스러운 크기 [판단] |

1인 개발에서 당장 막히는 문제는 아니지만, 이 세 클래스가 앞으로 기능을 더할 때 가장 자주 충돌하고 회귀를 만들 곳입니다(R15) [판단]. `ShellViewModel`은 실행 제어, 프로젝트 파일, 장비 목록 단위로, `Cli/Program.cs`는 명령별 파일로, `ScenarioRunner`는 단계별 실행기로 나누는 것을 권합니다.

기타 [확인]: 저장소 안 `.claude/worktrees/`에 이전 작업 트리 2개(`infallible-wilson-c3f2ca`, `serene-goldberg-a25645`)가 남아 있습니다. 검색과 빌드 도구가 중복 프로젝트를 볼 수 있습니다.

---

## 4. 경쟁 제품 기능 비교

조사일: 2026-11-15. 웹 공개 자료 기준이며, 가격은 대부분 공개되지 않았습니다. 제3자 블로그의 수치는 확인되지 않은 것으로 표시했습니다.

### 4.1 비교표

| 제품 | 성격 | PLC/장비 연결 | 3D, 물리, 로봇 | 비전 카메라 | 가격 정보 |
|---|---|---|---|---|---|
| **VirtualVision** | PC 쪽 장비 프로그램과 라인 로직 검증, 무인 반복 실행 | Modbus TCP, Mitsubishi MC, 텍스트 TCP, gRPC. MX Component, RealSense, Contec DIO 프로그램은 다시 빌드하지 않고 연결 | CAD 배치(실측), 2D/3D 뷰. 물리, 로봇 동작 없음 | 가상 카메라(이미지 파일), RealSense 대체. GenICam 없음 | 무료판 + 라이선스(가격 미정) |
| Siemens SIMIT + S7-PLCSIM Advanced | 원본 PLC 코드와 드라이브, 센서, 안전 부품 동작 시뮬레이션 | 가상 SIMATIC 컨트롤러, OPC UA | 별도 제품(Process Simulate, NX MCD)과 조합 | 해당 없음 | 비공개 |
| Rockwell Emulate3D | 3D 에뮬레이션, 가상 시운전 | Rockwell, Siemens, B&R, Beckhoff 인터페이스, OPC UA, MQTT. Logix Echo, PLCSIM Advanced 같은 에뮬레이터 연결 | 3D 물리 | 해당 없음 | 비공개 |
| Visual Components | 3D 라인 시뮬레이션, PLC 검증 | OPC UA, 제조사별 인터페이스, 사용자 정의 인터페이스 | 3D, 로봇 | 해당 없음 | 비공개 |
| Mitsubishi MELSOFT Gemini + Mirror | Mitsubishi 생태계의 3D 시뮬레이터와 PLC 프로그램 시뮬레이션 | GX Works3를 실기처럼 Mirror에 연결, FMI/FMU 시간 동기화 | 3D, 충돌과 간섭 | 해당 없음 | 비공개 |
| WinMOD | 가상 시운전(자동차 라인 사례 다수) | 다수 필드버스 드라이버 모듈 | 신호 수준 위주 | 해당 없음 | 주당 약 €400~800 *(제3자 블로그, 미확인)* |
| realvirtual.io | Unity 기반 디지털 트윈, 가상 시운전 | 무료 CONNECT 브리지 앱, 실제 PLC 연결 시 가상 PLC가 물러나는 구조 | Unity 3D | 해당 없음 | 공개 페이지 있음, 금액 미확인 |
| Factory I/O | PLC 교육용 3D 장면 | Modbus TCP, EtherNet/IP, OPC UA, PLCSIM 등 | 3D 장면 | 해당 없음 | 개인판 약 $129 *(제3자 집계, 미확인)* |
| Basler pylon 카메라 에뮬레이션 / Vision Simulation | 카메라 없이 비전 프로그램 개발 | pylon API로 에뮬레이션 장치 제공, 실패 버퍼 생성 가능 | Vision Simulation은 조명과 광학 포함 (Early Access) | Basler 카메라 한정 | pylon 기본 포함 / 미공개 |

국내 업체는 검색에서 Siemens 제품(NX MCD 등)을 공급하는 업체 외에 독자 가상 시운전 제품을 확인하지 못했습니다. 국내 시장 조사는 별도로 필요합니다.

### 4.2 위치 판단 [판단]

- **겹치지 않는 영역이 분명합니다.** 대형 제품은 "PLC 프로그램과 기계 동작"을 검증합니다. 이미 만든 PC 쪽 프로그램(비전 검사, 장비 제어 PC 앱)을 소스 수정이나 재빌드 없이 가상 장비에 붙여 무인으로 반복 시험하는 제품은 조사 범위에서 보이지 않았습니다. MX Component 대체, RealSense 대체, 소스 분석으로 연결 정보 추출, JUnit과 트레이스 해시가 이 영역을 겨냥합니다.
- **같은 이유로 최대 위험은 법무입니다.** 차별점이 벤더 API 대체에서 나오므로, R01 결과에 따라 핵심 가치가 크게 줄 수 있습니다. MX 대체를 빼고도 팔 수 있는 가치(텍스트 TCP, Modbus, MC 프로토콜 직접 연결, 시나리오 CI)를 따로 정리해 두는 것이 안전합니다.
- **Basler 자체 에뮬레이션과 겹칩니다.** Basler 카메라만 쓰는 고객은 pylon 에뮬레이션으로 충분할 수 있습니다. VirtualVision의 가치는 카메라와 PLC, 모션, IO를 한 시나리오에서 같은 시간축으로 묶는 데 있습니다. DALSA 등 다른 카메라와 섞인 라인을 노리는 것이 맞습니다.
- **Mitsubishi Gemini/Mirror와는 보완 관계로 설명할 수 있습니다.** Mirror는 PLC 프로그램을 시뮬레이션하고, VirtualVision은 그 PLC와 통신하는 PC 프로그램을 시험합니다. 다만 Mitsubishi 생태계에 의존하는 만큼 R01의 검토 결과가 더 중요해집니다.
- **경쟁 제품에 있고 VirtualVision에 없는 것 중 판매에 영향이 큰 것**: OPC UA(거의 모든 경쟁 제품의 공통 인터페이스), Siemens S7 연결, GenICam 카메라. 로봇과 물리는 대형 제품과 정면으로 겨루는 영역이라 우선순위를 낮게 두는 것이 낫습니다.

---

## 5. 개선점 목록

07 문서에 이미 있는 항목은 그 ID를 함께 적었습니다.

| ID | 항목 | 영역 | 심각도 | 근거 위치 | 권장 조치 | 규모 |
|---|---|---|---|---|---|---|
| R01 | MX 대체 DLL의 Mitsubishi 약관 검토 (C36) | 법무 | 차단 | [05-status.md:135](05-status.md), `src/native/VirtualVision.MxShim/` | 3.7절의 두 질문(인터페이스 호환, MX 미설치 PC)을 포함해 법무 검토. 결과 전까지 `publish.ps1 -SkipMx` 패키지를 기본으로 | - |
| R02 | 라이선스 공개키 미설정 (C14) | 배포 | 차단(판매) | `LicenseService.cs:239` | `vvlic keygen`, 공개키 반영, 개인키 오프라인 보관과 백업 절차 문서화 | S |
| R03 | 판매 약관 없음, 테스트 약관 초안 (C35) | 법무 | 차단 | `legal/`, `publish.ps1:78-85` | 테스트 약관 확정(파일럿), 판매 약관과 환불 조건 작성(판매) | - |
| R04 | 코드 서명 없음 (C05) | 배포, 보안 | 높음 (파일럿에도 사실상 필요) | `publish.ps1`에 서명 단계 없음 | 인증서 구입, `publish.ps1`에서 exe, dll, MxShim, Cdio, MSI 서명. 서명 후 주요 백신으로 확인 | S |
| R05 | MX 자동 연결 실패, 거부 시 실행 계속 | 안정성 | 높음 → 중간 (조치 후) | `App.xaml.cs` `ConnectMx`, `Cli/Program.cs` `ConnectMx`, `MxAutoConnect.cs:65-95` | **2026-11-15 조치**: 연결되지 않으면 `SimulationSession.MxNotRouted`에 원인을 기록하고, `launch` 단계가 MX Component를 쓰는 프로그램(`MxUsage`: 실행 파일과 같은 폴더 DLL의 `ActUtlType`/`ActProgType`)을 시작하지 않고 실패 처리. 앱과 CLI에 경고 표시, 사용 안내서와 릴리스 노트 갱신. **남은 것**: 직접 실행한 프로그램은 막지 못함, 실행 중 대체 DLL이 실제로 로드되었는지는 확인하지 않음 | M |
| R06 | 저장소 CI 없음 (C31) | 테스트 | 높음 | `.github/` 등 없음 | 원격 저장소 결정 후 빌드, 테스트, `publish.ps1` 자동화. Windows 러너 필요. MxShim은 C++ 도구 있는 러너 또는 빌드 결과 캐시 | M |
| R07 | 실제 Mitsubishi PLC 대조 검증 없음 (S09) | 정확성 | 높음 | [05-status.md:109-112](05-status.md) | 실제 PLC 1대로 MC 프로토콜, MX 대체 동작(`OnDeviceStatus`, 비트 블록 시작 번호) 대조 | M |
| R08 | 깨끗한 PC 설치, MSI 설치와 제거 미확인 (C01, C04) | 배포 | 높음 | [05-status.md:118,123](05-status.md) | Windows VM 스냅숏에서 [배포 점검표](release-checklist.md) 4장 실행 | S |
| R09 | PC ID에 PC 이름 포함 (C15) | 라이선스 | 높음 (첫 판매 전) | `LicenseService.cs:87-96` | 첫 라이선스 발급 전에 `MachineGuid`만 쓰는 형식으로 확정. 발급 후 바꾸면 호환 처리 필요 | S |
| R10 | 영어 화면과 문서 검수 (C24, C26) | 사용성 | 중간 (영어권 판매 시 높음) | `docs/en/`, `Localization/en.json` | 원어민 검수 | - |
| R11 | 시계 되돌리기로 평가판 연장 가능 | 라이선스 | 중간 | `LicenseService.cs:209` | 마지막으로 본 시각을 데이터 폴더에 기록하고, 크게 거꾸로 가면 경고. 우회 방지가 목적이 아니므로 단순하게 | S |
| R12 | gRPC 원격 접속 불가, 인증 없음 (C30) | 기능, 보안 | 중간 | `GrpcBridgeHost.cs:57-59` | 시험 PC와 비전 PC를 분리하는 고객이 생기면 토큰 인증과 함께 원격 바인딩 옵션 제공 | M |
| R13 | OPC UA 미지원 (Q11) | 기능 | 중간 | 4.1절 비교표 | 출시 후 첫 프로토콜 추가 후보. 라이선스 검토 포함 | L |
| R14 | GenICam/GigE 카메라 에뮬레이션 없음 (C39) | 기능 | 중간 | [06-vendor-connection.md](06-vendor-connection.md) | 목표 고객(DALSA, Basler) 기준으로 우선순위 결정. Basler 단독 고객은 pylon 에뮬레이션과 겹침 | L |
| R15 | 1,000줄이 넘는 클래스 3개 | 유지보수 | 중간 | `ShellViewModel.cs`(1,799), `ScenarioRunner.cs`(1,220), `Cli/Program.cs`(1,190) | 3.9절 기준으로 분리. 기능 추가와 함께 조금씩 | M |
| R16 | 버전 간 트레이스 해시 고정 테스트 없음 | 테스트 | 중간 | 테스트에 고정 기대 해시 없음 | 샘플 시나리오의 해시를 고정한 테스트 추가. 바뀌면 릴리스 노트에 기록하는 규칙 | S |
| R17 | 간헐 실패 테스트 | 테스트 | 중간 (CI 도입 시) | `GenericTcpTests.cs:345` | 타이밍 여유 확대 또는 가상 시간으로 전환. CI 도입 전에 처리 | S |
| R18 | 8시간 실시간 측정과 합격 기준 미정 (C27, Q7) | 성능 | 중간 | [perf-results.md](perf-results.md) | `tools/perf/measure.ps1 -Minutes 480` 실행, 메모리, 핸들, 지터 합격 기준 확정 | S |
| R19 | 별도 프로세스 드라이버 호스트 없음 (C37) | 기능, 안정성 | 중간 | `PluginLoader.cs:50-56` | 32비트, net48 벤더 SDK가 필요한 첫 고객 요구가 생길 때 | L |
| R20 | 로봇, 컨베이어 동작 모델 없음 (C38) | 기능 | 낮음 | [05-status.md:81](05-status.md) | 대형 제품과 정면 경쟁 영역이라 후순위 | L |
| R21 | Face를 모든 인터페이스에 열 때 경고 없음 | 보안 | 낮음 | `TextTcpFace.cs:122`, `CdioFace.cs:77`, `VirtualMelsecPlc.cs:488` | 연결 점검 화면에서 `0.0.0.0` 바인딩 시 경고 | S |
| R22 | 문서 수치와 범위가 오래됨 | 문서 | 낮음 | [05-status.md:9](05-status.md) | 테스트 수(618), RealSense 대체, MX 자동 연결 반영 | S |
| R23 | 키 생성 명령 안내가 오래됨 | 문서 | 낮음 | `LicenseService.cs:235` | `vvlic keygen`으로 수정 | S |
| R24 | MSI 제거 시 다른 사용자의 남은 MX 등록 [추정] | 배포 | 낮음 | `Package.wxs:72-74` | 깨끗한 PC 점검(R08) 때 두 사용자로 확인. 필요하면 제거 안내에 기재 | S |
| R25 | 무료판 사용 현황을 알 방법 없음 | 운영 | 낮음 (판매 전략상 중간) | 텔레메트리 없음 | 자동 전송 대신 선택형 등록(이메일)이나 다운로드, 평가판 발급 수 집계로 전환율 파악 | S |
| R26 | `Application`이 `Infrastructure`와 Roslyn을 직접 참조 | 유지보수 | 낮음 | `Application.csproj` | 지금은 유지. 소스 분석(Roslyn)을 별도 프로젝트로 빼면 핵심 계층이 가벼워짐 | M |
| R27 | 이전 작업 트리와 패키지가 작업 폴더에 남음 | 개발 환경 | 낮음 | `.claude/worktrees/`, `artifacts/publish/` | 정리 (`git worktree remove`) | S |

---

## 6. 우선순위

판매 형태가 정해지지 않았으므로 두 단계로 나눴습니다. 파일럿을 먼저 하더라도 "정식 판매 전" 항목 중 R09는 첫 라이선스 발급 전에 끝내야 합니다.

### 6.1 파일럿 납품(외부 회사 PC에서 시험) 전에 반드시

1. **R01** Mitsubishi 약관 검토. 결과 전에는 MX 대체를 뺀 패키지(`-SkipMx`)로 납품
2. **R03** 테스트 약관 확정
3. **R05** MX 자동 연결 실패 시 실행 차단 (MX 대체를 포함해 납품하는 경우). 시나리오 실행 단계 차단과 경고는 2026-11-15에 구현함
4. **R04** 코드 서명 (고객 회사 보안 정책 때문에 사실상 필요)
5. **R08** 깨끗한 PC에서 설치, 실행, 제거 확인
6. 문제 보고 창구와 사용 기한 결정 (07 문서 "사람이 직접 해야 하는 일")

### 6.2 정식 판매 전에 반드시

1. **R02** 라이선스 키 생성과 공개키 반영
2. **R09** PC ID 형식 확정 (첫 발급 전)
3. **R07** 실제 PLC 대조 검증
4. **R06** 저장소 CI, 그 전에 **R17** 간헐 실패 테스트 처리
5. **R16** 트레이스 해시 고정 테스트 (고객 CI 호환 약속)
6. **R18** 8시간 측정과 합격 기준
7. **R10** 영어 검수 (영어권 판매 시)
8. 판매 약관, 결제 서비스, 구입 안내 주소 (R03, 07 문서)

### 6.3 출시 후 처리해도 되는 것

- 기능 확장: R13 OPC UA → R14 GenICam 카메라 → R12 원격 gRPC → R19 별도 프로세스 호스트 → R20 로봇, 컨베이어 순서를 권합니다. 앞의 두 개는 경쟁 제품 대비 공백이 크고, 뒤로 갈수록 대형 제품과 정면으로 겨루는 영역입니다 [판단].
- 품질: R15 큰 클래스 분리, R26 계층 정리
- 작은 것: R11, R21, R22, R23, R24, R25, R27

---

## 출처

- [Siemens SIMIT](https://www.siemens.com/simit), [Siemens Virtual Commissioning for Machine Builders](https://xcelerator.siemens.com/global/en/all-offerings/solutions/v/virtual-commissioning-for-machine-builders.html)
- [Emulate3D Ultimate 2025 브로셔 (SimPlan)](https://www.simplan.de/wp-content/uploads/Emulate3D-Ultimate-English-2025.pdf), [Emulate3D 2023 플라이어](https://www.simplan.de/wp-content/uploads/Flyer_Emulate3D_EN_2023.pdf)
- [Visual Components Industry 4.0](https://www.visualcomponents.com/industry-4-0/), [Visual Components PLC validation](https://visualcomponents.com/blog/plc-validation-manufacturing)
- [Mitsubishi MELSOFT Gemini 기능](https://us.mitsubishielectric.com/fa/en/products/software/simulation-tools/gemini/features/), [MELSOFT Mirror](https://us.mitsubishielectric.com/fa/en/products/software/simulation-tools/mirror/), [Gemini 백서](https://www.mitsubishielectric.com/fa/topics/2025/11_3dsim/pdf/wp_gemini.pdf)
- [Chalmers 논문: SIMIT와 WinMOD 비교](https://odr.chalmers.se/bitstreams/b409799b-94cc-413a-bdf9-362fc674dba3/download)
- [WinMOD 가격 언급 (제3자 블로그, 미확인)](https://industrialmonitordirect.com/blogs/knowledgebase/virtual-commissioning-software-solutions-for-industrial-automation)
- [realvirtual.io](https://www.realvirtual.io/en/), [realvirtual.io 구매](https://realvirtual.io/en/buy/), [realvirtual.io Web](https://realvirtual.io/en/products/web/)
- [Factory I/O 연결과 가격 (제3자, 미확인)](https://plcprogramming.io/software/factory-io), [Factory I/O 연결 안내 (제3자)](https://industrialmonitordirect.com/blogs/knowledgebase/factory-io-plc-interface-connectivity-guide-and-configuration)
- [Basler pylon Camera Emulation](https://docs.baslerweb.com/camera-emulation), [Basler Vision Simulation](https://www.baslerweb.com/en/innovation/vision-simulation)
- [헬로티: 가상 시운전 기술 기사](https://www.hellot.net/mobile/article.html?no=96369)
- [Mitsubishi MX Component 제품 페이지 (런타임 라이선스)](https://www.mitsubishielectric.com/fa/products/software/data-sharing-software/index.html)
- [Mitsubishi 소프트웨어 사용권 계약 예 1](https://www.mitsubishielectric.co.jp/dl/fa/software/trial/plc/0000000475/o_file/bcnp59991563.pdf), [예 2](https://www.mitsubishielectric.com/dl/fa/document/manual/plc/bcn-p5999-1388/bcnp59991388e.pdf)
