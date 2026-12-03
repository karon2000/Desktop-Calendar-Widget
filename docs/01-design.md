# Desktop Calendar Widget — 구조 설계 (산출물 1) v2

작성일: 2026-12-03 / 기준: 개발 프롬프트 v1 + 1·2차 검토 답변 + UI 스크린샷

---

## 0. 결정 사항 요약

| 항목 | 결정 |
|---|---|
| 이름 | **Desktop Calendar Widget** (코드: `DesktopCalendarWidget`, 데이터 폴더: `%AppData%\DesktopCalendarWidget`) |
| 상단 아이콘 | ① 할 일 패널 ② 기간 불러오기 ③ 지금 동기화 ④ 계정 / ← → 이전·다음 달 / ≡ 메뉴 |
| 할 일 목록 | 위젯 **옆 패널** (①로 열고 닫음) + 마감일 있는 할 일은 날짜 칸에도 표시 |
| 일정 표시 | 줄 앞에 **캘린더 색 막대**, 일정은 `1. 제목`, 할 일은 `☐ 제목` / `☑ 제목` |
| 월 경계 | 앞·뒤 달 날짜를 **같은 줄에 표시**(일정 포함), 경계는 **굵은 선** + `N월` 탭 |
| 특별한 날 | **공휴일만** 표시 (24절기·기념일은 표시 안 함) |
| 셀 넘침 | `+N` 표시 → 수정키+클릭 시 그날 전체 목록 창 |
| 오프라인 등록 | 등록·수정·삭제 차단 + 안내 (큐잉 없음) |
| 동기화 | 기간 조회 방식 (`timeMin/timeMax` + `singleEvents=true`). syncToken 사용 안 함 |
| 먼 달 일정 | 달 이동 시 자동 조회 + **기간 불러오기** 기능 |
| 편집 창 | 위젯과 별개의 창 (위젯 본체는 WS_EX_NOACTIVATE라 글자 입력 불가) |
| 수정키 감지 | 폴링 (GetAsyncKeyState, 40ms). Alt는 왼쪽만 인식 (오른쪽 Alt = 한/영) |
| OAuth 스코프 | `calendar.events` + `calendar.calendarlist.readonly` + `tasks` |

---

## 1. UI 명세

> **3-1 피드백 반영 (2026-12-03)** — 아래 표·그림보다 이 내용이 우선
> - 상단 가운데: `◀ 2026년 12월 ▶ [오늘]` — 보고 있는 연·월만 표시. 연 클릭 = 연도 선택(9개씩 넘기기), 월 클릭 = 12개월 선택. 오늘 날짜·음력 제목은 없앰
> - ← → 아이콘은 오른쪽 아이콘 줄에서 빼고 제목 좌우로 이동
> - 날짜 칸 머리 줄: `25일 [N월]` 왼쪽 · `(음)11.17` 오른쪽 정렬. 공휴일 이름은 그 아래 줄 (공휴일인 날만 한 줄 차지)
> - 주차 열 없앰
> - ☐/☑ 완료 체크는 칸·패널 모두 버튼으로 동작

### 1.1 전체 배치

```
┌──────────────────────────────────────────────────────────────────────┐┌──────────────────┐
│        오늘은 2026년9월11일 금요일 (음)8.1   [①][②][③][④●][←][→][≡]  ││ 할 일  [목록 ▾][+]│
├──┬────────┬────────┬────────┬────────┬────────┬────────┬────────┤├──────────────────┤
│  │ 일요일 │ 월요일 │ 화요일 │ 수요일 │ 목요일 │ 금요일 │ 토요일 │││ ▸ 지난 마감 (1)    │
├──┼────────┼────────┏━9월━━━━┷━━━━━━━━┷━━━━━━━━┷━━━━━━━━┷━━━━━━━━┥│ ▌☐ 보고서   9/10 │
│36│30(음)7.18│31(음)7.19┃1(음)7.20│2(음)7.21│3(음)7.22│4(음)7.23│5(음)7.24││ ▸ 오늘           │
│  │▌1.피드..10차│        ┃        │        │        │▌1.피드..1차│        ││ ▌☐ 장보기   9/11 │
├━━┷━━━━━━━━┷━━━━━━━━┛────────┼────────┼────────┼────────┼────────┤│ ▸ 예정           │
│37│6 (음)7.25│7 (음)7.26│8 ...   │9 ...   │10 ...  │╔11 오늘╗│12 ...  ││ ▌☐ 월세 만료 2028/7│
│  │        │        │        │▌1.피드..3차│        │║▌1.피드..4차║│        ││ ▸ 마감일 없음     │
│  │        │        │        │        │        │║▌☐ 장보기 ║│        ││ ▌☐ 책 반납        │
├──┼────────┼────────┼────────┼────────┼────────┼────────┼────────┤│ ▸ 완료 (3) [접힘] │
│39│20      │21      │22      │23      │24 추석 연휴│25 추석 │26 추석 연휴││                  │
└──┴────────┴────────┴────────┴────────┴────────┴────────┴────────┘└──────────────────┘
   주말 열(일·토) = 갈색 반투명 / 평일 = 파란색 반투명 / 격자선 = 옅은 선 / 월 경계 = 굵은 선
```

