# 단계 2: 아키텍처 및 UI 설계안

- 상태: **승인됨, 구현 완료** (2026-11-05). 실제 구현과 달라진 점과 미구현 항목은 [05-status.md](05-status.md)를 참고하세요.
- 전제: 현황은 [01-code-analysis.md](01-code-analysis.md) 참고
- 코드 조각은 설계 당시의 초안입니다. 실제 계약은 `src/VirtualVision.Abstractions`를 기준으로 합니다.

## 1. 핵심 결정

| ID | 결정 | 근거 | 대안 |
|---|---|---|---|
| D-01 | **.NET 10 LTS** (`net10.0-windows`) **※요구사항과 다름, 승인 필요** | .NET 8은 2026-11-10 지원 종료(5일 후). .NET 10은 2028년 11월까지 지원. 이 PC에 .NET 8 런타임이 없고 10은 있음 | .NET 8: 요구 그대로이나 곧 보안 패치 중단 |
| D-02 | **WPF 유지**, 3D는 HelixToolkit.Wpf 유지 | 기존 자산 재사용. 벤더 SDK가 대부분 Windows 중심이라 크로스플랫폼 이점이 작음. ViewModel을 UI 프레임워크와 분리해 추후 전환 여지 확보 | Avalonia: Linux 필요 시. 3D 계층을 새로 작성해야 함 |
| D-03 | **점진 이전** (기존 코드를 드라이버로 흡수) | TCP 재시도와 3D는 재사용 가치가 있고, 나머지는 신규 영역 | 전면 재작성: 검증된 동작을 잃음 |
| D-04 | **단일 스레드 이산 사건 엔진** | 이벤트 큐(시각, 일련번호)로 실행 순서가 고정되어 결정론 확보. 모델에 락 불필요 | 스레드/타이머 기반: 재현 불가, B3 유형 경합 재발 |
| D-05 | **시간 모드 3종** (최대속도, 실시간 배속, Lockstep) | 외부 프로그램은 자체 벽시계로 동작하므로 단일 모드로는 결정론과 호환을 동시에 만족할 수 없음 | 실시간 단일 모드: 결정론 포기 |
| D-06 | **모델/Capability/Face 3계층** | 동작 모델 하나를 여러 프로토콜로 노출. 벤더 차이를 Face와 Profile로 격리 | 프로토콜별 디바이스 구현: 중복 폭증 |
| D-07 | **플러그인은 AssemblyLoadContext + 프로세스 외부 호스트** | 일반 드라이버는 인프로세스. net48/32비트/불안정한 벤더 SDK는 별도 프로세스로 격리 | MEF: 의존성 격리 약함. 전부 외부 프로세스: 과도함 |
| D-08 | **외부 연동은 gRPC + 공유 메모리(영상) + 프로토콜 Face** | gRPC는 C#/C++/Python 공통 지원. 대용량 프레임은 공유 메모리로 복사 최소화. 기존 고객 코드는 Face로 무수정 접속 | REST: 스트리밍, 성능 불리. 자체 TCP: SDK를 언어별로 작성해야 함 |
| D-09 | **Python은 외부 프로세스** (gRPC 클라이언트) | 충돌 격리, 사용자 환경 그대로 사용, Lockstep 참여 가능 | pythonnet 내장: GIL과 버전 충돌, 크래시 전파 |
| D-10 | **시나리오는 선언형 JSON** + 외부 스크립트 구동 병행 | UI 편집과 버전 비교가 쉽고 결정론 유지. 복잡한 로직은 Python/C#로 | C# 스크립트: 비개발자 편집 불가 |
| D-11 | **첫 PLC는 Modbus TCP 서버 자체 구현** | 사양이 공개되어 있고 범용. 지연, 예외 코드, 응답 누락 주입을 프레임 단위로 제어해야 함. 테스트에서 외부 클라이언트 라이브러리로 상호 검증 | FluentModbus 서버: 내부 스레드 모델과 오류 주입이 충돌 |
| D-12 | **OPC-UA는 v1에서 제외** | 공식 .NET 스택은 재단 회원 RCL 또는 GPL 2.0 이중 라이선스. 상용 배포 전 라이선스 검토 필요 | 회원 가입 또는 상용 SDK 구매 후 추가 |
| D-13 | **길이는 mm, 시간은 정수 ns**(`long`) | 부동소수 누적 오차 제거, 결정론 보장 | 초 단위 double: 비교와 누적 오차 |
| D-14 | **프로젝트 파일은 스키마 버전을 포함한 JSON** + 마이그레이터 | 사람이 읽고 비교 가능. 상용 제품의 하위 호환 필수 | 바이너리: 비교 불가 |
| D-15 | **로그 2계통**: Serilog(운영), 시뮬레이션 이벤트 트레이스(재생/리포트) | 목적과 보존 정책이 다름 | 단일 로그: 분석 곤란 |
| D-16 | **라이선스는 `ILicenseService` 뒤에 오프라인 서명 파일** | 인터넷이 없는 공장 PC 대응. 정책 변경이 코드 전체에 퍼지지 않음 | 상용 라이선스 서버, 동글: 모델 확정 후 어댑터로 추가 |
| D-17 | **xUnit + BannedApiAnalyzers** | 모델에서 `DateTime.Now`, `Task.Delay`, `Random`, `Thread` 사용을 빌드 오류로 차단해 결정론을 강제 | 코드 리뷰 의존: 누락 |

## 2. 목표 아키텍처

