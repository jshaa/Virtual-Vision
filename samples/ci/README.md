# CI에서 VirtualVision 실행하기

장비 프로그램을 고칠 때마다 같은 시나리오를 자동으로 돌려, 사이클 실패나 사이클 타임 변화를 바로 알 수 있게 합니다.

| 파일 | 내용 |
|---|---|
| `github-actions.yml` | GitHub Actions 예제. 저장소의 `.github/workflows/`에 복사합니다 |
| `Jenkinsfile` | Jenkins 예제. 실행 결과를 Jenkins 테스트 결과로 보여 줍니다 |

## 준비

- VirtualVision과 라이선스가 설치된 Windows PC를 CI 실행기(self-hosted runner, Jenkins agent)로 씁니다. 라이선스는 PC에 고정되므로 클라우드의 임시 실행기에서는 쓸 수 없습니다.
- `vv run`, `vv soak`, `vv serve`는 유료판 기능입니다. 무료판에서는 종료 코드 2로 끝납니다.
- `VV_HOME` 환경 변수에 `vv.exe`가 있는 폴더를 지정합니다.

## 결과

- `--junit 결과.xml`: CI가 읽는 JUnit 형식. 시나리오 하나가 테스트 묶음 하나이고, `cycles`(모든 사이클 성공), `run.completed`(끝까지 실행), `soak.limits`(안정화 기준, `vv soak`만)가 각각 테스트입니다. 트레이스 해시, 사이클 수, 사이클 타임은 속성으로 들어갑니다.
- `--report 경로`: 사람이 보는 HTML과 도구용 JSON.
- 종료 코드: 0 성공, 1 사이클 실패 또는 조기 종료, 2 입력 오류나 라이선스 문제.

`--seed`를 고정하면 같은 프로그램에서 트레이스 해시가 매번 같습니다. 해시가 바뀌면 동작이 바뀐 것입니다.

## 고객 프로그램과 함께 실행

외부 프로그램(gRPC나 Modbus, MC 프로토콜로 접속하는 장비 프로그램)까지 함께 시험하려면 `vv serve`를 백그라운드로 띄우고 프로그램을 실행한 뒤, `vv serve`가 시나리오를 끝낼 때까지 기다립니다.

```powershell
$serve = Start-Process "$env:VV_HOME\vv.exe" -ArgumentList 'serve line\line.vvproj --scenario line\regression.scenario.json --cycles 50 --junit out\regression.xml' -PassThru -NoNewWindow
.\build\MyEquipmentProgram.exe --test
$serve.WaitForExit()
exit $serve.ExitCode
```
