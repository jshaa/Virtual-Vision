# 드라이버 개발 안내서

새 장비를 추가하는 방법입니다. 본체를 고치지 않고 플러그인 폴더만 추가하면 팔레트와 수동 패널, 시나리오에 나타납니다. 제조사별 연결 전략은 [설계안 6장](02-architecture-design.md)을 참고하세요.

## 1. 구성 요소

| 구성 요소 | 역할 | 실행 스레드 |
|---|---|---|
| `IVirtualDevice` | 동작 모델 | 엔진 스레드만 (락 불필요) |
| Capability (`IPlcMemory`, `ICamera` 등) | 벤더 중립 기능. 시나리오와 UI가 사용 | 엔진 스레드만 |
| `IProtocolFace` | 모델을 실제 장비처럼 외부에 노출 | I/O 스레드. 모델은 `IEngineGateway`로만 접근 |
| `IDriver` | 플러그인 진입점 | 로드 시 |

## 2. 프로젝트 만들기

`plugins/` 아래에 폴더를 만들면 빌드 설정이 자동 적용됩니다. 결정론 규칙도 함께 강제됩니다.

```text
plugins/VirtualVision.Drivers.MyDevice/
  VirtualVision.Drivers.MyDevice.csproj
  plugin.json
  MyDevice.cs
```

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <Description>My device driver plugin.</Description>
  </PropertyGroup>
</Project>
```

```json
{
  "id": "my.device",
  "displayName": "내 장비",
  "version": "0.1.0",
  "abstractionsMajor": 0,
  "assembly": "VirtualVision.Drivers.MyDevice.dll",
  "entryType": "VirtualVision.Drivers.MyDeviceDriver"
}
```

유료 기능으로 묶으려면 `"requiredLicenseFeature": "기능이름"`을 추가합니다.

## 3. 모델 작성

```csharp
public sealed class MyDevice : VirtualDeviceBase, IManualControl
{
    private long _count;

    public MyDevice(string id) : base(id)
    {
        ManualCommands = [new ManualCommand("pulse", "펄스", [])];
    }

    public IReadOnlyList<ManualCommand> ManualCommands { get; }

    public string Execute(string commandId, IReadOnlyDictionary<string, string> arguments)
    {
        // 시간은 항상 스케줄러로, 난수는 항상 Context.Random으로 다룹니다.
        Context.Scheduler.After(SimDuration.FromMilliseconds(10), () =>
        {
            _count++;
            Context.Events.Publish("my.pulse", _count.ToString());
        });
        return "시작됨";
    }

    public override DeviceSnapshot CaptureSnapshot() =>
        new(Id, Health, [new("횟수", _count.ToString())]);
}
```

### 규칙

| 규칙 | 이유 | 강제 |
|---|---|---|
| `DateTime.Now`, `Task.Delay`, `Thread.Sleep`, `Stopwatch`, `Random`, `Guid.NewGuid` 금지 | 실행을 재현할 수 없게 됨 | 빌드 오류 |
| 모델에 스레드, 락 사용 금지 | 엔진 스레드에서만 호출됨 | 리뷰 |
| 트레이스 내용에 시간, 주소 등 실행마다 다른 값 금지 | 트레이스 해시가 달라짐 | 결정론 테스트 |
| 사용자 입력 오류는 예외로 던져도 됨 | 게이트웨이가 호출자에게 전달 | |
| 콜백 예외는 해당 디바이스만 `Faulted`로 전환 | 다른 디바이스는 계속 동작 | 엔진 |

벽시계가 꼭 필요한 곳(재연결 간격 등)은 모델이 아니라 Face에 두고 `#pragma warning disable RS0030`에 이유를 적습니다.

## 4. 드라이버

```csharp
public sealed class MyDeviceDriver : IDriver
{
    public DriverManifest Manifest { get; } = new("my.device", "내 장비", "0.1.0");

    public IReadOnlyList<DeviceTypeDescriptor> DeviceTypes { get; } =
    [
        // 치수는 mm. 배치 편집기가 이 값으로 축척을 그립니다.
        new DeviceTypeDescriptor("my.device", "내 장비", DeviceCategory.Other, new Dimensions3D(300, 200, 400), []),
    ];

    public IVirtualDevice CreateDevice(string typeId, DeviceConfig config) => new MyDevice(config.DeviceId);

    public IReadOnlyList<IProtocolFace> CreateFaces(IVirtualDevice device, DeviceConfig config) => [];
}
```

설정은 프로젝트 파일의 `settings`에서 옵니다. `config.Bind<MyOptions>()`로 읽습니다.

## 5. 프로토콜 Face

요청은 I/O 스레드에서 받아 게이트웨이로 넘깁니다. 지연 응답은 `InvokeDeferredAsync`로 시뮬레이션 시간 안에서 완료합니다. [ModbusTcpFace.cs](../plugins/VirtualVision.Drivers.Plc.Modbus/ModbusTcpFace.cs)가 참고 예제입니다.

```csharp
var reply = await engine.InvokeDeferredAsync<MyReply>(
    tcs => device.HandleRequest(request, r => tcs.TrySetResult(r)),
    cancellationToken);
```

Face는 기본적으로 `127.0.0.1`에 바인딩해야 합니다. 인증이 없는 제어 포트가 공장망에 노출되면 안 됩니다.

바이너리 프로토콜은 [Transport.cs](../plugins/VirtualVision.Drivers.GenericTcp/Transport.cs)의 `IByteTransport`와 `IMessageFramer<TMessage>`를 사용할 수 있습니다.

## 6. 실기 어댑터

실제 장비를 쓰려면 같은 Capability를 벤더 SDK로 구현합니다. 시나리오와 UI는 그대로 동작합니다.

- 벤더 SDK DLL은 동봉하지 않습니다. 고객이 설치한 SDK를 실행 시 찾고, 없으면 생성 시 명확한 오류를 던집니다.
- 실기는 벽시계로 동작하므로 실시간 모드에서만 의미가 있습니다. 해당 드라이버는 `EnforceDeterminism`을 끄세요.
- .NET Framework 전용이거나 32비트인 SDK, 불안정한 네이티브 SDK는 인프로세스로 로드할 수 없거나 앱을 함께 죽일 수 있습니다. 설계안의 별도 프로세스 호스트가 필요하며, 이 호스트는 아직 구현되지 않았습니다.

## 7. 테스트

`tests/VirtualVision.Drivers.Tests/PluginAndConformanceTests.cs`의 `AllDrivers`에 드라이버를 추가하면 공통 규칙 검사가 적용됩니다.

- 수명 주기와 상태 전이
- 실제 치수 존재 여부
- 수동 명령 제공 여부, 알 수 없는 명령 거부
- 같은 시드에서 트레이스 해시 동일

프로토콜 Face는 자체 코드끼리가 아니라 **제3자 클라이언트 라이브러리**로 검증하세요. `PlcTests`가 FluentModbus로 검증하는 방식이 예제입니다.