```mermaid
flowchart TB
    subgraph PRES["표현 계층"]
        WPF["VirtualVision.App.Wpf<br/>캔버스, 패널, 대시보드"]
        CLI["VirtualVision.Cli<br/>무인 실행, CI, 안정화 시험"]
    end
    subgraph BRIDGE["외부 연동 계층"]
        GRPC["VirtualVision.Bridge.Grpc"]
    end
    subgraph APPL["애플리케이션 계층"]
        APP["VirtualVision.Application<br/>프로젝트, 실행 제어, 시나리오, 통계, 안정화 러너"]
    end
    subgraph ENG["시뮬레이션 계층"]
        ENGINE["VirtualVision.Engine<br/>SimClock, EventQueue, DeviceHost, FaultInjector, Trace"]
    end
    subgraph ABS["계약 계층, 외부 의존성 없음"]
        A["VirtualVision.Abstractions<br/>IVirtualDevice, IDriver, Capability, IProtocolFace"]
    end
    subgraph INFRA["인프라 계층"]
        I["VirtualVision.Infrastructure<br/>플러그인 로더, 설정, Serilog, 라이선스"]
    end
    subgraph PLUG["플러그인"]
        P1["Drivers.Plc.Modbus"]
        P2["Drivers.Camera.Virtual"]
        P3["Drivers.Motion.Virtual"]
        P4["Drivers.GenericTcp<br/>기존 코드 이관"]
        P5["Adapters.벤더별<br/>실기 연동, 추후"]
    end
    HOST["DriverHost 프로세스<br/>net48, x86, 불안정 SDK 격리"]
    EXT["사용자 프로그램<br/>C#, C++, Python"]

    WPF --> APP
    CLI --> APP
    GRPC --> APP
    APP --> ENGINE
    APP --> A
    ENGINE --> A
    I --> A
    WPF --> I
    CLI --> I
    P1 & P2 & P3 & P4 & P5 --> A
    I -. "동적 로드" .-> PLUG
    P5 -. "gRPC, Named Pipe" .-> HOST
    EXT -- "gRPC, 공유 메모리" --> GRPC
    EXT -- "Modbus TCP, 텍스트 TCP" --> P1 & P4
```

의존 규칙: 안쪽(`Abstractions`, `Engine`)은 UI, 네트워크 라이브러리, 벤더 SDK를 참조하지 않습니다. 시뮬레이션은 UI 없이 `Cli`와 테스트에서 동일하게 실행됩니다.

### 저장소 구조

```text
src/
  VirtualVision.Abstractions/     계약 (의존성 없음)
  VirtualVision.Engine/           가상 시간, 이벤트 큐, DeviceHost, 오류 주입
  VirtualVision.Application/      프로젝트, 시나리오, 통계, 안정화 러너
  VirtualVision.Infrastructure/   플러그인 로더, 설정, 로깅, 라이선스
  VirtualVision.Bridge.Grpc/      gRPC 서버
  VirtualVision.App.Wpf/          WPF UI (기존 VirtualVision 이관)
  VirtualVision.Cli/              무인 실행
plugins/
  VirtualVision.Drivers.Plc.Modbus/
  VirtualVision.Drivers.Camera.Virtual/
  VirtualVision.Drivers.Motion.Virtual/
  VirtualVision.Drivers.GenericTcp/   기존 Networking, Sessions, Framing 이관
sdk/
  proto/  csharp/  python/  cpp/
tests/
  *.Tests/  VirtualVision.IntegrationTests/  VirtualVision.DriverConformance/
samples/scenarios/
docs/
```

## 3. 가상 디바이스 추상화

### 3계층 구조

```mermaid
flowchart LR
    subgraph OUT["외부에서 보이는 모습 (Face)"]
        F1["Modbus TCP 서버"]
        F2["MC 3E 서버"]
        F3["텍스트 TCP"]
        F4["gRPC"]
    end
    subgraph CAP["벤더 중립 기능 (Capability)"]
        C1["IPlcMemory"]
        C2["ICamera"]
        C3["IMotionController"]
        C4["IDigitalIo"]
    end
    subgraph IMPL["구현체"]
        M1["가상 모델<br/>IVirtualDevice"]
        M2["실기 어댑터<br/>Basler, AXL 등"]
    end
    SCN["시나리오, 수동 UI"] --> CAP
    OUT --> CAP
    CAP --> M1
    CAP -. "실기 연동 시 교체" .-> M2
```

시나리오와 UI는 Capability만 사용하므로, 가상 모델을 실기 어댑터로 바꿔도 시나리오는 그대로 동작합니다.

### 핵심 계약

`src/VirtualVision.Abstractions/`

```csharp
/// <summary>시뮬레이션 시각. 정수 ns로 저장해 누적 오차와 비결정성을 제거한다.</summary>
public readonly record struct SimTime(long Nanoseconds) : IComparable<SimTime>;

/// <summary>엔진이 제공하는 유일한 시간 접근 경로. 모델은 벽시계를 사용할 수 없다.</summary>
public interface ISimScheduler
{
    SimTime Now { get; }
    ScheduleHandle After(SimDuration delay, Action callback, string? traceTag = null);
    void Cancel(ScheduleHandle handle);
}

/// <summary>엔진 스레드에서만 호출되는 하드웨어 동작 모델.</summary>
public interface IVirtualDevice
{
    DeviceId Id { get; }
    DeviceHealth Health { get; }
    void Initialize(IDeviceContext context);
    void Start();
    void Stop();
    void Reset();
    /// <summary>지원 기능 조회. 예: GetCapability&lt;IMotionController&gt;()</summary>
    TCapability? GetCapability<TCapability>() where TCapability : class;
    DeviceSnapshot CaptureSnapshot();
}

/// <summary>디바이스에 주어지는 실행 환경. 시간, 난수, 이벤트, 오류 주입은 모두 여기로만 접근한다.</summary>
public interface IDeviceContext
{
    ISimScheduler Scheduler { get; }
    IDeterministicRandom Random { get; }
    IEventPublisher Events { get; }
    IFaultPlan Faults { get; }
}

/// <summary>플러그인 진입점. 제공하는 디바이스 종류와 생성 방법을 선언한다.</summary>
public interface IDriver
{
    DriverManifest Manifest { get; }
    IReadOnlyList<DeviceTypeDescriptor> DeviceTypes { get; }
    IVirtualDevice CreateDevice(DeviceTypeId type, DeviceConfig config);
    IReadOnlyList<IProtocolFace> CreateFaces(IVirtualDevice device, DeviceConfig config);
}

/// <summary>모델을 실제 장비처럼 외부에 노출한다. I/O 스레드에서 동작하며 요청은 엔진 큐로 전달한다.</summary>
public interface IProtocolFace : IAsyncDisposable
{
    string Protocol { get; }
    Task StartAsync(IEngineGateway engine, CancellationToken cancellationToken);
}

/// <summary>팔레트와 캔버스를 위한 메타데이터. 실제 치수를 여기서 정의한다.</summary>
public sealed record DeviceTypeDescriptor(
    DeviceTypeId Id,
    string DisplayName,
    DeviceCategory Category,
    Dimensions3D FootprintMm,
    string ConfigJsonSchema,
    IReadOnlyList<ManualCommandDescriptor> ManualCommands);
```