### 1.2 상단 바

| 요소 | 동작 (모두 수정키를 누른 상태에서) |
|---|---|
| 제목 | **오늘** 날짜·요일·음력. 클릭 → 오늘이 있는 달로 이동 |
| ① 할 일 | 옆 패널 열기/닫기 |
| ② 기간 불러오기 | 기간 불러오기 창 |
| ③ 동기화 | 즉시 동기화. 동기화 중에는 회전, 실패 시 빨간 점 |
| ④ 계정 | 로그인/로그아웃·계정 정보. 빨간 점 = 로그인 필요 또는 인증 오류 |
| ← → | 이전·다음 달 |
| ≡ | 메뉴: 설정, 새로고침, 위젯 숨기기, 종료 |
| 바 빈 곳 드래그 | 위젯 이동 |
| 오프라인 | 제목 옆에 `오프라인` 표시 |

### 1.3 달력 격자

| 요소 | 명세 |
|---|---|
| 행 개수 | 보는 달이 걸친 주 수(4~6주), 행 높이 균등 |
| 앞·뒤 달 날짜 | 같은 줄에 보는 달과 **같은 형식**으로 표시 (음력·공휴일·일정 포함) |
| 월 경계선 | 앞 달↔보는 달, 보는 달↔다음 달 사이를 계단 모양 **굵은 선**(2px, 강조색)으로 구분 |
| `N월` 탭 | 각 달 1일 칸 위쪽 경계선에 작은 탭 (보는 달은 진하게, 다음 달은 옅게) |
| 날짜 줄 | `일 (음)월.일` + 공휴일이면 이름. 공휴일은 날짜와 이름을 **공휴일 글자색**(기본 노란색 계열)으로 |
| 오늘 | 밝은 테두리 |
| 주말 열 | 일·토 열 배경색을 따로 지정 (기본 갈색 반투명) |
| 주차 | 왼쪽 열, 기본 ISO 8601 (설정에서 끄기 가능) |

### 1.4 날짜 칸 안의 항목

```
▌1. 팀 회의          ← 색 막대 = 일정이 속한 캘린더 색
▌2. 피드메이커 4차
▌☐ 장보기            ← 색 막대 = 할 일 색 (설정, 기본 흰색 계열)
▌☑ 우편 발송         ← 완료한 할 일 = 취소선 + 흐리게
 +2                  ← 넘침
```

- 순서: 종일 일정 → 시간 일정(시작 시각순) → 할 일(미완료 → 완료)
- 번호는 일정에만 붙임. 할 일은 ☐/☑로 구분
- 여러 날 일정은 해당하는 모든 날 칸에 표시
- 칸에 들어가는 줄 수는 칸 높이와 글꼴 크기로 계산. 넘치면 마지막 줄을 `+N`으로 바꿈
- 수정키+클릭: 빈 곳 → 일정 등록 / 일정 → 일정 편집 / ☐·☑ → 완료 전환 / 할 일 제목 → 할 일 편집 / `+N` → 그날 목록 창

### 1.5 할 일 옆 패널

| 항목 | 명세 |
|---|---|
| 위치 | 위젯 오른쪽에 붙음. 오른쪽에 공간이 없으면(모니터 작업 영역 밖) 왼쪽에 붙음 |
| 크기 | 기본 너비 240 DIP, 높이는 위젯과 같음. 패널 바깥 가장자리 드래그로 너비 조절 |
| 창 동작 | 위젯과 같은 창 안에 포함(창 너비가 늘어남) → 클릭 통과·수정키·바탕화면 고정을 따로 처리할 필요 없음 |
| 머리 | 할 일 목록 선택(표시하도록 설정한 목록들, `전체` 포함), `+` 추가 |
| 묶음 | 지난 마감 / 오늘 / 예정 / 마감일 없음 / 완료(기본 접힘). 묶음 머리 클릭으로 접기·펼치기 |
| 항목 | `▌☐ 제목  마감일`. ☐ 클릭 → 완료, 제목 클릭 → 편집 |
| 상태 저장 | 열림 여부·너비·선택 목록·접힘 상태를 settings.json에 저장 |

