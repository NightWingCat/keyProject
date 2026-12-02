# 🦖 DinoPet — 바탕화면 도트 공룡 동반자 (macOS)

맥 바탕화면에 사는 작은 도트 공룡입니다. 처음 실행하면 **알**로 등장하고, 톡톡 두드리면(또는 잠시 기다리면) 금이 가다가 **공룡이 깨어나요.**
공룡을 클릭하면 대화창이 열리고, Claude Code를 두뇌로 써서 **터미널 작업이나 앱(GUI) 제어**를 도와줍니다.

## 기능

- 🥚 알 → 금 → 부화 연출 → 아기 공룡 (외부 이미지 없이 코드로 그린 픽셀 아트)
- 화면 아래(Dock 위)를 걸어 다니고, 깜빡이고, 오래 두면 잠들어요(Zzz)
- 드래그해서 옮기면 떨어지면서 통통 튀어요
- 클릭하면 대화창: Claude Code와 연결된 대화 (`claude -p` stream-json)
  - 터미널 명령(Bash), AppleScript로 앱 열기/조작, 화면 캡처 후 이해하기
  - **읽기 전용이 아닌 모든 실행은 허용 / 거부 카드로 먼저 물어봐요** ("이 대화에서 항상 허용"도 가능)
  - 생각 중이면 `...`, 허락이 필요하면 `!`, 끝나면 ♥ 표시
- 메뉴 막대 🦖 아이콘 / 공룡 우클릭: 대화하기, 여기로 와!, 재우기, 크기(작게·보통·크게), 소리, 이름 바꾸기, 알부터 다시 시작, 종료

## 설치 & 실행

필요한 것: macOS 13 이상, Xcode 또는 Command Line Tools(`xcode-select --install`), 그리고 대화 기능에는 [Claude Code](https://claude.com/claude-code) CLI(`claude`)에 로그인한 상태여야 해요.

```bash
git clone https://github.com/NightWingCat/keyProject.git
cd keyProject
./build.sh                       # build/DinoPet.app 생성 (Apple Silicon + Intel 유니버설)
open build/DinoPet.app           # 실행
cp -R build/DinoPet.app /Applications/   # (선택) 응용 프로그램 폴더에 설치
```

로그인할 때 자동으로 켜지게 하려면: 시스템 설정 → 일반 → 로그인 항목 → `+` → DinoPet.app.

## 권한 안내

- **앱 제어(AppleScript)**: 처음 다른 앱을 조작할 때 macOS가 허용 여부를 물어봐요.
- **클릭·키 입력 같은 GUI 조작**: 시스템 설정 → 개인정보 보호 및 보안 → 손쉬운 사용에서 DinoPet 허용
- **화면 보기(스크린샷)**: 같은 곳의 화면 및 시스템 오디오 녹음에서 DinoPet 허용

## 구조

| 파일 | 내용 |
|---|---|
| `Sources/Sprites.swift` | 팔레트, 공룡/알 픽셀 아트, 렌더러, 앱 아이콘 생성 |
| `Sources/Pet.swift` | 투명 창, 공룡 상태 머신(알·부화·걷기·잠·드래그·점프), 말풍선 |
| `Sources/ChatPanel.swift` | 대화창 UI와 허용/거부 카드 |
| `Sources/Brain.swift` | Claude Code CLI 연결 (stream-json, 권한 요청 처리) |
| `Sources/Store.swift` | 상태 저장 (`~/Library/Application Support/DinoPet/state.json`) |
| `Sources/main.swift` | 앱 진입점, 메뉴, 이벤트 연결 |
| `build.sh` | 컴파일 + 아이콘 + `.app` 번들 생성 |

개발용 플래그: `DinoPet --export-sprites <폴더>` (스프라이트 시트 PNG), `DinoPet --brain-test "메시지"` (UI 없이 Claude 연결 테스트).

> 이전의 키캡 게임(드래곤 키캡 어드벤처)은 `keycap-adventure-v1` 태그에 보관되어 있어요.