Capability 예시:

```csharp
public interface IPlcMemory
{
    TagValue Read(TagName tag);
    void Write(TagName tag, TagValue value);
}

public interface ICamera
{
    /// <summary>트리거 후 노출, 처리 지연이 지나면 FrameReady가 발생한다.</summary>
    void Trigger();
    event Action<FrameEvent> FrameReady;
}

public interface IMotionController
{
    IReadOnlyList<AxisId> Axes { get; }
    MotionOperation Home(AxisId axis);
    MotionOperation MoveAbsolute(AxisId axis, double positionMm, MotionProfile profile);
    /// <summary>다축 직선 보간.</summary>
    MotionOperation MoveLinear(IReadOnlyDictionary<AxisId, double> targetsMm, MotionProfile profile);
    void Stop(AxisId axis, StopMode mode);
    AxisState GetState(AxisId axis);
}
```

### 최소 드라이버 동작 사양

| 드라이버 | v1 범위 | 오류 주입 |
|---|---|---|
| **PLC: Modbus TCP** | 코일, 입력, 홀딩/입력 레지스터. FC 1, 2, 3, 4, 5, 6, 15, 16. 논리 태그 ↔ 주소 매핑 | 응답 지연, 예외 코드, 응답 누락, 연결 끊김, 태그 값 고정 |
| **Camera: 가상** | 소프트웨어/IO 트리거, 노출 + 처리 지연, 이미지 폴더 또는 합성 패턴, 시드 기반 OK/NG와 점수 | 프레임 누락, 지연, 트리거 과속, 잘못된 결과 |
| **Motion: 가상** | 다축, 사다리꼴 프로파일(해석식 궤적), 원점복귀, 조그, 절대/상대 이동, 직선 보간, 소프트 리밋 | 서보 알람, 추종 오차, 원점 실패, 리밋 트립 |
| **GenericTcp** | 기존 Server/Client 기능, 매크로. 바이트 기반으로 재작성, B2~B9 수정 | 지연, NG, 패킷 무시 (기존 기능 유지) |

## 4. 시뮬레이션 엔진과 시간 모델

```mermaid
flowchart LR
    subgraph IO["I/O 스레드"]
        FACE["Face, gRPC"]
    end
    subgraph LOOP["엔진 스레드 (단일)"]
        IN["입력 큐"]
        Q["이벤트 큐<br/>시각, 일련번호"]
        DEV["디바이스 모델"]
        SCN["시나리오 러너"]
    end
    subgraph OBS["관찰자"]
        TRACE["트레이스 파일<br/>유실 없음"]
        UI["UI 배치 전달<br/>약 30Hz, 초과 시 오래된 것 폐기"]
    end
    FACE -- "요청" --> IN
    IN --> Q
    Q --> DEV & SCN
    DEV --> Q
    SCN --> Q
    DEV -- "응답" --> FACE
    DEV & SCN --> TRACE & UI
```

이 구조로 R1을 해결합니다. UI가 느려도 엔진은 대기하지 않고, 트레이스는 유실되지 않습니다.

| 모드 | 시간 진행 | 대상 | 결정론 | 비고 |
|---|---|---|---|---|
| **최대속도** | 다음 이벤트로 즉시 이동 | 내부 시나리오, CI, 대량 반복 | 완전 | 외부 프로그램 없음. 시드가 같으면 트레이스 해시 동일 |
| **실시간** | 벽시계 × 배속(기본 1x) | 일반 TCP/Modbus 프로그램, 무수정 고객 코드 | 모델 한정 | 입력 순서를 기록해 재생 가능 |
| **Lockstep** | 모든 참가자의 완료 응답 후 진행 | SDK를 사용하는 외부 프로그램 | 클라이언트가 결정론적이면 완전 | 외부 코드가 SDK 시계를 사용해야 함 |

**한계를 미리 밝힙니다.**
- Windows는 실시간 OS가 아니므로 실시간 모드의 타이밍 지터는 수 ms까지 발생할 수 있습니다. 리포트에 지터를 함께 표시합니다. 이 도구의 택타임 값은 로직, 통신 대기 시간 검증용이며 PLC 스캔 수준의 하드 리얼타임 검증 용도가 아닙니다.
- 실시간 모드에서 1배속이 아닌 배속을 쓰면 외부 프로그램의 자체 타이머와 어긋납니다. 외부 프로그램을 연결할 때는 1배속 또는 Lockstep을 사용해야 합니다.

### 실행 흐름 (외부 프로그램 + 사이클 타임)