---

## 2. 솔루션 구성

```
DesktopCalendarWidget/
├─ DesktopCalendarWidget.sln
├─ src/
│  ├─ DesktopCalendarWidget.Core/         net8.0 (OS 무관, 단위 테스트 대상)
│  │   ├─ Domain/        CalendarEvent, TaskItem, CalendarInfo, TaskListInfo,
│  │   │                 DayInfo, Recurrence, Reminder, YearMonth
│  │   ├─ Calendar/      LunarDateService, HolidayClassifier, WeekNumberService,
│  │   │                 MonthGridBuilder, DayItemsComposer(칸 안 항목 정렬·넘침 계산)
│  │   ├─ Tasks/         TaskGrouper(지난 마감/오늘/예정/마감일 없음/완료)
│  │   ├─ Sync/          SyncWindowPlanner, ISyncSource, SyncEngine, RetryPolicy
│  │   ├─ Editing/       RecurrenceRuleBuilder, RecurringEditPlanner("이후 모두" 분할)
│  │   └─ Settings/      AppSettings (+ 기본값, 검증)
│  │
│  ├─ DesktopCalendarWidget/              net8.0-windows, WPF, 실행 파일
│  │   ├─ App.xaml(.cs)                   시작, Mutex, DI 구성
│  │   ├─ Native/NativeMethods.cs         모든 P/Invoke
│  │   ├─ Shell/
│  │   │   ├─ ModifierKeyWatcher          수정키 + 커서 위치 폴링
│  │   │   ├─ ClickThroughController      WS_EX_TRANSPARENT 전환, 상태 머신
│  │   │   ├─ DesktopPinner               바탕화면 고정 (전략 A/B)
│  │   │   ├─ ShowDesktopWatcher          Win+D 감지·복원
│  │   │   ├─ WindowPlacementService      모니터·DPI 기준 위치 저장/복원, 패널 방향 결정
│  │   │   ├─ TrayIconService
│  │   │   └─ AutoStartService            HKCU\...\Run
│  │   ├─ Google/
│  │   │   ├─ GoogleAuthService           OAuth 루프백, 토큰
│  │   │   ├─ DpapiDataStore              IDataStore 구현 (토큰 암호화)
│  │   │   ├─ GoogleCalendarGateway
│  │   │   └─ GoogleTasksGateway
│  │   ├─ Storage/
│  │   │   ├─ CacheStore                  월 단위 캐시 (DPAPI 암호화 JSON)
│  │   │   └─ SettingsStore               settings.json
│  │   ├─ ViewModels/                     WidgetVM, DayCellVM, DayItemVM, TaskPanelVM,
│  │   │                                  EventEditorVM, TaskEditorVM, DayListVM,
│  │   │                                  SettingsVM, RangeImportVM
│  │   └─ Views/
│  │       ├─ WidgetWindow                상단 바 + 달력 격자 + 할 일 패널
│  │       ├─ Controls/MonthGrid, DayCell, MonthBoundaryOverlay, TaskPanel
│  │       └─ EventEditorWindow, TaskEditorWindow, DayListWindow,
│  │          SettingsWindow, RangeImportWindow, AccountWindow
│  └─ DesktopCalendarWidget.PoC/          산출물 2 (창 동작만 검증하는 최소 앱)
├─ tests/
│  └─ DesktopCalendarWidget.Core.Tests/   xUnit
└─ docs/
```

**Core를 분리하는 이유:** 날짜 계산, 칸 안 항목 배치, 할 일 묶음, 동기화 범위, 반복 일정 분할은 버그가 나기 쉬운데 Windows 없이 테스트할 수 있어야 함.

### 사용 패키지
| 패키지 | 용도 |
|---|---|
| CommunityToolkit.Mvvm | MVVM |
| Microsoft.Extensions.DependencyInjection | DI |
| Google.Apis.Calendar.v3 / Tasks.v1 / Auth | 구글 API |
| System.Security.Cryptography.ProtectedData | DPAPI |
| H.NotifyIcon.Wpf | 트레이 아이콘 |
| Serilog + Serilog.Sinks.File | 일 단위 롤링 로그 |
| xUnit | 테스트 |

음력은 .NET 내장 `KoreanLunisolarCalendar` 사용 (지원 범위: ~2050년).

---

## 3. 클래스 다이어그램 (주요 부분)

