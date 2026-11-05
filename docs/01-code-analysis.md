# 단계 1: 코드 분석 리포트

- 분석 대상: `D:\VirtualVision\VirtualVision` 전체 (C# 약 3,300줄, XAML 약 260줄, 커밋 0건)
- 분석일: 2026-11-05
- 검증 방법: 전체 소스 판독 → 스크래치 복사본 빌드 → 수정하지 않은 빌드 결과물로 결함 재현. 작업 폴더의 기존 코드는 변경하지 않았습니다.
- 표기: **재현됨** = 실행해서 확인 / **판독** = 코드를 읽어서 확인(실행하지 않음)

## 요약

현재 코드는 **"TCP 텍스트 라인 프로토콜 시뮬레이터 + 하드코딩된 5단계 시퀀스 + 연동되지 않은 3D 뷰어"** 입니다.
목표 제품의 기반으로 쓸 수 있는 부분은 TCP 재연결 처리와 3D 뷰어이고, 핵심 기능인 가상 디바이스, 가상 시간, 플러그인, 사이클 타임 측정, 외부 연동 SDK는 아직 없습니다.

| 항목 | 상태 |
|---|---|
| 빌드 | VS2026 MSBuild로 성공 (경고 없음). `.sln`에 Core 프로젝트 누락 |
| 실행 | 정상 기동, 탭 5개 표시, Connect 동작 확인 |
| 테스트 | 테스트 프로젝트 없음 (0건) |
| 재현된 결함 | 9건 (앱 크래시 1건 포함) |
| 버전 관리 | 커밋 없음. 분실이나 회귀가 생겨도 되돌릴 기준점이 없음 |

## 1) 현재 아키텍처와 모듈 구조

```mermaid
flowchart TB
    subgraph APP["VirtualVision (WPF, net48, C# 7.3)"]
        MV["MainViewModel<br/>탭 컬렉션"]
        DV["DashboardViewModel<br/>램프, 오류 주입"]
        ETV["EquipmentTabViewModel<br/>장비별 연결, 매크로, 로그"]
        LV["LayoutViewModel<br/>3D 객체, CAD 불러오기"]
        H["HelixToolkit.Wpf"]
    end
    subgraph CORE["VirtualVision.Core (net48)"]
        EP["IEquipmentEndpoint<br/>TcpServer / TcpClient"]
        CS["ClientSession<br/>TcpClient 직접 보유"]
        SM["SessionManager"]
        SEQ["SequenceStateMachine<br/>5단계 하드코딩"]
        WD["WatchdogService"]
        HB["HeartbeatService"]
        LOG["GlobalLogService<br/>메모리 5000건"]
        BUS["WeakReferenceMessenger.Default<br/>프로세스 전역"]
    end
    EXT["외부 프로그램<br/>텍스트 라인 TCP"]
    MV --> DV & ETV & LV
    LV --> H
    ETV --> EP
    DV --> SM
    EP --> CS --> SM
    SEQ --> SM
    WD --> SEQ
    HB --> SM
    CS -- "동기 Send" --> BUS
    BUS --> SEQ & HB & LOG & ETV & DV
    EXT <--> CS
```

| 모듈 | 역할 | 비고 |
|---|---|---|
| `Core/Networking`, `Core/Sessions` | TCP 서버/클라이언트, 1:N 세션, 재시도와 ErrorLocked | 재사용 가치가 가장 높음. 단 문자열 전용 |
| `Core/Framing` | 줄 단위 분리 | 인터페이스가 문자열을 반환해 바이너리 프로토콜 불가 |
| `Core/Sequence` | State 패턴 5단계 시퀀스 | 코드 주석에도 "예제 시퀀스"로 명시 |
| `Core/Watchdog`, `Core/Heartbeat` | 타임아웃, PING/PONG | 실시간 시계에 종속 |
| `Core/Compatibility/TimeProvider` | 주입 가능한 시계 | 가상 시간의 씨앗이지만 실제 구현은 시스템 시계뿐 |
| `VirtualVision/ViewModels`, `Views` | 탭 UI, 대시보드 | 메인 화면이 설비 단위 탭 구조 |
| `VirtualVision/Scene3D` | 기본 도형 3종 생성 | 시뮬레이션과 연결되지 않음 |

## 2) 구현 vs 미구현

| 요구 기능 | 상태 | 현재 내용 |
|---|---|---|
| **가상 PLC** (Modbus, EtherNet/IP, OPC-UA, MC) | 미구현 | "PLC" 탭은 이름만 PLC인 텍스트 TCP 클라이언트 |
| **가상 Camera** (스트림, 트리거, 결과) | 미구현 | 3D 도형만 있음 |
| **가상 Motion** (축, 보간, 원점, 궤적) | 미구현 | 없음 |
| **Digital IO, Robot, Conveyor** | 미구현 | Robot/Conveyor는 3D 도형만 있음 |
| **드라이버 플러그인** | 미구현 | `config.json` 항목으로 탭 추가만 가능. 동적 로딩 없음 |
| 드래그앤드롭 배치 편집 | 미구현 | 추가 버튼과 위치 슬라이더만 있음 |
| 실제 치수 기반 스케일 | 미구현 | 불러온 모델의 최대 치수를 1.2 단위로 자동 정규화해 실제 치수가 사라짐 |
| 레이아웃 저장/불러오기 | 미구현 | 없음 |
| 2D 배치도 | 미구현 | 3D만 있음 |
| 3D 뷰, CAD 메시 불러오기 | 구현 | Helix 기반 |
| 수동 모드 | 부분 | 문자열 수동 송신, 매크로 버튼. 디바이스 단위 조작 없음 |
| 자동 시나리오 | 부분 | 고정 5단계만. 시나리오 정의 불가 |
| 사이클 타임 측정, 통계 | 미구현 | `CycleStartedUtc`는 워치독만 사용. 완료 로그에 소요 시간 없음 |
| 외부 프로그램 연동 | 부분 | 텍스트 TCP로 접속만 가능. gRPC, SDK, 샘플 없음 |
| 안정화 반복 테스트 | 미구현 | 없음 |
| 가상 시간, 결정론적 실행 | 미구현 | 시계 추상화만 있고 실행은 모두 실시간 |
| 이벤트 버스 | 부분 | 메신저 있음. 동기 호출, 전역 인스턴스 |
| 오류 주입 | 부분 | CALC_DATA 지연, NG 강제 송신, 다음 패킷 1회 무시 |
| 로깅 | 부분 | 메모리 5000건, 수동 txt 저장. 파일 로그 없음 |
| 전역 예외 처리 | 미구현 | `DispatcherUnhandledException` 등 처리기 0건 |
| 라이선싱 | 미구현 | 없음 |
| 설정 파일 | 부분 | JSON 로드/기본값 생성. 검증과 스키마 버전 없음 |
| 테스트 | 미구현 | 0건 |

## 3) 코드 품질 및 설계상 문제점

### 3-1. 재현된 결함

| ID | 심각도 | 결함 | 관측 결과 | 위치 |
|---|---|---|---|---|
| B1 | 치명 | 포트가 이미 사용 중일 때 Connect를 누르면 **앱 전체 종료** | 실제 앱에서 Connect 호출 → 종료 코드 `0xE0434352`, 이벤트 로그에 처리되지 않은 `SocketException` | `TcpServerEndpoint.cs:43`, `EquipmentTabViewModel.cs:174`, `App.xaml.cs`(처리기 없음) |
| B2 | 높음 | 클라이언트 하나만 끊겨도 탭이 Disconnected로 바뀜. 리스너는 계속 동작 | 메시지 `Disconnected(client)` 발행 후에도 리스너가 접속을 수락. 다시 활성화된 Connect가 호출하는 `ConnectAsync`는 `SocketException`을 던져 B1로 이어짐 | `EquipmentTabViewModel.cs:150`, `ClientSession.cs:152` |
| B3 | 높음 | 지연 중 ABORT한 사이클이 **되살아남** | ABORT 후 `PickingReadyState` → 700ms 뒤 `AwaitingCompletionState`, ABORT 이후 `CALC_DATA`, `TRACKING_START` 송신 | `CalcDataState.cs:16`, `ISequenceState.cs:15`, `SequenceStateMachine.cs:95` |
| B4 | 높음 | 송신 실패 한 번에 하트비트 루프가 **영구 정지** | "상태는 Connected, 소켓은 닫힘" 경합을 강제 → 이후 정상 세션에 500ms 동안 PING 0건, 미관찰 `ObjectDisposedException` | `HeartbeatService.cs:49`, `HeartbeatService.cs:94` |
| B5 | 높음 | Client 모드 세션이 해제되지 않아 **누수** | 2초간 재연결 64회 → 죽은 세션 64개 잔존. 안정화 시험에서 치명적 | `TcpClientEndpoint.cs:122` (Server는 `TcpServerEndpoint.cs:92`에서 해제) |
| B6 | 높음 | 다른 클라이언트의 PONG이 멈춘 주 세션을 가림 | 침묵하는 주 세션: 단독이면 종료됨, 다른 클라이언트가 PONG을 보내면 종료되지 않음 | `HeartbeatService.cs:40`, `HeartbeatService.cs:63` |
| B7 | 중간 | 보조 클라이언트 입력이 시퀀스를 구동하고 응답은 주 세션으로 감 | B가 `PICKING_READY` 송신 → A가 `CALC_DATA` 수신, B는 수신 없음 | `SequenceStateMachine.cs:70`, `SequenceContext.cs:59` |
| B8 | 중간 | CR+LF 체크박스가 연결된 세션에 적용되지 않음 | `AutoAppendCrLf=false` 설정 후에도 전송 바이트가 `X\r\n` | `EquipmentTabViewModel.cs:63`, `EquipmentEndpointBase.cs:59` |
| B9 | 중간 | Server 모드가 `Host` 설정을 무시하고 **모든 인터페이스에 개방** | 설정 `127.0.0.1` → 실제 리스너 `0.0.0.0`. 인증 없는 제어 포트가 공장망에 노출될 수 있음 | `TcpServerEndpoint.cs:42`, `EquipmentEndpointFactory.cs:30` |

B1의 대조 실험: 포트가 비어 있을 때는 같은 조작으로 앱이 유지되고 `0.0.0.0:30000`이 리스닝됩니다.
B4는 드문 경합입니다. 재현에서는 소켓을 먼저 닫아 강제로 만들었으며, 자연 발생 빈도는 측정하지 않았습니다.

### 3-2. 판독으로 확인한 문제

| ID | 범주 | 문제 | 영향 | 위치 |
|---|---|---|---|---|
| R1 | 측정 신뢰성 | 소켓 수신 스레드가 로그 한 줄마다 `Dispatcher.Invoke`로 UI를 **동기 대기** | UI가 느리면 수신이 지연되어, 측정 도구가 측정값을 왜곡함 | `ClientSession.cs:157`, `EquipmentTabViewModel.cs:164`, `GlobalLogViewModel.cs:37` |
| R2 | 확장성 | `IMessageFramer.Feed`가 `string` 반환, `SendAsync(string)` | 인터페이스 주석과 달리 Modbus, MC 같은 바이너리 프로토콜 불가 | `IMessageFramer.cs:11`, `ClientSession.cs:25`, `ClientSession.cs:63` |
| R3 | 결합도 | `ClientSession`이 `TcpClient`를 직접 소유 | 소켓 없이 테스트 불가, IPC/메모리 전송 추가 불가 | `ClientSession.cs:22` |
| R4 | 동작 | CalcData 지연 중 수신 메시지를 조용히 버림 | 빠른 응답이 유실되어 워치독 타임아웃까지 멈춤 | `CalcDataState.cs:24` |
| R5 | 동작 | 장비가 보낸 NG를 시퀀스가 처리하지 않음 | NG 경로를 검증할 수 없음 | `AwaitingCompletionState.cs:34` |
| R6 | 동작 | `TRACKING_DONE`이 단계 타이머를 리셋하지 않음 | 2개 응답 대기 전체에 단계 타임아웃 하나만 적용 | `AwaitingCompletionState.cs:21` |
| R7 | 동작 | ErrorLocked는 Client 재시도 소진에서만 발생 | 기본 구성인 Server 장비는 워치독/하트비트 실패에도 알람 램프가 켜지지 않음. `HeartbeatService` 주석의 설명과 불일치 | `TcpClientEndpoint.cs:72`, `HeartbeatService.cs:17` |
| R8 | 동작 | 리스닝만 해도 상태가 Connected | 접속 0건인데 "Connected"로 표시 | `TcpServerEndpoint.cs:44` |
| R9 | 안정성 | 워치독/하트비트/수신 루프가 fire-and-forget, 예외가 사라짐 | 백그라운드 서비스가 조용히 멈출 수 있음 | `App.xaml.cs:38`, `WatchdogService.cs:31` |
| R10 | 안정성 | 줄바꿈 없는 입력에 버퍼 상한 없음 | 오동작 상대가 메모리를 무제한 소비 가능 | `LineFramer.cs:17` |
| R11 | 안정성 | 접속 실패한 `TcpClient`를 닫지 않음 | 재시도가 쌓이면 핸들이 GC 시점까지 남음 | `TcpClientEndpoint.cs:110` |
| R12 | 안정성 | `config.json` 파싱 오류가 `async void OnStartup`에서 발생, 검증 없음 | 설정 오타 시 안내 없이 종료. 중복 Id/포트 미검출 | `ConfigLoader.cs:39`, `App.xaml.cs:20` |
| R13 | 상용화 | 설정을 exe 옆에 저장 | Program Files 설치 시 쓰기 권한 실패 | `App.xaml.cs:25`, `ConfigLoader.cs:47` |
| R14 | 테스트 | `WeakReferenceMessenger.Default` 전역 사용 | 인스턴스 간 격리 불가 | `ServiceCollectionExtensions.cs:28` |
| R15 | 테스트 | ViewModel이 `MessageBox`, 파일 대화상자, `Application.Current`, `Model3D`에 직접 의존 | UI 없이 ViewModel 단위 테스트 불가 | `LayoutViewModel.cs:81`, `LayoutObjectViewModel.cs:33`, `GlobalLogViewModel.cs:50` |
| R16 | 품질 | 예외를 삼키는 빈 catch | 모드 전환 실패가 사용자에게 보이지 않음 | `EquipmentTabViewModel.cs:230` |
| R17 | 구조 | 시퀀스 단계가 enum과 UI switch에 고정 | 시나리오 추가 때마다 코드 변경 필요 | `SequenceStepId.cs:4`, `SequenceStepViewModel.cs:27` |
| R18 | 구조 | 3D 레이아웃과 장비/시뮬레이션이 완전히 분리 | 배치와 로직을 함께 검증할 수 없음 | `LayoutViewModel.cs:16` |
| R19 | 구조 | Core가 MVVM 패키지에 의존 | 도메인 계층이 UI 툴킷에 묶임 | `VirtualVision.Core.csproj:55` |
| R20 | 빌드 | `.sln`에 Core 누락, 구형 csproj, C# 7.3 | IDE에서 Core가 솔루션 항목으로 보이지 않음. 소스 생성기, 최신 언어 기능 사용 불가 | `VirtualVision.sln:6` |

### 3-3. 기존 결정의 타당성 점검

| 코드에 남은 전제 | 현재 환경 | 판단 |
|---|---|---|
| VS2017 호환을 위해 MVVM을 수작업 작성, C# 7.3 | VS2026 설치됨, 기존 솔루션 빌드 성공 | 전제 해소 가능. **단, 다른 개발자나 고객사가 VS2017에 묶여 있는지 확인 필요** |
| `Compatibility.TimeProvider` 직접 구현 | .NET 8 이상은 `System.TimeProvider` 내장 | 이전 시 `using System;`과 함께 쓰는 파일에서 이름 충돌 발생. 제거 대상 |
| .NET Framework 4.8 | 요구사항은 .NET 8, 이 PC의 런타임은 9/10만 있음 | 대상 프레임워크 결정 필요 (설계안 D-01) |

## 4) 리팩토링 및 신규 개발 우선순위

| 순위 | 영역 | 내용 | 근거 |
|---|---|---|---|
| **P0** | 기준선 확보 | 기준 커밋, `.sln` 수정, .NET 이전, 테스트 프로젝트, 재현 코드를 회귀 테스트로 전환 | 이후 모든 변경의 안전망 |
| **P0** | 결함 수정 | B1~B9, R1, R9, 전역 예외 처리 | 크래시와 측정 왜곡이 있는 상태로는 검증 도구로 신뢰할 수 없음 |
| **P1** | 핵심 추상화 | `Abstractions`, 시뮬레이션 엔진(가상 시간, 이벤트 큐), 바이트 기반 전송 | 나머지 전부가 의존 |
| **P1** | 드라이버 | 플러그인 로더, PLC/Motion/Camera 각 1개, 기존 TCP 기능의 드라이버화 | 제품의 정체성 |
| **P1** | 시나리오 | 시나리오 러너, 기존 5단계 이관, 사이클 타임, 통계, 안정화 러너 | 핵심 가치인 택타임과 안정성 검증 |
| **P2** | 외부 연동 | gRPC 서버, C#/Python/C++ 샘플 | 고객 코드를 연결하는 경로 |
| **P2** | UI | 레이아웃 모델과 저장, 2D 편집기, 메인 화면 재구성 | 도메인이 안정된 뒤 UI를 붙여야 재작업이 적음 |
| **P3** | 상용화 | Serilog, 설정 계층, 라이선스, 설치 패키지 | 기능이 안정된 뒤 |
| **P3** | 프로토콜 확장 | MC 3E, S7, OPC-UA, 실기 어댑터 | 고객 우선순위 확인 후 |

설계안과 구현 순서는 [02-architecture-design.md](02-architecture-design.md)를 참고하세요.