```mermaid
sequenceDiagram
    participant U as 사용자 프로그램
    participant B as gRPC 또는 Face
    participant E as 엔진
    participant S as 시나리오 러너
    participant D as 가상 디바이스
    S->>E: 사이클 시작 표시 (t0)
    S->>D: PLC 트리거 태그 설정
    U->>B: 트리거 태그 읽기
    B->>E: 입력 큐에 요청
    E->>D: 읽기 처리
    D-->>U: 값 반환
    U->>B: 카메라 트리거
    B->>E: 입력 큐에 요청
    E->>D: Trigger
    D->>E: 노출 후 FrameReady 예약
    E-->>U: 프레임과 결과 전달
    U->>B: 모션 이동 명령
    B->>E: 입력 큐에 요청
    D->>E: 이동 완료 이벤트 예약
    E->>S: 완료 조건 충족
    S->>S: 사이클 종료 (t1), 단계별 시간과 통계 기록
```

## 5. 플러그인 구조

```text
plugins/VirtualVision.Drivers.Plc.Modbus/
  plugin.json                     식별자, 버전, 요구 Abstractions 버전, 진입 형식, 필요 라이선스 기능
  VirtualVision.Drivers.Plc.Modbus.dll
  (플러그인 전용 의존성)
```

| 절차 | 내용 |
|---|---|
| 탐색 | `plugins/*/plugin.json` 검색 |
| 검증 | Abstractions 메이저 버전, 서명(상용 빌드), 라이선스 기능 확인 |
| 로드 | 플러그인별 `AssemblyLoadContext` + `AssemblyDependencyResolver`. `Abstractions`는 공유 |
| 격리 | 로드 실패는 해당 플러그인만 비활성화하고 UI에 표시. 앱은 계속 동작 |
| 런타임 오류 | 모델 예외는 해당 디바이스를 `Faulted`로 전환. 엔진과 다른 디바이스는 유지 |
| 호환 검증 | 모든 드라이버가 공통 `DriverConformance` 테스트를 통과해야 함 |

인프로세스 플러그인은 샌드박스가 아닙니다. 네이티브 크래시는 프로세스 전체에 영향을 주므로, 벤더 SDK처럼 불안정하거나 프레임워크/비트 수가 다른 코드는 `DriverHost` 프로세스로 분리합니다.

## 6. 제조사별 API 연결 전략

### 방향 구분

| 방향 | 의미 | 사용하는 계약 | 시기 |
|---|---|---|---|
| **에뮬레이션** | 사용자 프로그램 → **우리가 장비 역할** | `IProtocolFace` | v1 핵심 |
| **실기 연동** | 우리가 → 실제 장비 제어 | Capability를 구현한 어댑터 | 어댑터로 확장 |

### 연결 방식 4단계 (위쪽을 우선 적용)

```mermaid
flowchart TD
    Q1{"장비가 공개 통신 프로토콜을 쓰는가?"}
    Q1 -- "예" --> T0["T0 프로토콜 에뮬레이션<br/>고객 코드 수정 없음"]
    Q1 -- "아니오, 벤더 SDK/DLL만" --> Q2{"벤더 공식 시뮬레이터가 있는가?"}
    Q2 -- "예" --> T1["T1 벤더 시뮬레이터 연계<br/>수정 거의 없음, 고객 라이선스 필요"]
    Q2 -- "아니오" --> Q3{"C 인터페이스 DLL이고<br/>라이선스상 대체가 허용되는가?"}
    Q3 -- "예" --> T2["T2 API 호환 Shim DLL<br/>같은 이름의 DLL로 교체"]
    Q3 -- "아니오" --> T3["T3 HAL 어댑터<br/>고객이 얇은 어댑터 작성"]
```

| 단계 | 방식 | 고객 코드 변경 | 충실도 | 비용, 위험 |
|---|---|---|---|---|
| T0 | 프로토콜 에뮬레이션 | 없음 (IP만 변경) | 높음 | 프로토콜별 구현 |
| T1 | 벤더 시뮬레이터 연계 | 거의 없음 | 매우 높음 | 고객 측 라이선스, 동기화 제한 |
| T2 | API Shim DLL | 없음 (DLL 교체) | 함수 구현 범위까지 | 함수 수가 많고 버전 추종 필요. EULA 검토 필수 |
| T3 | HAL + SDK | 얇은 어댑터 | 해당 HAL 범위 | 가장 저렴하고 Lockstep 가능 |

### 장비군별 적용안

아래 표는 설계 방향이며, 벤더별 세부 사항은 구현 전에 실제 SDK로 검증해야 합니다.

| 장비군 | 벤더/제품 예 | 연결 수단 | 권장 단계 | 시기 |
|---|---|---|---|---|
| PLC | 범용 | Modbus TCP | T0 | v1 |
| PLC | Mitsubishi | MC Protocol(SLMP) 3E | T0 | v1 직후 |
| PLC | LS Electric | XGT 전용 프로토콜 또는 Modbus TCP | T0 | 수요 확인 |
| PLC | Siemens | S7comm, 또는 PLCSIM Advanced | T0 / T1 | 수요 확인 |
| PLC | Rockwell, Omron | EtherNet/IP(CIP), FINS | T0 (구현 난이도 높음) | 추후 |
| PLC | 범용 | OPC-UA | T0 | 라이선스 결정 후 (D-12) |
| Camera | Basler | pylon 카메라 에뮬레이션(`PYLON_CAMEMU`) | T1 | 조사 후 |
| Camera | GenICam 호환 전반 | 가상 GenTL Producer(`.cti`) | T0급 | 추후, C++ 개발 |
| Camera | GigE Vision 전반 | GVCP/GVSP 장치 에뮬레이션 | T0 | 추후, 난이도 최상. 벤더 SDK의 수용 여부 실증 필요 |
| Camera | 전 벤더 | gRPC, 공유 메모리 SDK | T3 | **v1 기본** |
| Motion | PCI/보드형 C DLL (AXL 등) | API Shim 또는 HAL | T2 / T3 | v1은 T3 |
| Motion | EtherCAT 마스터형 | 실시간 필드버스 에뮬레이션 곤란 | T3 | v1은 T3 |
| Robot | 사용자 정의 TCP 소켓 | 기존 GenericTcp | T0 | v1 |
| Robot | UR, Fanuc, ABB 등 | 벤더 오프라인 시뮬레이터 | T1 | 추후 |