```mermaid
classDiagram
    direction LR

    class WidgetWindow {
        WM_NCHITTEST 처리(이동/리사이즈)
        +bool IsTaskPanelOpen
    }
    class ClickThroughController {
        +WidgetMode Mode
        +EnterInteractive()
        +ReturnToPassThrough()
    }
    class ModifierKeyWatcher {
        +ModifierCombo Combo
        +event ActiveChanged(bool)
        -DispatcherTimer 40ms
    }
    class DesktopPinner {
        +PinStrategy Strategy
        +Pin(hwnd)
        +Unpin(hwnd)
    }
    class ShowDesktopWatcher {
        +event DesktopShown
    }
    class WindowPlacementService {
        +Save(hwnd)
        +Restore(hwnd)
        +PanelSide DecidePanelSide(rect, panelWidth)
    }

    WidgetWindow --> ClickThroughController
    ClickThroughController --> ModifierKeyWatcher
    WidgetWindow --> DesktopPinner
    DesktopPinner --> ShowDesktopWatcher
    WidgetWindow --> WindowPlacementService

    class WidgetViewModel {
        +YearMonth ViewedMonth
        +ObservableCollection~DayCellVM~ Cells
        +TaskPanelViewModel TaskPanel
        +bool IsOffline
        +GoToMonth(YearMonth)
    }
    class TaskPanelViewModel {
        +TaskListInfo SelectedList
        +ObservableCollection~TaskGroupVM~ Groups
        +ToggleComplete(TaskItem)
    }
    class MonthGridBuilder {
        +Build(YearMonth, DayOfWeek) MonthGrid
    }
    class MonthGrid {
        +DayCell[] Cells
        +BoundarySegment[] Boundaries
    }
    class DayItemsComposer {
        +Compose(date, events, tasks, maxLines) DayItems
    }
    class DayInfoProvider {
        LunarDateService
        HolidayClassifier
    }
    class TaskGrouper {
        +Group(tasks, today) TaskGroup[]
    }
    class SyncEngine {
        +SyncNowAsync()
        +EnsureMonthLoadedAsync(YearMonth)
        +ImportRangeAsync(from, to, progress, ct)
        +event DataChanged
    }
    class SyncWindowPlanner {
        +Plan(today, viewed) MonthRange[]
    }
    class ISyncSource {
        <<interface>>
        +GetEventsAsync(calId, range)
        +GetTasksAsync(listId, range)
        +Event CRUD
        +Task CRUD
    }
    class CacheStore {
        +Load(YearMonth) MonthCache
        +Save(MonthCache)
    }

    WidgetViewModel --> MonthGridBuilder
    MonthGridBuilder --> MonthGrid
    WidgetViewModel --> DayItemsComposer
    WidgetViewModel --> DayInfoProvider
    WidgetViewModel --> TaskPanelViewModel
    TaskPanelViewModel --> TaskGrouper
    WidgetViewModel --> SyncEngine
    TaskPanelViewModel --> SyncEngine
    SyncEngine --> SyncWindowPlanner
    SyncEngine --> ISyncSource
    SyncEngine --> CacheStore
    ISyncSource <|.. GoogleGateway
    GoogleGateway --> GoogleAuthService
```

`MonthGrid.Boundaries`: 월 경계 굵은 선을 이루는 선분 목록. `MonthBoundaryOverlay`가 격자 위에 그림 (칸 테두리와 분리해 계단 모양을 정확히 그리기 위함).

---

## 4. 창 상태 전이도

편집 창은 별도 창이므로 위젯 본체는 **마우스 입력을 받는지 여부만** 관리. 할 일 패널은 위젯 창 안에 있으므로 같은 상태를 따름.

```mermaid
stateDiagram-v2
    [*] --> PassThrough

    PassThrough --> Interactive : 수정키 누름 AND 커서가 위젯(패널 포함) 위
    Interactive --> PassThrough : 수정키 뗌 OR 커서가 위젯 밖으로

    Interactive --> Captured : 마우스 버튼 누름 (이동/리사이즈/패널 너비 드래그)
    Captured --> Interactive : 버튼 뗌 + 수정키 유지
    Captured --> PassThrough : 버튼 뗌 + 수정키 뗌

    Interactive --> MenuOpen : 우클릭 또는 ≡
    MenuOpen --> PassThrough : 메뉴 닫힘 (수정키 뗌)
    MenuOpen --> Interactive : 메뉴 닫힘 (수정키 유지)

    Interactive --> PassThrough : 칸/일정/할 일 클릭 → 편집 창 열기
    note right of PassThrough
        편집 창(EventEditorWindow 등)은 독립 창.
        열려 있는 동안에도 위젯은 클릭 통과.
        저장/취소 후 위젯 갱신.
    end note

    PassThrough --> Hidden : 트레이 "숨기기"
    Hidden --> PassThrough : 트레이 "보이기"
```

