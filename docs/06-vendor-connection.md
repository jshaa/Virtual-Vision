# 벤더별 무수정 연결 방안

기준일: 2026-11-05

**요구사항:** 고객 프로그램을 수정하지 않고 연결한다.
**우선 벤더:** 카메라(DALSA, Basler), 모션(Mitsubishi, Contec), PLC(Mitsubishi, Contec), IO(Mitsubishi, Contec)

아래 내용은 이 PC에 설치된 MX Component, Sapera, CONTEC DIOWDM, Basler pylon으로 직접 확인한 결과와, 아직 확인하지 못한 것을 구분해 적었습니다.

## 1. 결론

무수정 연결 가능 여부는 **벤더가 아니라 고객 프로그램이 어떤 API를 부르는지**로 결정됩니다.

| 장비 | 고객 프로그램의 방식 | 연결 방법 | 상태 | 고객 쪽 변경 |
|---|---|---|---|---|
| Mitsubishi PLC, IO | 소켓으로 직접 SLMP/MC 통신 | MC 프로토콜 서버 | **완료** | IP, 포트 설정만 |
| Mitsubishi PLC, IO | MX Component (`ActUtlType` 등) | COM 호환 대체 | 미착수 | PC에 등록 1회 |
| Mitsubishi 모션 | PLC와 D/M으로 핸드셰이크 (RD77 등) | MC 서버 + 디바이스-축 연결 | 미착수 | IP, 포트 설정만 |
| Mitsubishi 모션 | PC 보드 전용 DLL | 같은 이름의 DLL로 대체 | 조사 필요 | DLL 배치 |
| Contec IO | API-DIO (`CDIO.dll`) | 같은 이름의 DLL로 대체 | 미착수 (유력) | 실행 파일 옆에 DLL 배치 |
| Contec 모션 | API-SMC | 같은 이름의 DLL로 대체 | SDK 필요 | DLL 배치 |
| Contec PLC | 모델 확인 필요 | Modbus TCP면 이미 가능 | 확인 필요 | IP, 포트 설정만 |
| Basler 카메라 | pylon SDK | pylon 내장 에뮬레이터 | **동작 확인**, 연동 미구현 | 환경 변수 1개 |
| Basler 카메라 | pylon SDK, 시리얼 번호로 선택 | GigE Vision 장치 에뮬레이션 | 미착수 | 없음 |
| DALSA 카메라 | Sapera LT, GigE | GigE Vision 장치 에뮬레이션 | 미착수 (실증 필요) | 없음 |
| DALSA 카메라 | Sapera LT, CameraLink 보드 | 드라이버 수준 대체 필요 | **방법 없음** | 별도 협의 |

## 2. Mitsubishi

### SLMP/MC 소켓: 완료

`plugins/VirtualVision.Drivers.Plc.Melsec`. 팔레트의 **PLC (Mitsubishi MELSEC)**, **IO (Mitsubishi X/Y)**입니다. 실제 PLC에 접속하던 프로그램은 IP와 포트만 바꾸면 됩니다.

| 항목 | 내용 |
|---|---|
| 프레임 | 3E, 4E, 바이너리, ASCII |
| 명령 | 일괄 읽기/쓰기(0401, 1401), 랜덤 읽기/쓰기(0403, 1402), 모델명(0101) |
| 디바이스 | X, Y, M, L, F, V, B, SM, D, W, R, ZR, SD. iQ-R 확장 주소 포함 |
| 오류 주입 | 지연, 종단 코드, 무응답, 연결 끊김, 태그 고정 |
| 검증 | 매뉴얼 프레임, 제3자 클라이언트 IoTClient로 실제 TCP 통신 |

**미지원:** 버퍼 메모리(U\G), 파일 레지스터 블록 전환, 원격 RUN/STOP. 실제 PLC 실기와의 비교 시험은 하지 않았습니다.

### MX Component: 별도 방식 필요

이 PC의 MX Component로 Ethernet 연결을 열어 보니 **MC 프로토콜이 아니라 TCP 5007에 `5A 00 00 FF`로 시작하는 전용 프로토콜(MELSOFT)**을 보냈습니다. 그래서 MC 서버로는 연결되지 않습니다. 이 접속이 들어오면 앱이 원인을 알람으로 표시합니다.

| 방법 | 내용 | 평가 |
|---|---|---|
| **COM 호환 대체 (권장)** | `ActUtlType`, `ActProgType`과 같은 인터페이스의 COM 서버를 만들어, 기존 CLSID를 가상 PLC로 연결 (`TreatAs`). 고객 코드 수정 없음 | 인터페이스가 공개된 TLB로 제공되어 현실적. 관리자 권한으로 등록 필요. EULA 검토 필요 |
| GX Simulator3 연계 | 고객이 논리 국번 설정을 시뮬레이터로 변경 | GX Works3 라이선스 필요. 우리 시나리오와 시간 동기 불가 |
| MELSOFT 프로토콜 에뮬레이션 | 전용 프로토콜 분석 후 구현 | **권장하지 않음.** 문서가 없고 버전 추종 부담과 법적 위험이 큼 |

### 모션

Mitsubishi 서보는 대개 PC가 직접 제어하지 않습니다. 구성에 따라 방법이 다릅니다.

| 구성 | 방법 |
|---|---|
| PC ↔ PLC ↔ RD77/QD77 ↔ 서보 | PC 프로그램은 D, M으로 PLC와 핸드셰이크만 합니다. MC 서버는 완성되어 있고, **디바이스(기동, 목표, 완료, 현재값)와 가상 축을 잇는 연결 기능**이 필요합니다. 래더는 실행하지 않습니다 |
| PC ↔ MR-MC 보드 | 전용 DLL 대체. SDK 확인 필요 |