이 PC의 PATH에는 Basler pylon, Cognex VisionPro, Daheng Galaxy, Teledyne Spinnaker, OMRON Sentech StApi, Pleora eBUS, Photoneo, Zivid, RealSense, FLImaging이 있습니다. 카메라 벤더 우선순위가 정해지면 실제 SDK로 바로 검증할 수 있습니다. PLC, 모션 SDK는 PATH에서 확인되지 않았습니다.

### 벤더 차이를 흡수하는 위치

| 차이 | 예시 | 흡수 위치 |
|---|---|---|
| 주소 체계 | `D100`, `40001`, `DB1.DBW0`, `%MW100` | **Tag Map**: 시나리오는 `Conveyor.Run` 같은 논리 태그만 사용 |
| 바이트/워드 순서 | Big/Little Endian, 32비트 워드 스왑 | Face 코덱 + Profile |
| 오류 체계 | Modbus 예외, MC 종료 코드, SDK 예외 | 공통 `DeviceFault` ↔ 벤더 코드 변환표 |
| 단위 | pulse vs mm, 기어비 | Profile의 단위 변환 |
| 동작 의미 | 원점 방식, 트리거 모드, 픽셀 포맷 | Capability의 공통 enum + Profile 매핑 |
| 타이밍 | 응답 지연, 스캔 주기 | Profile의 지연 모델 |

```json
{
  "schema": "vv.vendorProfile/1",
  "id": "generic-modbus-be",
  "protocol": "modbus-tcp",
  "byteOrder": "big",
  "wordOrder": "high-first",
  "timing": { "responseDelayMs": { "mean": 5, "jitter": 2 } },
  "tags": [
    { "name": "Conveyor.Run",   "address": "coil:0",       "type": "bool" },
    { "name": "Vision.Trigger", "address": "coil:1",       "type": "bool" },
    { "name": "Vision.Result",  "address": "holding:100",  "type": "int16" }
  ]
}
```

### 상용화 원칙

- 벤더 SDK DLL은 **동봉하지 않습니다.** 고객이 설치한 SDK를 실행 시 탐지하고, 없으면 해당 어댑터만 비활성화합니다.
- 벤더 어댑터는 플러그인으로 분리해, 재배포 조건과 빌드 환경 문제가 본체에 번지지 않게 합니다.
- T2(Shim DLL)는 벤더별 EULA를 검토한 뒤에만 진행합니다. **법무 판단이 필요합니다.**

## 7. 외부 프로그램 연동

```protobuf
// sdk/proto/virtualvision/v1/virtualvision.proto (요약)
service Simulation {
  rpc GetInfo(Empty) returns (SimInfo);
  rpc Control(ControlRequest) returns (SimStatus);        // 시작, 정지, 일시정지, 스텝
  rpc SubscribeEvents(EventFilter) returns (stream SimEvent);
  rpc JoinLockstep(stream LockstepAck) returns (stream LockstepTick);
}
service Plc {
  rpc ReadTags(TagList) returns (TagValues);
  rpc WriteTags(TagValues) returns (Ack);
  rpc WatchTags(TagList) returns (stream TagValues);
}
service Camera {
  rpc Trigger(CameraRef) returns (Ack);
  rpc StreamFrames(CameraRef) returns (stream Frame);     // 메타데이터 + 인라인 또는 공유 메모리 슬롯
}
service Motion {
  rpc Move(MoveRequest) returns (stream MotionProgress);
  rpc Home(AxisRef) returns (stream MotionProgress);
  rpc GetAxisState(AxisRef) returns (AxisState);
}
service Report {
  rpc MarkCycle(CycleMark) returns (Ack);                 // 사용자 프로그램이 사이클 경계 표시
  rpc SubmitResult(InspectionResult) returns (Ack);
}
```

| 언어 | 샘플 위치 | 내용 | 비고 |
|---|---|---|---|
| C# | `sdk/csharp/samples/` | 트리거 → 촬상 → 이동 → 사이클 표시 | |
| Python | `sdk/python/samples/` | 같은 흐름. `grpcio` 사용 | Python 3.12로 검증 가능 |
| C++ | `sdk/cpp/samples/` | 같은 흐름. CMake + vcpkg | **VS2026에 C++ 도구 미설치**(Q13) |

영상은 처음에 gRPC 인라인으로 구현하고, 프레임 크기 측정 결과에 따라 공유 메모리 링 버퍼를 추가합니다. 기본 바인딩은 `127.0.0.1`입니다(B9 재발 방지).

## 8. 시나리오, 측정, 안정화

`samples/scenarios/vision-pick-and-place.json` (기존 5단계 시퀀스 이관 예)

```json
{
  "schema": "vv.scenario/1",
  "name": "vision-pick-and-place",
  "seed": 42,
  "cycle": { "targetMs": 3000, "timeoutMs": 35000, "stepTimeoutMs": 10000 },
  "steps": [
    { "id": "PickingReady",  "waitMessage": { "device": "CMD", "equals": "PICKING_READY" } },
    { "id": "CalcData",      "delayMs": 300, "sendMessage": { "device": "CMD", "payload": "CALC_DATA" } },
    { "id": "TrackingStart", "sendMessage": { "device": "CMD", "payload": "TRACKING_START" } },
    { "id": "TrackingDone",  "waitMessage": { "device": "CMD", "equals": "TRACKING_DONE" }, "impliedBy": "PlaceDone" },
    { "id": "PlaceDone",     "waitMessage": { "device": "CMD", "equals": "PLACE_DONE" } }
  ],
  "abortOn": { "device": "CMD", "equals": "ABORT" },
  "faults": [
    { "at": { "cycle": 100 }, "device": "CMD", "type": "dropNextInbound" }
  ]
}
```

