# VirtualVision

스마트팩토리 라인을 짓기 전에 PLC, 카메라, 모션, IO, 로봇 통신을 가상으로 연결해 로직, 배치, 택타임, 안정성을 검증하는 플랫폼입니다.

- **실제 프로그램을 그대로 연결**: Modbus TCP, Mitsubishi MC, 텍스트 TCP로 접속하거나 gRPC(C#, C++, Python)를 사용합니다. MX Component 프로그램은 다시 빌드하지 않고 `vv mx install`로 연결합니다.
- **반복 가능한 실행**: 같은 시드면 트레이스 해시까지 동일합니다. 라인 28시간 분량을 2초 안에 돌릴 수 있습니다.
- **실제 치수 기반 배치**: CAD 파일의 단위가 무엇이든 실측 크기로 놓입니다 (1000 mm = 100 cm = 1 m). 2D 편집기와 3D 뷰가 같은 모델을 공유합니다.

## 빠른 시작

필요 환경: Windows, .NET 10 SDK (또는 VS2026)

```bash
dotnet build VirtualVision.sln
```

```bash
dotnet test VirtualVision.sln
```

화면 실행 (샘플 프로젝트와 시나리오를 함께 엽니다):

```bash
src/VirtualVision.App.Wpf/bin/Debug/net10.0-windows/VirtualVision.exe samples/line-a/line-a.vvproj samples/line-a/pick-and-place.scenario.json
```

화면 없이 시나리오 실행:

```bash
src/VirtualVision.Cli/bin/Debug/net10.0/vv.exe run samples/line-a/line-a.vvproj samples/line-a/pick-and-place.scenario.json --report artifacts/reports/pick
```

자세한 내용은 [사용 안내서](docs/03-user-guide.md)를 참고하세요.

## 구조

| 경로 | 내용 |
|---|---|
| `src/VirtualVision.Abstractions` | 디바이스, 드라이버, Capability, Face 계약 (의존성 없음) |
| `src/VirtualVision.Engine` | 결정론적 이벤트 루프, 가상 시간 3개 모드, 오류 주입 |
| `src/VirtualVision.Application` | 프로젝트, 시나리오, 통계, 안정화 러너, 실행 제어 |
| `src/VirtualVision.Infrastructure` | 플러그인 로더, 설정, 로깅, 라이선스 |
| `src/VirtualVision.Bridge.Grpc` | 외부 프로그램용 gRPC API |
| `src/VirtualVision.App.Wpf` | 화면 |
| `src/VirtualVision.Cli` | 무인 실행 도구 `vv` |
| `plugins/` | PLC(Modbus, Mitsubishi MC), Motion, Camera, IO, 일반 장비, 텍스트 TCP 드라이버 |
| `sdk/` | proto와 C#, Python, C++ 샘플 |
| `samples/` | 샘플 프로젝트와 시나리오 |
| `tests/` | 테스트 프로젝트 |
| `tools/smoke` | 실제 앱을 조작하는 UI 스모크 테스트 (`-Language`로 한국어, 영어) |
| `tools/perf` | 성능 측정: 실시간 장시간 실행, 부하 도구 `vvload`, 대형 라인 화면 |
| `tools/license` | 판매자용 라이선스 발급 도구 `vvlic` (패키지에 넣지 않음) |
| `build`, `installer` | 패키지(`publish.ps1`), 오픈소스 고지, MSI 설치 프로그램 |
| `legal` | 테스트 버전 이용 약관 (초안) |
| `tools/cad` | STEP, IGES 변환기 |
| `src/native/VirtualVision.MxShim`, `tools/mxshim` | MX Component 대체 COM DLL (C++/ATL), 빌드와 검증 스크립트 |

## 문서

| 문서 | 내용 |
|---|---|
| [01-code-analysis.md](docs/01-code-analysis.md) | 이관 전 코드 분석과 결함 목록 |
| [02-architecture-design.md](docs/02-architecture-design.md) | 아키텍처 결정, 제조사 연결 전략 |
| [03-user-guide.md](docs/03-user-guide.md) | 실행 방법, 시나리오 작성, 외부 프로그램 연동 |
| [04-driver-guide.md](docs/04-driver-guide.md) | 드라이버 플러그인과 실기 어댑터 개발 |
| [05-status.md](docs/05-status.md) | 구현 현황, 미구현 항목, 알려진 한계 |
| [06-vendor-connection.md](docs/06-vendor-connection.md) | Basler, DALSA, Mitsubishi, Contec 무수정 연결 방안 |
| [07-commercialization.md](docs/07-commercialization.md) | 상용화 점검 목록: 테스트 버전 배포와 정식 판매 전에 할 일 |
| [08-license-sales.md](docs/08-license-sales.md) | 판매자용: 무료판·평가판·유료판, `vvlic`로 라이선스 발급, 발급 기록 |
| [09-tutorial-mx.md](docs/09-tutorial-mx.md) | 따라 하기: MX Component 장비 프로그램을 장비 없이 시험하고 자동으로 반복하기 |
| [release-notes.md](docs/release-notes.md) | 테스트 사용자용 릴리스 노트: 되는 것, 알려진 제한, 문제 보고 |
| [release-checklist.md](docs/release-checklist.md) | 테스트 버전 패키지 만들기와 배포 전 점검 |
| [perf-results.md](docs/perf-results.md) | 실시간 장시간 실행, 외부 접속 부하, 대형 라인 화면 측정 결과 |
| [en/](docs/en/README.md) | English: README, user guide, release notes |
