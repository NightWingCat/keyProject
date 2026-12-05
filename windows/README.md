# 🦖 DinoPet for Windows

맥 버전 DinoPet(`../Sources`)을 Windows로 옮긴 버전이에요 (C# WinForms, .NET 8 이상).

## 바로 실행

`windows/dist/DinoPet.exe` 를 더블클릭하세요.

- **.NET 데스크톱 런타임 8 이상**이 필요해요 (8, 9, 10, 11 아무거나 — 더 새 버전으로 자동으로 맞춰 실행돼요). 없으면 실행할 때 Windows가 설치 링크를 띄워 줘요.
- 대화 기능에는 **Claude Code**가 필요해요. PowerShell에서 `irm https://claude.ai/install.ps1 | iex` 로 설치하고 `claude` 를 한 번 실행해 로그인하세요.
- 작업 표시줄 오른쪽 아래 트레이에 🦖 아이콘이 생겨요. 메뉴는 트레이 아이콘이나 공룡을 **오른쪽 클릭**.
- 상태 저장 위치: `%APPDATA%\DinoPet\state.json`

## 들어 있는 기능 (1차)

- 🥚 알 → 톡톡 두드리면 부화 → 아기 공룡 (맥과 같은 도트 그림)
- 작업 표시줄 위를 걸어 다니고, 깜빡이고, 2분 동안 아무것도 안 하면 잠들어요
- **🎨 외형 바꾸기**(오른쪽 클릭): 원하는 모습을 글로 쓰거나 그림(파일 고르기·Ctrl+V 붙여넣기·대화창에 끌어다 놓기)을 주면 연결된 AI(Claude)가 24×24 도트 캐릭터로 그려 줘요. 미리 보고 [적용]/[다시 그려 줘]/[취소]. "🦖 공룡으로 되돌리기", "성장 장식 보이기"
- **이동 규칙**(오른쪽 클릭 → 이동 규칙): 바닥(작업 표시줄 위, 기본) · 전체(바탕화면 어디든 2D로 걷기, 내려놓은 자리에 머물러요)
- 드래그해서 옮기기, 마우스로 문질러 쓰다듬기, 🍎 밥 주기
- 우정 점수로 성장: 아기 → 꼬마(목도리) → 씩씩한(날개) → 대장(왕관)
- 공룡 클릭 → 대화창 (Claude Code `claude -p` stream-json)
  - **어린이 모드(기본)**: 대화만 (도구 꺼짐), 쉬운 말·개인정보 보호·밤 9시 이후 잠 권유
  - **🖥️ 컴퓨터 조작**(메뉴, 기본 꺼짐): 보호자 곱셈 확인 후 켜짐. 명령 실행·앱 열기 가능, 실행 전마다 허용/거부 카드. 켠 상태는 다음 실행에도 유지돼요
  - 📖 이야기 · ❓ 퀴즈 · 🔤 끝말잇기 · 🍎 밥 주기 버튼
  - 🎤 버튼 = Windows 음성 입력(Win+H)
- 목소리로 읽어 주기 (Windows에 설치된 한국어 음성, 메뉴 → 목소리에서 선택)
- 크기(작게·보통·크게), 효과음, 이름 바꾸기, 알부터 다시 시작

아직 없는 것: 맥 버전의 "열린 창 위로 올라가 놀기".

## 직접 빌드

```powershell
cd windows
dotnet publish -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o dist
dist\DinoPet.exe --selftest   # 이름 인식·성장 단계 테스트 (결과: dist\selftest.txt)
```

맥에서도 빌드할 수 있어요 (`EnableWindowsTargeting`). 아이콘은 `python3 make_icon.py DinoPet.ico` 로 다시 만들 수 있어요.