| 산출물 | 내용 |
|---|---|
| 사이클 통계 | 건수, 평균, P50, P95, P99, 최대, 표준편차, 목표 대비 합격률 |
| 단계 분석 | 단계별 시간, 병목 단계 표시, 사이클별 추이 |
| 시각 기준 | SimTime과 WallTime 모두 기록, 실시간 모드의 지터 표시 |
| 안정화 러너 | `vv soak --scenario x --cycles 10000 --seed 42`. 실패 사이클 트레이스 보존, 메모리/핸들/세션 수 추이 감시(B5 유형 검출), 임계치 위반 시 실패 판정 |
| 리포트 | JSON + HTML. CI 연동을 위한 종료 코드 |

## 9. UI/UX 설계

```text
┌─────────────────────────────────────────────────────────────────────────────────┐
│ 프로젝트 ▾  저장  │  모드 [설계|수동|자동]  │  ▶ ⏸ ⏹ ⏭  │ 시간 [실시간 ▾] 1x │ SimTime 00:01:23.456 │ ● 정상 │
├───────────┬───────────────────────────────────────────────────┬─────────────────┤
│ 디바이스   │ [2D 배치] [3D 뷰] [시나리오] [신호 결선]             │ 속성             │
│ 팔레트     │ ┌───────────────────────────────────────────────┐ │ 카메라 1         │
│ 🔍 검색    │ │ 0    500   1000  1500 mm                 격자 ▾│ │ ─ 배치 ─         │
│ ▸ PLC     │ │  ┌────┐     ┌──────────────────┐              │ │ X 1200  Y 300 mm │
│ ▾ Camera  │ │  │PLC │     │ 컨베이어 2000×400 │              │ │ 회전 0°          │
│   가상 카메라│ │  └────┘     └──────────────────┘              │ │ ─ 통신 ─         │
│ ▸ Motion  │ │        ┌───┐        ┌────────┐                │ │ gRPC  cam-1      │
│ ▸ IO      │ │        │CAM│        │ 로봇    │                │ │ ─ 오류 주입 ─     │
│ ▸ Robot   │ │        └───┘        └────────┘                │ │ □ 프레임 누락 5%  │
│ ▸ 사용자   │ └───────────────────────────────────────────────┘ │ ─ 수동 조작 ─     │
│           │                                                   │ [트리거] 결과 OK │
├───────────┴───────────────────────────────────────────────────┴─────────────────┤
│ [로그] [택타임] [통신 트레이스] [알람 2] [외부 프로그램 1]                             │
│ 사이클 1,284 │ 평균 2,912ms │ P95 3,105ms │ 목표 3,000ms │ 합격률 87% │ 병목: PlaceDone │
└─────────────────────────────────────────────────────────────────────────────────┘
```

| 모드 | 편집 | 동작 |
|---|---|---|
| **설계** | 배치, 속성, 시나리오 편집 가능 | 시뮬레이션 정지 |
| **수동** | 배치 잠금, 파라미터 변경 가능 | 디바이스별 조작. 캔버스에 상태 실시간 표시 |
| **자동** | 전체 잠금 | 시나리오/횟수 선택, 진행률, 택타임 대시보드 |

| 디바이스 | 수동 패널 |
|---|---|
| PLC | 태그 테이블(값 보기/쓰기, 강제), 통신 트레이스 |
| Camera | 트리거 버튼, 최근 이미지, 결과, 지연 설정 |
| Motion | 축 선택, 조그, 원점, 절대 이동, 위치/상태 표시 |
| IO | 입출력 토글과 램프 |
| GenericTcp | 기존 수동 송신, 매크로, 연결 제어 (기존 탭 기능 이관) |

### 기존 화면 이관

| 기존 | 이후 |
|---|---|
| 대시보드 탭의 단계 램프 | 하단 택타임 패널 + 시나리오 탭 |
| 대시보드 탭의 오류 주입 | 속성 패널의 디바이스별 오류 주입 |
| 장비 탭 | 속성 패널의 수동 조작 + 하단 통신 트레이스 |
| 알람 램프 | 하단 알람 탭 + 캔버스 디바이스 테두리 색 |
| 3D 레이아웃 탭 | 중앙 3D 뷰. 2D와 같은 레이아웃 모델 공유 |

### 배치 편집기 요구사항

| ID | 요구사항 | 인수 기준 | v1 |
|---|---|---|---|
| L-01 | 팔레트에서 캔버스로 드래그앤드롭 | 놓은 위치에 설정 치수대로 생성 | ○ |
| L-02 | 실제 치수 스케일 | 모든 좌표는 mm. 눈금자와 축척 표시. 줌과 무관하게 수치 유지 | ○ |
| L-03 | 격자 스냅, 정렬 | 스냅 간격 설정 가능, Alt로 일시 해제 | ○ |
| L-04 | 이동, 회전, 다중 선택 | 드래그 또는 속성 패널에서 수치 입력 | ○ |
| L-05 | 실행 취소/다시 실행 | 모든 편집 명령 지원 (Command 패턴) | ○ |
| L-06 | 저장/불러오기 | `.vvproj` JSON, 스키마 버전, 상대 경로, 다시 열었을 때 동일 복원 | ○ |
| L-07 | 충돌, 최소 간격 경고 | 2D 외곽 겹침과 간격 위반 시 경고 표시 | ○ |
| L-08 | 2D ↔ 3D 동기화 | 한 쪽 수정이 다른 쪽에 즉시 반영 | ○ |
| L-09 | CAD 메시 불러오기 | **원본 단위를 사용자가 선택** (자동 정규화 제거) | ○ |
| L-10 | 실행 상태 시각화 | 축 위치, 알람, 트리거를 캔버스에 표시. UI 갱신은 약 30Hz | ○ |
| L-11 | 신호 결선 | 디바이스 간 신호 연결 편집 | 범위 확인(Q10) |
| L-12 | 물리 시뮬레이션, 로봇 도달 범위 | | 범위 확인(Q10) |