| 상태 | WS_EX_TRANSPARENT | 테두리·리사이즈 핸들 | 비고 |
|---|---|---|---|
| PassThrough | 켬 | 숨김 | 모든 클릭이 바탕화면으로 |
| Interactive | 끔 | 표시 | 커서 = 손 모양 |
| Captured | 끔 | 표시 | 수정키를 떼도 유지 |
| MenuOpen | 끔 | 표시 | |
| Hidden | - | - | 창 숨김 |

전환 지연 목표: 수정키를 누른 뒤 40ms 이내.

---

## 5. 창 동작 구현 설계

### 5.1 클릭 통과
- WPF `WindowStyle=None`, `AllowsTransparency=True`, `ShowInTaskbar=False`
- `SourceInitialized`에서 확장 스타일 설정: `WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE`
- 전환: `SetWindowLongPtr(GWL_EXSTYLE)` + `SetWindowPos(SWP_FRAMECHANGED|SWP_NOMOVE|SWP_NOSIZE|SWP_NOZORDER|SWP_NOACTIVATE)`
- 주의: `AllowsTransparency=True`는 소프트웨어 합성이라 창이 클 때 리사이즈 중 CPU가 오름. 유휴 시에는 문제 없음 → PoC에서 측정

### 5.2 수정키 감지
- `DispatcherTimer` 40ms: `GetCursorPos` + 위젯 영역 확인 → 영역 안일 때만 `GetAsyncKeyState`로 수정키 확인
- Ctrl/Shift/Win은 좌우 모두, Alt는 `VK_LMENU`만 인식
- 위젯이 숨겨져 있으면 타이머 정지. 훅을 쓰지 않으므로 해제 누락 위험 없음

### 5.3 이동·크기 조절
- Interactive 상태에서 `WM_NCHITTEST`에 응답: 상단 바 빈 곳 = `HTCAPTION`, 가장자리 6px = `HTLEFT/HTRIGHT/HTTOP/HTBOTTOM/HT…LEFT…`
- Windows 기본 이동·리사이즈 루프 사용. 최소 크기는 `WM_GETMINMAXINFO` (달력 480×320 DIP + 패널이 열려 있으면 패널 최소 너비 160 DIP)
- 패널을 열고 닫을 때 달력 부분의 화면 위치는 고정 (패널이 왼쪽에 붙는 경우 창의 X 좌표를 패널 너비만큼 이동)
- `WM_EXITSIZEMOVE` 시 위치 저장

### 5.4 바탕화면 고정 — **전략 B 확정** (PoC 1차, Windows 11 26H2 빌드 26300)

PoC 1차에서 전략 B로 18개 항목 중 15개 성공. 실패·부분 3건(Esc, 탐색기 재시작, 메모리)은 고정 방식과 무관한 구현 문제로 PoC v0.2에서 수정.
**PoC v0.2: 18개 항목 모두 성공 (합격, 2026-12-03).** 탐색기 재시작 시 약 1초 만에 다시 고정됨(위젯 재생성 0회 — 창은 파괴되지 않고 소유자만 잃음). 유휴 CPU 평균 0.21%, 메모리 정리 후 작업 집합 91MB / 전용 148MB.
본 구현에 그대로 가져갈 것: 압축 끈 단일 exe, Win32 직접 트레이, 닫으면 해제되는 보조 창, 시작·창 닫은 뒤 메모리 정리, 적응형 폴링(100ms/40ms), 2초 상태 점검.
확정 규칙: 소유자 = Progman + 항상 "z-order상 가장 위 바탕화면 창(Progman/WorkerW) 바로 위" + 2초 주기 상태 점검(Progman 변경 시 다시 고정, 창 파괴 시 재생성).
26H2 구조: 최상위 Progman 아래에 SHELLDLL_DefView와 WorkerW(배경)가 자식으로 있음. 최상위 WorkerW는 모두 숨김 상태.

아래는 비교 기록.

| | 전략 A: WorkerW 자식으로 붙이기 | 전략 B: 최상위 창 + 맨 아래 유지 (권장 후보) |
|---|---|---|
| 방법 | Progman에 `0x052C` 전송 → 아이콘 뒤 WorkerW 찾기 → `SetParent` | 소유자를 Progman으로 설정 + `WM_WINDOWPOSCHANGING`에서 항상 `HWND_BOTTOM` 강제 |
| Win+D | 바탕화면 일부라 자동 유지 | `SetWinEventHook(EVENT_SYSTEM_FOREGROUND)`로 바탕화면이 전면에 온 것을 감지 → 다시 표시 |
| 장점 | Win+D·창 전환에 가장 안정적 | 구조가 단순, WPF 입력·DPI가 정상 동작 |
| 위험 | Win11 24H2부터 WorkerW가 Progman 안으로 이동해 구조가 버전마다 다름 / 다른 프로세스 창의 자식이 되면 WPF 입력·포커스·DPI 이상 가능 / Explorer 재시작 시 창이 함께 사라짐 | Win+D 직후 짧은 깜빡임 가능 / 일부 바탕화면 꾸미기 앱과 충돌 |
| 공통 | Explorer 재시작 감지(`TaskbarCreated` 메시지) → 다시 고정 | |

