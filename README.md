# Teaveloper 개인정보 가명처리기

AI 에이전트로 들어가는 길목에서 학교 개인정보를 가명으로 바꾸는 Windows 앱 (.NET 8 · Avalonia).
사용법은 [사용 설명서(MANUAL.md)](MANUAL.md)를 참고하세요.

## 원리

에이전트가 어떤 경로(HWP COM, 엑셀, 셸, MCP, 붙여넣기)로 내용을 읽을지 미리 알 수 없다.
그래서 경로마다 막지 않고, 모든 경로가 지나는 **모델 API 요청**에서 처리한다.

    에이전트 ──(실명)──> 127.0.0.1:8474 관문 ──(가명)──> api.anthropic.com
             <─(복원)──                       <─(가명)──

- 실패하면 닫힌다: 꺼짐·명단 없음·대응표 손상·해석 불가·모르는 통로 → 보내지 않는다.
- 로컬 도구(Bash·PowerShell·Read·Write 등)의 입력만 실명으로 복원한다. 웹·MCP·하위 에이전트·통신 명령은 가명 그대로.
- 인증 머리글은 전달만 하고 저장하지 않는다. `thinking` 서명 블록과 청구 머리글은 바꾸지 않는다.
- 대응표는 DPAPI(CurrentUser)로 암호화하고 번호를 재사용하지 않는다.
- 가명 번호는 무작위이고 작업(세션)마다 다르다 — 명단 순서와 작업 간 연결을 남기지 않는다.
- 대상은 이름·학번·주소·전화번호와 교사가 명단에 `기타` 로 넣은 말. 개인을 가리키는 부분만 바꾸고 학년·반, 시·군·구는 남긴다.
- 추측하지 않는다. 명단(트라이)과 형식이 뚜렷한 것만 끊고, 내용 판단·승인 대기는 하지 않는다.
- 이미 변환한 글은 다시 계산하지 않는다.
- 항상 켜 두기(기본): 내려받은 exe 가 `%LOCALAPPDATA%\Programs\TeaveloperPseudonymizer` 에 사본을 두고 넘긴다. 로그인 자동 실행(HKCU Run)과 시작 메뉴 바로가기는 사본을 가리킨다. 새 판을 실행하면 돌던 사본을 끄고 바꿔 끼운다.
- 관문을 쓸 수 없는 AI에는 교사가 확인한 가명 사본만 MCP 로 내준다. 복원·대응표 조회 도구는 없다.

## 구조

| 경로 | 내용 |
| --- | --- |
| `src/Pseudonymizer.Core` | 탐지기·대응표·문서 처리 |
| `src/Pseudonymizer.Gateway` | 관문(가림·복원·스트리밍)·Claude Code 설정 |
| `src/Pseudonymizer.Mcp` | `--mcp` 서버, AI 클라이언트 등록 |
| `src/Pseudonymizer.App` | Avalonia GUI·트레이 |
| `examples` | 시험용 가짜 명단·성적·점검표 |

## 빌드

    dotnet test
    dotnet publish src/Pseudonymizer.App -c Release -r win-x64

포털은 `.teacherapp.yml` 을 읽어 빌드한다. 아이콘은 `python3 assets/gen.py` 로 만든다(48px 이하는 `icon-small.svg`).

## 라이선스

[MIT License](LICENSE) © 2026 TeaveloperHQ