```json
{
  "schema": "vv.project/1",
  "name": "line-a",
  "units": "mm",
  "devices": [
    {
      "id": "cam-1",
      "type": "camera.virtual",
      "pose": { "x": 1200, "y": 300, "z": 800, "yawDeg": 0 },
      "config": { "exposureMs": 10, "processingMs": 80, "imageSource": "images/ok" },
      "faces": [ { "protocol": "grpc" } ]
    }
  ]
}
```

## 10. 상용화 항목

| 항목 | 설계 |
|---|---|
| 라이선스 | `ILicenseService` + 서명된 오프라인 라이선스 파일. 에디션별 기능 플래그와 장비 지문. 정책은 Q8 확정 후 결정 |
| 로깅 | `Microsoft.Extensions.Logging` + Serilog 롤링 파일(`%ProgramData%\VirtualVision\logs`) |
| 예외 처리 | UI/태스크/AppDomain 전역 처리기, 크래시 리포트 저장. 포트 충돌 등 예상 오류는 안내 메시지로 표시(B1 해결) |
| 설정 | 머신(`%ProgramData%`), 사용자(`%AppData%`), 프로젝트(`.vvproj`) 3단계. JSON 스키마 검증 후 위치와 원인을 표시 |
| 기존 설정 | `config.json` 불러오기 → GenericTcp 디바이스로 변환 |
| 오픈소스 라이선스 | 배포 전 `THIRD-PARTY-NOTICES` 작성. 신규 의존성은 추가 시 라이선스 확인 |

## 11. 기존 공개 API 변경과 근거

| 기존 | 변경 | 근거 |
|---|---|---|
| `IMessageFramer.Feed(byte[], int) → IEnumerable<string>` | 메시지 형식을 일반화한 바이트 기반 계약 | 바이너리 프로토콜 불가(R2) |
| `ClientSession(TcpClient, …)` | `IByteTransport` 주입 | 소켓 없는 테스트, IPC 지원(R3) |
| `SendAsync(string)` | 바이트 기반 추가, 문자열은 코덱 계층으로 | R2 |
| `IEquipmentEndpoint` | `Drivers.GenericTcp` 내부로 이동, Capability로 노출 | 범용 계약으로 쓰기에 TCP 전용 |
| `SessionStateChangedMessage` | 엔드포인트 상태와 세션 상태를 별도 이벤트로 분리 | B2 |
| `ISequenceState`, `SequenceStateMachine` | 시나리오 러너로 대체. 기존 5단계는 JSON으로 이관 | R17, B3 |
| `WatchdogService`, `HeartbeatService` | 스케줄러 기반 재작성. 세션 단위 추적 | 가상 시간 필요, B4, B6 |
| `Compatibility.TimeProvider` | 삭제. 모델은 `ISimScheduler`, 인프라는 `System.TimeProvider` | .NET 내장 형식과 이름 충돌 |
| `WeakReferenceMessenger.Default` | `IEventBus` 인스턴스 주입 | 격리, 테스트, R1, R14 |
| `LayoutObjectViewModel` | 도메인 모델과 ViewModel 분리. 뷰는 `Model3D`를 별도 캐시 | R15, 저장 기능 |

현재 외부 소비자가 있는 공개 API는 확인되지 않았습니다. 기존 라이브러리를 외부에 배포한 적이 있다면 알려 주세요.

## 12. 구현 계획 (PR 및 커밋 단위)

| 순서 | PR | 커밋 메시지 제안 | 완료 기준 |
|---|---|---|---|
| 0 | 기준선 | `chore: import existing VirtualVision MVP as baseline` | 현재 코드 그대로 커밋 |
| 1 | 빌드 이전 | `build: migrate solution to SDK-style projects on net10.0-windows` | 기존 기능 동작 유지, `.sln`에 전체 프로젝트 포함 |
| 2 | 안전망 | `test: add regression tests reproducing known defects` | B2~B9 재현 테스트 작성 (실패 상태로 확인) |
| 3 | 결함 수정 | `fix(core): resolve session, heartbeat and abort defects` | 위 테스트 통과, B1 UI 경로 확인 |
| 4 | 계약 | `feat(abstractions): add device, driver, capability and face contracts` | XML doc, 계약 테스트 |
| 5 | 엔진 | `feat(engine): add deterministic event loop and virtual clock` | 같은 시드 2회 실행 시 트레이스 해시 동일 |
| 6 | 플러그인 | `feat(plugins): add isolated plugin loading` | 고장난 플러그인이 있어도 앱 정상 기동 |
| 7 | PLC | `feat(driver-plc): add virtual Modbus TCP PLC` | 외부 클라이언트 라이브러리로 상호 검증 |
| 8 | Motion | `feat(driver-motion): add virtual multi-axis controller` | 궤적, 원점, 보간 해석식 검증 |
| 9 | Camera | `feat(driver-camera): add virtual triggered camera` | 시드 재현, 지연 검증 |
| 10 | 기존 TCP | `refactor(driver-tcp): move endpoints into GenericTcp driver` | 기존 시나리오가 JSON으로 동일 동작 |
| 11 | 시나리오 | `feat(scenario): add scenario runner and cycle time statistics` | 통합 시나리오 테스트 |
| 12 | 안정화 | `feat(soak): add soak runner and headless CLI` | 대량 사이클 실행, 누수 감시 |
| 13 | 외부 연동 | `feat(bridge): add gRPC API with C#, Python and C++ samples` | 언어별 샘플이 1사이클 완료 |
| 14 | 레이아웃 | `feat(layout): add project model and 2D editor` | L-01~L-09 인수 기준 충족 |
| 15 | 메인 화면 | `feat(ui): add main shell, manual and auto modes` | 수동 조작과 자동 실행 |
| 16 | 상용화 | `feat(commercial): add logging, settings and license service` | 전역 예외, 라이선스 검증 테스트 |
| 17 | 문서 | `docs: add setup guide and sample scenarios` | 새 PC에서 문서대로 실행 가능 |