PoC 검증 항목: Win+D 2회, Win+M, 바탕화면 아이콘 클릭·드래그, 다른 창 최대화/복원, Explorer 재시작, 절전 복귀, 모니터 연결 해제. 대상: Win10 / Win11 23H2 / Win11 24H2 이상 (보유하신 환경 기준).

### 5.5 듀얼 모니터·DPI
- `app.manifest`: `PerMonitorV2`
- 저장: `{ monitorDeviceName, monitorBoundsAtSave, relativeRect(DIP), dpi }`
- 복원: 같은 장치 이름의 모니터 → 없으면 주 모니터 → 작업 영역 안으로 위치 보정
- 다른 DPI 모니터로 이동 시 WPF `DpiChanged` 처리 (DIP 기준이라 크기 유지)
- `WM_DISPLAYCHANGE` 수신 시 위치·패널 방향 재확인

---

## 6. 날짜 정보 (Core/Calendar)

| 서비스 | 방법 | 테스트 |
|---|---|---|
| LunarDateService | `KoreanLunisolarCalendar`. 윤달은 `GetLeapMonth`로 보정해 `(음)윤6.3` 형식 | 2026~2030 설날·추석 날짜 대조 |
| HolidayClassifier | 구글 공휴일 캘린더의 일정 중 **공휴일만** 남기고 기념일은 버림. 일정 설명이 "공휴일"인지로 판단 | PoC에서 실제 응답 형식 확인 후 확정. 판단이 안 되면 법정 공휴일 이름 목록(대체공휴일·임시공휴일 포함)으로 대체 |
| WeekNumberService | ISO 8601(월요일 기준) / 일요일 기준 선택 | 연말·연초 경계 |
| MonthGridBuilder | 주 시작 요일 반영, 4~6행, 월 경계 선분 계산 | 1일이 주 첫날인 달, 2월이 정확히 4주인 달 |
| DayItemsComposer | 정렬, 번호, 넘침(`+N`) 계산 | 줄 수 0~N, 여러 날 일정, 종일/시간 혼합 |
| TaskGrouper | 오늘 기준 묶음 | 마감일 = 오늘/어제/없음, 완료 항목 |

`KoreanLunisolarCalendar` 지원 범위(~2050년)를 넘으면 음력 표시 생략.

---

## 7. 구글 연동

> **3-2 구현 메모 (2026-12-03)** — 아래 계획과 달라진 점
> - 구글 클라이언트 라이브러리(Google.Apis.*) 대신 `HttpClient`로 REST 직접 호출 (`Core/Google/GoogleApiClient`). 단일 exe 크기·메모리 절약, PKCE를 직접 제어.
> - 루프백 수신은 `HttpListener`가 아니라 `TcpListener(127.0.0.1, 빈 포트)` — URL 예약(관리자 권한) 문제 없음.
> - OAuth·API·동기화·캐시 모두 Core에 두고 Linux에서 단위 테스트 (DPAPI만 앱의 `DpapiProtector`).
> - 계정 화면은 3-4 설정 창과 별도인 `AccountWindow` (④ 아이콘, 트레이 메뉴, 첫 실행 시 자동).
> - 캐시: `cache\meta.dat`(캘린더·할 일 목록), `cache\tasks.dat`, `cache\events\yyyy-MM.dat`. 로그아웃·다른 계정 로그인 시 전부 삭제.
> - 달 이동 시 최근 2분 안에 받은 달은 다시 받지 않음.
> - 실행 인수 `--fake` = 3-1 가짜 데이터로 화면 확인.
> - (3-2 2차) 칸 안 항목은 구글 캘린더 월 보기처럼 **색 막대 + 막대 안 글자**. 여러 날 일정은 주 단위로 이어진 막대 (`Core/Calendar/MonthLayoutBuilder` 줄 배정, `Controls/EventLayer`가 한 번에 그림). 공휴일이 있는 주는 행 전체가 한 줄을 공휴일 이름에 내줌.
> - 할 일 조회는 ① 미완료 ② `completedMin` 이후 완료 두 번으로 나눔 (한 번에 주면 미완료가 빠짐).
> - 구글 할 일 API는 **반복 할 일의 현재 회차를 돌려주지 않음** (3-2 확인에서 확인). 반복되는 항목은 반복 일정으로 등록하도록 안내.
> - (3-3) 편집: `Core/Editing` — `RepeatRule`(RRULE 읽기·쓰기, 복잡한 규칙은 원문 유지), `CalendarEditor`(범위별 저장·삭제, "이후 모두" 실패 시 되돌림), `EventJson`. 창: `EventEditorWindow`, `TaskEditorWindow`, `ScopeDialog`. 막대 클릭 = 편집, 빈 곳 클릭 = 그날 목록.

