# 라이선스 판매 절차 (판매자용)

대면 영업 없이 평가판과 유료 라이선스를 발급하는 절차입니다. 고객에게 주는 문서가 아닙니다. 사용자 쪽 설명은 [사용 안내서](03-user-guide.md) 1장 "무료판과 유료판"에 있습니다.

## 1. 에디션

| | 무료판 | 평가판 (Trial) | 유료판 (Pro) |
|---|---|---|---|
| 받는 방법 | 정식 버전 설치만 | `vvlic trial` | `vvlic perpetual` |
| 기간 | 없음 | 30일 (최대 90일), 끝나면 무료판 | 기한 없음. 구입 후 12개월 안에 나온 버전까지 적용 |
| 장비 수 | 5대 | 제한 없음 | 제한 없음 |
| gRPC 동시 연결 | 1개 | 제한 없음 | 제한 없음 |
| `vv run`, `vv soak`, `vv serve` | ✗ | ○ | ○ |
| `vv mx install` | ✗ | ○ | ○ |

라이선스가 주는 기능 이름은 `vvlic features`로 봅니다. 무료판 기능은 `(free edition)`으로 표시됩니다. 일부 기능만 파는 상품을 만들 때는 `vvlic perpetual ... --feature headless`처럼 기능을 골라 발급합니다.

테스트 버전(`-Channel test`)과 개발 빌드는 이 제한을 받지 않습니다. 제한은 정식 버전(`-Channel release`)에만 적용됩니다.

## 2. 처음 한 번 할 일

1. 키를 만듭니다. 개인키는 저장소와 고객 PC 밖에 두고, 오프라인 백업을 따로 둡니다. 개인키를 잃으면 새 키로 바꿔야 하고, 그러면 이미 발급한 라이선스가 모두 무효가 됩니다.

```bash
vvlic keygen D:/vv-keys/private.pem D:/vv-keys/public.pem
```

2. `public.pem` 내용을 `src/VirtualVision.Infrastructure/Licensing/LicenseService.cs`의 `ProductLicenseKey.PublicKeyPem`에 넣고 커밋합니다. 공개키는 저장소에 있어도 됩니다.
3. 발급 기록 파일(ledger) 위치를 정합니다. 예: `D:/vv-keys/ledger.csv`. 개인키와 같은 곳에 두고 함께 백업합니다.
4. 판매용 약관(`legal/terms.ko.txt`, `legal/terms.en.txt`)과 구입 안내 주소를 정하고 정식 버전을 만듭니다.

```bash
powershell -ExecutionPolicy Bypass -File build/publish.ps1 -Channel release -PurchaseUrl "https://구입-안내-주소" -SupportContact "문의 메일" -Installer
```

`vvlic`은 `tools/license`에서 빌드합니다. 패키지에는 들어가지 않습니다.

## 3. 평가판 발급

1. 고객이 PC ID를 보냅니다. 화면의 도움말 > VirtualVision 정보 > **PC ID 복사**, 또는 `vv license id`로 확인합니다. 32자리 16진수입니다.
2. 발급합니다. 같은 PC에 평가판을 두 번 발급하려 하면 기록을 보고 거부합니다(정말 필요하면 `--force`).

```bash
vvlic trial D:/vv-keys/private.pem acme-trial.vvlic "ACME 주식회사" --machine <PC ID> --ledger D:/vv-keys/ledger.csv
```

3. `.vvlic` 파일을 보냅니다. 고객은 도움말 > 라이선스 설치로 설치하고 다시 시작합니다.

## 4. 판매 발급

1. 결제를 확인합니다. 결제 화면이나 주문서에서 PC ID를 받습니다.
2. 발급합니다. `--order`에는 결제 번호를 적어 두면 환불이나 재발급 때 찾기 쉽습니다.

```bash
vvlic perpetual D:/vv-keys/private.pem acme.vvlic "ACME 주식회사" --machine <PC ID> --ledger D:/vv-keys/ledger.csv --order <결제 번호>
```

3. `.vvlic` 파일과 설치 방법을 보냅니다.

기본 업데이트 기간은 구입일부터 12개월입니다(`--update-months`로 바꿈). 기간이 끝난 뒤에 만든 버전에서는 무료판으로 돌아가고, 고객 화면에 이유가 표시됩니다. 기간 안에 나온 버전은 계속 유료판으로 동작합니다.

## 5. 이럴 때

| 상황 | 할 일 |
|---|---|
| 파일을 잃어버림 | 기록에서 같은 행을 찾아 같은 조건으로 다시 발급합니다 |
| PC를 바꿈 | 새 PC ID로 다시 발급하고, 기록에 바뀐 사실을 남깁니다. 오프라인 라이선스는 원격으로 취소할 수 없으므로 이전 PC에서 쓰지 않는다는 확인을 받습니다 |
| 업데이트 기간 연장 | 같은 PC ID로 `vvlic sign ... Pro --machine <PC ID> --all-features --updates-until <새 날짜>`를 발급합니다 |
| 환불 | 발급한 파일은 회수할 수 없습니다. 환불 조건을 약관에 미리 적어 둡니다 |
| PC 이름을 바꿔서 라이선스가 맞지 않음 | PC ID는 PC 이름과 Windows 설치 ID로 만들어집니다. 새 PC ID로 다시 발급합니다 (점검 목록 C15) |

## 6. 지켜야 할 것

- 개인키와 발급 기록은 저장소, 메일, 메신저에 올리지 않습니다.
- 라이선스는 정직한 고객을 위한 장치입니다. 복사 방지가 아니며, .NET 프로그램은 고쳐서 우회할 수 있습니다.
- 평가판과 유료판의 기간 계산은 `LicenseOffers`(`src/VirtualVision.Infrastructure/Licensing/LicenseOffers.cs`)에 있고 테스트로 확인합니다. 바꾸면 테스트도 함께 고칩니다.