**모든 PR의 공통 기준**: 신규 코드 XML doc과 테스트 포함, CI 빌드와 테스트 통과, 공개 API 변경 시 근거 기록.

### 테스트 전략

| 수준 | 대상 | 방법 |
|---|---|---|
| 단위 | 엔진, 프로파일, 코덱, 통계 | 가상 시간으로 실행, 실제 대기 없음 |
| 계약 | 모든 드라이버 | 공통 Conformance 스위트 |
| 결정론 | 엔진 + 시나리오 | 같은 시드 N회 실행 후 트레이스 해시 비교 |
| 프로토콜 | Face | 외부 라이브러리와 실제 소켓으로 상호 검증 |
| 통합 | 전체 흐름 | UI 없이 Cli로 시나리오 실행 |
| 회귀 | 재현된 결함 | B1~B9 |
| 안정화 | 전체 | 장시간 실행, 메모리/핸들/세션 수 추이 |

### 주요 위험

| 위험 | 영향 | 대응 |
|---|---|---|
| 고객 코드가 벤더 SDK에 직접 묶여 있어 무수정 연결 불가 | 도입 장벽 | 벤더별 T0~T3 조기 실증, Q4와 Q5 확인 |
| 실시간 모드의 측정 지터를 정밀 측정으로 오해 | 잘못된 판단 | 리포트에 지터와 측정 한계 표시 |
| 프로토콜 구현 범위 증가 | 일정 | v1은 Modbus + GenericTcp로 한정, 나머지는 플러그인으로 후속 |
| GigE Vision, GenTL 구현 난이도 | 일정 | v1 범위 제외, 별도 실증 |
| OPC-UA, 벤더 재배포, Shim DLL 법적 문제 | 상용 출시 | 구현 전 라이선스 및 법무 검토 |

## 13. 질문 목록

**A. 구현 시작 전 확인 필요**

| ID | 질문 | 영향 | 답이 없을 때의 기본안 |
|---|---|---|---|
| Q1 | .NET 8 대신 .NET 10을 써도 될까요? | 전체 | .NET 10 |
| Q2 | 개발자나 고객 환경이 VS2017/.NET Framework에 묶여 있나요? | 전체 | 묶여 있지 않음, VS2026 사용 |
| Q3 | Windows 전용(WPF)으로 충분한가요, Linux도 필요한가요? | UI 프레임워크 | Windows 전용 |
| Q4 | 고객 프로그램을 **수정 없이** 연결해야 하나요, 얇은 어댑터 작성은 허용되나요? | 연결 전략, 범위 | 프로토콜 장비는 무수정, 카메라/모션은 어댑터 허용 |
| Q5 | PLC, 카메라, 모션, 로봇의 우선 벤더는 어디인가요? | 드라이버 순서 | Modbus → Mitsubishi, 카메라 가상, 모션 가상 |
| Q6 | 택타임의 정의와 필요 정밀도는요? 시작/종료 기준은 무엇이고 ±몇 ms까지 신뢰해야 하나요? | 측정, 시간 모델 | 시나리오에서 지정, 지터 표시, 정밀도 보증 없음 |

**B. 해당 단계 전에 확인 필요**

| ID | 질문 | 영향 | 기본안 |
|---|---|---|---|
| Q7 | 안정화 시험의 합격 기준은요? (사이클 수, 시간, 허용 오류율, 누수 임계치) | 안정화 러너 | 설정값으로 제공, 기본 10,000사이클 |
| Q8 | 라이선스 모델은요? (영구/구독, PC 고정/동글/서버, 에디션 구분). 공장 PC가 오프라인인가요? | 라이선스 | 오프라인 서명 파일 |
| Q9 | 기존 5단계 시퀀스와 `config.json`은 실제 고객 프로토콜인가요, 예제인가요? | 호환성 범위 | 샘플로 유지, 불러오기 제공 |
| Q10 | v1 3D 범위는요? 물리, 충돌, 로봇 역기구학, 3D 씬 렌더링 영상 생성이 필요한가요? 신호 결선 편집기는요? | UI, 일정 | 2D 간섭 경고까지, 영상은 폴더/합성 패턴 |
| Q11 | v1에 OPC-UA, EtherNet/IP가 꼭 필요한가요? OPC Foundation 회원사인가요? | 프로토콜, 라이선스 | v1 제외 |
| Q12 | Git 운영은요? 기준 커밋 허용 여부, 기본 브랜치(현재 `master`, 도구에는 `main`으로 표시), 원격 저장소 유무 | 작업 방식 | 기준 커밋 후 기능 브랜치 |
| Q13 | VS2026에 C++ 도구를 설치해도 되나요? (현재 C++ 도구는 VS2017에만 있음) | C++ 샘플 검증 | 설치 전까지 코드만 제공하고 미검증으로 표시 |
| Q14 | UI 언어는 한국어만인가요, 다국어인가요? | 리소스 구조 | 한국어 + 리소스 분리 |

## 참고 자료

- [.NET 8 and .NET 9 will reach End of Support on November 10, 2026](https://devblogs.microsoft.com/dotnet/dotnet-8-9-end-of-support/)
- [.NET releases, patches, and support](https://learn.microsoft.com/en-us/dotnet/core/releases-and-support)
- [UA .NET Standard (OPC Foundation)](https://opcfoundation.github.io/UA-.NETStandard)
- [Basler pylon Camera Emulation](https://docs.baslerweb.com/camera-emulation)
- [Aravis](https://aravisproject.github.io/aravis/aravis-stable)