### 7.1 인증
- 스코프: `calendar.events`, `calendar.calendarlist.readonly`, `tasks`
- 데스크톱 OAuth 클라이언트 + 루프백 리디렉트. PKCE는 Google.Apis.Auth 지원 여부를 PoC에서 확인, 지원하지 않으면 직접 구현
- 토큰: `DpapiDataStore` → `%AppData%\DesktopCalendarWidget\token.dat` (DPAPI CurrentUser)
- client_secret.json: 설정 화면에서 파일 선택 → DPAPI로 암호화해 복사
- `invalid_grant` 시 ④ 아이콘에 빨간 점 + 재로그인 안내

### 7.2 동기화 범위

"3개월"은 오늘이 아니라 **보고 있는 달 기준**. 받지 않은 달의 일정도 구글에는 그대로 있으며, 볼 때 받아옴.

| 경우 | 동작 |
|---|---|
| 주기 동기화 (기본 5분) | 보고 있는 달 ±1개월 + 오늘이 있는 달 ±1개월 (겹치면 합침, 최대 6개월) |
| 다른 달로 이동 | 캐시가 있으면 먼저 표시 → 해당 달 ±1개월 즉시 조회 → 갱신 |
| 기간 불러오기 (② 아이콘) | 시작 월~끝 월(최대 36개월) 지정 → 진행률 표시, 취소 가능 |
| 할 일 패널 | 할 일은 기간과 관계없이 **선택한 목록 전체**를 주기 동기화 때 함께 조회 (할 일은 양이 적고 마감일 없는 항목도 있으므로) |
| 캐시 보관 | 받은 달은 계속 보관, 해당 달을 다시 볼 때 갱신 |

- 일정 조회: `events.list(calendarId, timeMin, timeMax, singleEvents=true, orderBy=startTime, maxResults=2500)` + 페이지 처리
- 할 일 조회: `tasks.list(showCompleted=true, showHidden=true, maxResults=100)` + 페이지 처리, 완료 항목은 최근 30일만 유지
- 할당량: 캘린더 5개 기준 시간당 약 120건 → 기본 할당량 대비 매우 적음
- 오류: 429/5xx는 지수 백오프(1s→2s→4s, 최대 3회) 후 실패 시 트레이 알림 + ③ 아이콘 빨간 점. 401은 토큰 갱신 후 1회 재시도
- 오프라인: `NetworkChange.NetworkAvailabilityChanged` 감지 → `오프라인` 표시, 편집 차단, 연결되면 즉시 동기화

### 7.3 캐시
- 일정: `%AppData%\DesktopCalendarWidget\cache\events\2026-09.dat` (월 단위)
- 할 일: `cache\tasks.dat`
- DPAPI 암호화 JSON. 조회 시각과 캘린더별 성공 여부 포함

### 7.4 편집
- 일정 창 필드: 제목, 캘린더, 종일, 시작·종료, 알림(최대 5개), 반복(없음/매일/매주/매월/매년 + 종료: 없음/날짜/횟수), 장소, 메모
- 반복 일정 수정·삭제:
  - 이 일정만 → 해당 회차만
  - 전체 → 반복 원본(`recurringEventId`)
  - 이후 모두 → ① 원본 RRULE에 `UNTIL=이전 회차` 설정 ② 새 반복 일정 생성. ②가 실패하면 ① 되돌림
- 할 일 창 필드: 제목, 목록, 마감일(날짜만 — API 제약), 메모. 완료 전환은 칸·패널에서 바로
- 저장 후 해당 달(또는 할 일)만 다시 조회
- Enter = 저장, Esc = 취소

---

## 8. 설정 (settings.json)

