# 🦖 DinoPet — 바탕화면 도트 공룡 동반자 (macOS)

맥 바탕화면에 사는 작은 도트 공룡입니다. 처음 실행하면 **알**로 등장하고, 톡톡 두드리면(또는 잠시 기다리면) 금이 가다가 **공룡이 깨어나요.**
공룡을 클릭하면 대화창이 열리고, Claude Code를 두뇌로 써서 **터미널 작업이나 앱(GUI) 제어**를 도와줍니다.

## 아이를 위한 동반자 설계

DinoPet의 목표는 아이가 AI를 **무섭지 않은 파트너·친구**로 느끼게 하는 것이에요.

- **어린이 모드(기본)**: 대화만 해요(컴퓨터 조작 도구는 꺼져 있음). 쉬운 말, 짧은 문장, 칭찬과 격려.
  - AI라는 걸 숨기지 않아요 ("나는 컴퓨터 속에 사는 AI 공룡 친구야")
  - 주소·전화번호·학교 같은 개인정보는 "소중한 비밀"로 지키도록 막아요
  - 다쳤거나 괴롭힘을 당했다고 하면 공감하고 믿을 수 있는 어른에게 말하라고 알려 줘요
  - 숙제는 답 대신 힌트로, 밤 9시 이후엔 자라고 권해요 (자동 알림은 밤에 소리 내지 않아요)
- **🖥️ 컴퓨터 조작**(기본 꺼짐): 메뉴 → 컴퓨터 조작 켜기 (간단한 곱셈 보호자 확인). 터미널·앱 제어가 가능해지고, 실행 전마다 허용 카드가 떠요. 켠 상태는 다음 실행에도 유지돼요.
- **함께 자라기**: 대화·밥·쓰다듬기로 우정 점수가 쌓이면 아기 → 꼬마(목도리) → 씩씩한(날개) → 대장(왕관) 공룡으로 자라요.
- **처음 만남**: 부화 후 아이 이름을 물어보고 기억해요. 시간대별로 인사해요.
- **말로 하기**: 🎤 버튼(macOS 받아쓰기)과 목소리로 읽어 주기(유나·플로·샌디·셸리).
- **놀이 버튼**: 📖 이야기 · ❓ 퀴즈 · 🔤 끝말잇기 · 🍎 밥 주기

## 기능

- 🥚 알 → 금 → 부화 연출 → 아기 공룡 (외부 이미지 없이 코드로 그린 픽셀 아트)
- 화면 아래(Dock 위)를 걸어 다니고, 깜빡이고, 오래 두면 잠들어요(Zzz)
- **이동 규칙**(메뉴 → 이동 규칙): 바닥(기본 — Dock 위와 창 위를 걸어요) · 전체(바탕화면 어디든 2D로 걷고, 내려놓은 자리에 머물러요)
- **바탕화면 탐험**: 열린 창 위로 폴짝 뛰어올라 걸어 다니고, 창을 옮기면 같이 타고 가요. 창이 닫히면 떨어져요. (메뉴 → "창 위로 놀러 가기"로 끄고 켜기)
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
| `Sources/Companion.swift` | 우정·성장 단계, 인사, 이름 인식, 목소리(say) |
| `Sources/Store.swift` | 상태 저장 (`~/Library/Application Support/DinoPet/state.json`) |
| `Sources/main.swift` | 앱 진입점, 메뉴, 이벤트 연결 |
| `build.sh` | 컴파일 + 아이콘 + `.app` 번들 생성 |

개발용:
- `DinoPet --selftest` — 이름 인식·성장 단계·저장 호환 테스트
- `DinoPet --export-sprites <폴더>` — 스프라이트 시트 PNG
- `DinoPet --brain-test "메시지"` — UI 없이 Claude 연결 테스트
- `DINOPET_STATE_DIR=<임시폴더> DINOPET_DEMO="chat;say:나는 민수야;wait:3;feed;snap:/tmp/x;quit" DinoPet` — 마우스 없이 UI 시나리오 실행 + 창 스냅샷 (실제 공룡 상태는 건드리지 않음)

> 이전의 키캡 게임(드래곤 키캡 어드벤처)은 `keycap-adventure-v1` 태그에 보관되어 있어요.