## 3. Contec

**API-DIO:** 이 PC의 `CDIO.dll`을 확인한 결과 `Dio`로 시작하는 함수가 108개입니다. DLL 이름으로 링크하므로 **고객 실행 파일 옆에 같은 이름의 DLL을 두면** 설치나 레지스트리 변경 없이 대체할 수 있습니다. 먼저 자주 쓰는 함수(`DioInit`, `DioExit`, `DioInpBit`, `DioOutBit`, `DioInpByte`, `DioOutByte`, `DioGetErrorString` 등)부터 구현하고, 구현하지 않은 함수는 오류 코드를 돌려주며 호출 내역을 남기는 방식을 제안합니다.

**API-SMC(모션):** 이 PC에 SDK가 없어 함수 목록을 확인하지 못했습니다. 같은 방식이 가능할 것으로 보이나, SDK나 고객 코드가 필요합니다.

**PLC:** 어떤 제품인지 확인이 필요합니다. CONPROSYS처럼 Modbus TCP를 지원하는 제품이면 기존 Modbus 드라이버로 바로 연결됩니다.

## 4. 카메라

### Basler: 두 가지 방법

**pylon 내장 에뮬레이터 (동작 확인).** `PYLON_CAMEMU=1`을 설정하면 pylon이 가상 카메라를 스스로 제공합니다. 소프트웨어 트리거 3회 촬상에 성공했고, `ImageFilename`으로 이미지 폴더를 지정할 수 있습니다.

| 한계 | 영향 |
|---|---|
| 모델명 `Emulation`, 시리얼 `0815-0000` 고정 | 시리얼이나 모델로 카메라를 고르는 코드는 찾지 못함 |
| 우리 엔진 밖에서 동작 | 촬상 시각과 오류 주입을 시나리오로 제어할 수 없음 |

**GigE Vision 장치 에뮬레이션.** 네트워크에 진짜 카메라처럼 나타나는 방식입니다. 시리얼과 모델을 자유롭게 정할 수 있고, 시간과 오류를 완전히 제어할 수 있어 **Basler와 DALSA를 한 번에 해결**합니다. 대신 GVCP, GVSP, GenICam XML 구현이 필요합니다.

### DALSA

Sapera LT에 내장 에뮬레이터가 있다는 자료는 찾지 못했습니다. 있다고도, 없다고도 확인하지 못했습니다.

- **GigE 카메라:** GigE Vision 에뮬레이션이 유일한 무수정 경로입니다. **Sapera가 Teledyne 제품이 아닌 장치를 받아들이는지 실증이 먼저 필요합니다.**
- **CameraLink 프레임 그래버(Xtium 등):** 네트워크가 없어 지금 설계로는 수정 없이 연결할 방법이 없습니다.

## 5. 권장 순서

| 순서 | 작업 | 이유 |
|---|---|---|
| 1 | Contec DIO DLL 대체 | 가장 빠르고, 같은 방식을 API-SMC와 다른 벤더 DLL에 재사용 |
| 2 | GigE Vision 에뮬레이션 실증 | 카메라 두 벤더의 공통 해법. 실패 위험이 가장 커서 먼저 확인할 가치가 있음 |
| 3 | MX Component COM 대체 | 고객 프로그램이 MX Component를 쓸 때만 필요 |
| 4 | PLC 디바이스-가상 축 연결 | Mitsubishi 모션 |
| 5 | Basler 에뮬레이터 연동 | GigE 실증이 실패할 때의 대안 |

## 6. 필요한 확인

| 질문 | 왜 필요한가 |
|---|---|
| 고객 프로그램은 Mitsubishi에 어떻게 접속하나요? MX Component인가요, 소켓 직접인가요? | 이미 완성인지, COM 대체가 필요한지 갈립니다 |
| DALSA 카메라는 GigE인가요, CameraLink인가요? | CameraLink면 지금 설계로는 불가능합니다 |
| 고객 프로그램은 Sapera, pylon을 직접 호출하나요? HALCON, VisionPro를 거치나요? | 후자는 해당 소프트웨어의 카메라 인터페이스까지 확인해야 합니다 |
| 카메라를 시리얼 번호나 이름으로 선택하나요? | Basler 에뮬레이터로 충분한지 판단합니다 |
| Mitsubishi 서보는 어떤 구성인가요? PLC + RD77 등인가요, PC 보드인가요? | 모션 연결 방식이 달라집니다 |
| Contec 모션 보드와 PLC의 모델은 무엇인가요? API-SMC SDK를 받을 수 있나요? | 함수 목록을 확인해야 합니다 |
| 고객 시험 PC에 관리자 권한이 있나요? | COM 대체와 일부 가상 네트워크 구성에 필요합니다 |

**법무 확인:** DLL과 COM 대체는 벤더 API와 같은 이름의 인터페이스를 직접 구현합니다. 벤더 코드를 포함하지 않고 공개된 인터페이스만 따르지만, 상용 배포 전 라이선스 조항 검토가 필요합니다.

## 참고 자료

- [Basler pylon Camera Emulation](https://docs.baslerweb.com/camera-emulation)
- [Teledyne DALSA Sapera LT](https://teledynedalsa.com/sapera-lt)
- [Aravis (GigE Vision 구현 참고)](https://aravisproject.github.io/aravis/aravis-stable)
- MX Component 헤더와 매뉴얼: `C:\Program Files (x86)\MELSOFT\ACT` (설치본)