```jsonc
{
  "appearance": {
    "weekdayBackground": "#2A7FA8", "weekendBackground": "#A0603A",
    "backgroundOpacity": 0.55,               // 배경만. 글자는 항상 불투명
    "textColor": "#FFFFFF", "holidayTextColor": "#FFC24A",
    "todayBorderColor": "#FFFFC0", "monthBoundaryColor": "#FFFFFF",
    "taskBarColor": "#E0E0E0",
    "fontFamily": "Malgun Gothic", "baseFontSize": 12,
    "firstDayOfWeek": "Sunday",
    "showLunar": true, "showWeekNumbers": true, "weekNumberRule": "Iso8601"
  },
  "behavior": {
    "modifier": ["Ctrl", "Alt"], "pinToDesktop": true, "pinStrategy": "Auto",
    "syncIntervalMinutes": 5, "showTasksOnCalendar": true
  },
  "taskPanel": {
    "isOpen": false, "width": 240, "selectedListId": "all",
    "collapsedGroups": ["Completed"]
  },
  "account": {
    "visibleCalendarIds": [], "calendarColors": {}, "defaultCalendarId": "primary",
    "visibleTaskListIds": [], "defaultTaskListId": "@default",
    "holidayCalendarId": "ko.south_korea#holiday@group.v.calendar.google.com"
  },
  "system": { "autoStart": true },
  "placement": { "monitorDeviceName": "", "rect": [0, 0, 900, 520], "dpi": 96 }
}
```
- 설정 창은 즉시 미리보기, "취소" 시 원래 값으로 복원
- 수정키 충돌 경고: Ctrl+Shift(아이콘 범위 선택), Win 단독(시작 메뉴), Alt 단독(앱 메뉴 활성화)

---

## 9. 시작·종료 흐름

```
시작 → Mutex 확인(이미 실행 중이면 기존 인스턴스에 "보이기" 신호 후 종료)
     → 설정 로드 → 위치 복원 → 캐시로 즉시 그리기 → 바탕화면 고정
     → 트레이 등록 → 네트워크 있으면 동기화 / 없으면 "오프라인" 표시 후 대기
종료 → 타이머·WinEvent 훅 해제 → 위치·패널 상태 저장 → 트레이 제거
```

---

## 10. 비기능 목표 확인 방법

| 목표 | 방법 |
|---|---|
| 유휴 CPU < 1% | 40ms 폴링 1개 + 5분 동기화만 동작. PoC에서 작업 관리자로 측정 |
| 메모리 ≤ 100MB | 자체 포함 WPF 기본 약 60~80MB → PoC에서 측정, 초과 시 트리밍 검토 |
| 로그 | Serilog 일 단위, 7일 보관. 일정·할 일 제목과 토큰 기록 금지 (ID와 건수만) |

---

## 11. 다음 단계: PoC (산출물 2)

`DesktopCalendarWidget.PoC` — 달력 없이 반투명 사각형 하나로 다음만 검증:

1. 클릭 통과 (반투명 영역 포함 전체가 바탕화면 아이콘으로 전달)
2. Ctrl+왼쪽 Alt를 누르는 동안만 조작 모드 (테두리 표시, 이동·리사이즈)
3. 바탕화면 고정 전략 A / B를 트레이 메뉴에서 전환
4. Win+D·Win+M·Explorer 재시작 후 유지
5. 듀얼 모니터 위치 저장·복원, DPI가 다른 모니터로 이동
6. 상태 표시 창: 현재 상태, 전략, Windows 빌드 번호, CPU·메모리 → 결과 표를 채워 보내 주시면 전략 확정

> **3-4 구현 메모**
> - 설정 창(`SettingsWindow`) 탭: 모양 / 동작 / 캘린더 / 정보. 값을 바꾸면 설정 객체에 바로 넣고 위젯에 반영, [취소]·닫기는 열 때 값으로 복원(`SettingsTools.CopyInto` — 같은 객체에 값만 되돌려 동기화 엔진이 든 참조도 유지).
> - 표시할 캘린더·할 일 목록은 계정 창 담당. 설정 창의 [캘린더] 탭은 새로 만들 때 기본값과 위젯 전용 캘린더 색만.
> - 자동 실행: `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`의 `DesktopCalendarWidget` 값. 시작할 때마다 설정에 맞춰 등록·해제·경로 갱신. 임시 폴더(압축 안에서 바로 실행)면 등록 안 함. 작업 관리자에서 끈 경우(`StartupApproved\Run`)는 안내만. 로그에 경로를 남기지 않음.
> - 바탕화면 고정을 끄면 `DesktopPinner.Unpin()`: 소유자 해제 + WinEvent 훅 해제.
> - 설계의 `showWeekNumbers`·`pinStrategy`는 구현하지 않음 (주 번호 표시 없음, 고정 전략은 PoC로 B 확정).
