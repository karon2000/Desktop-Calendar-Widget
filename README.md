# Desktop Calendar Widget

Windows 10/11 바탕화면 달력 위젯 (C# WPF / .NET 8). 구글 캘린더·구글 할 일 연동, 음력·공휴일 표시.

- 바탕화면에 고정 (Win+D에도 유지), 평소에는 클릭 통과 — **Ctrl + 왼쪽 Alt**를 누른 채 조작
- 구글 로그인은 브라우저 OAuth (PKCE). 토큰·캐시는 Windows DPAPI로 암호화해 `%AppData%\DesktopCalendarWidget`에 보관
- 관리자 권한 없이 실행되는 단일 exe, 설정 창, Windows 시작 시 자동 실행
- 위젯에서 일정·할 일 등록·수정·삭제 (반복 일정 포함)

## 문서

| 문서 | 내용 |
|---|---|
| [docs/01-design.md](docs/01-design.md) | 구조 설계 |
| [docs/02-poc-guide.md](docs/02-poc-guide.md) | 창 동작 PoC 확인 가이드 |
| [docs/03-google-setup.md](docs/03-google-setup.md) | Google Cloud 설정 (OAuth 클라이언트 만들기) |
| [docs/04-stage-3-1-check.md](docs/04-stage-3-1-check.md) | 3-1 달력 화면 확인 |
| [docs/05-stage-3-2-check.md](docs/05-stage-3-2-check.md) | 3-2 구글 로그인·동기화 확인 |
| [docs/06-stage-3-3-check.md](docs/06-stage-3-3-check.md) | 3-3 일정·할 일 등록·수정·삭제 확인 |
| [docs/07-stage-3-4-check.md](docs/07-stage-3-4-check.md) | 3-4 설정·자동 실행·최종 측정 확인 |
| [docs/08-install-guide.md](docs/08-install-guide.md) | **설치·사용 안내** (처음 쓰는 분은 여기부터) |

## 빌드

```bash
dotnet test tests/DesktopCalendarWidget.Core.Tests
dotnet publish src/DesktopCalendarWidget -c Release -r win-x64 -o artifacts/app
```

`client_secret_….json`은 저장소에 올리지 마세요 (실행 후 앱에서 파일을 선택하면 암호화해 보관).

## 구성

- `src/DesktopCalendarWidget.Core` — OS 무관 로직 (날짜·음력·공휴일, 칸 배치, 구글 OAuth·API, 동기화·캐시). Linux에서도 테스트
- `src/DesktopCalendarWidget` — WPF 앱 (창 동작, 화면)
- `src/DesktopCalendarWidget.PoC` — 창 동작 검증용 최소 앱
- `tests/DesktopCalendarWidget.Core.Tests` — xUnit
- `index.html`, `privacy.html` — OAuth 동의 화면용 홈페이지·개인정보처리방침
