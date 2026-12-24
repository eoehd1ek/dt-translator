# Deadly Trick Translator - Architecture & Agent Specification

## 1. Project Overview
스팀 게임 '데들리 트릭(DeadlyTrick)' 다국어 로비 플레이를 위한 무설정 실시간 양방향 채팅 번역기.
- 모노레포 구조:
  - `/server`: Spring Boot 4.x, Java 25, Kotlin, Spring AI (OpenAI) 2.1.x, Caffeine Cache
  - `/client`: C# WPF (.NET 10, Windows)
  - `/infra`: Docker Compose, Nginx
  - `/.github/workflows`: 서버/클라이언트 분리 배포 자동화

## 2. Shared Text Normalization Rule (Client & Server 공통)
OCR 반투명 배경 노이즈 방어 및 캐시 히트율 향상을 위해 클라이언트와 서버 모두 동일한 정규화 함수로 캐시 Key를 생성한다.
1. 문자열 앞뒤 공백 제거(`Trim`), 유니코드 `NFKC` 정규화(전각 `？`, `！`, `～`, `／` 등을 반각 `?`, `!`, `~`, `/`로 통일), 그리고 캐시 Key용 소문자화(`lowercase(Locale.ROOT)` / `ToLowerInvariant()`) 수행(LLM 전달 시에는 대소문자 원문 유지).
2. 모든 언어의 문자(한글/한자/히라가나/가타카나/영문), 숫자(`0-9`), 그리고 의미 구분용 특수문자 4종(`?`, `!`, `~`, `/`)만 유지.
3. 공백, 마침표(`.`), 쉼표(`,`, `、`), 콜론(`:`), 따옴표, 괄호 등 그 외 모든 문자는 제거.
   - 예: `" 09:41 露娜是黑... "` -> `"0941露娜是黑"`, `"露娜是黑？"` -> `"露娜是黑?"`

## 3. Server Spec (`/server`)
- **Tech:** Java 25 (`spring.threads.virtual.enabled=true`), Kotlin, Spring MVC, Spring AI OpenAI, Caffeine Cache.
- **System Prompt Builder (`classpath:glossary.yml`):**
  - 별도 Admin 리로드 API나 외부 파일 마운트 없이, 서버 기동 시 `src/main/resources/glossary.yml`의 4개 섹션(`prompt_rules`, `characters`, `locations`, `terms`)을 파싱한다.
  - `target` 언어(`ko`, `zh-CN`->`zh_cn`, `zh-TW`->`zh_tw`, `ja`, `en`)별로 `prompt_rules.base` + 해당 `target_*` 규칙 + 전체 용어/캐릭터/장소 사전을 결합한 정적 System Prompt 문자열을 미리 생성해 메모리에 보관한다(OpenAI Prompt Caching 활용).
- **In-Memory Partial Batch Cache (Caffeine):**
  - 캐시 Key: `(targetLanguage, normalizedText)`, 최대 10,000개, `expireAfterAccess` 24시간.
  - 배치 요청 수신 시 각 메시지를 개별 조회하여 캐시 히트 항목은 즉시 매핑하고, **캐시 미스 항목만 추려 LLM에 배치 전송**한다.
  - **정상 검증 통과 시에만** 신규 번역 결과를 캐시에 저장하고 원래 `id` 순서대로 병합해 반환한다(전부 캐시 히트 시 LLM 호출 생략).
- **Endpoint & Error Handling:** `POST /api/v1/translate` (`X-App-Token` 헤더 검증, 불일치 시 `401 Unauthorized`)
  - Request:
    `{ "mode": "OCR" | "INPUT", "source": "zh-CN" | "zh-TW" | "ja" | "ko" | "en" | "auto", "target": "ko" | "zh-CN" | "zh-TW" | "ja" | "en", "messages": [{ "id": 1, "text": "..." }] }`
  - Response (`200 OK`):
    `{ "translations": [{ "id": 1, "text": "..." }] }`
  - LLM 파싱 및 **`502 Bad Gateway` 규칙:**
    - Structured Outputs(`BeanOutputConverter`) 없이 User Prompt에 미스된 메시지 JSON 배열만 전달하고 응답 문자열(코드블록 펜스 제거 방어 포함)을 Jackson `ObjectMapper`로 파싱한다.
    - OpenAI API 호출 실패(타임아웃/5xx 등), JSON 파싱 실패(`JsonProcessingException`), 또는 요청한 미스 항목의 `id`가 응답에서 누락되거나 `text`가 비어 있는 경우 **이번 LLM 응답을 캐시에 저장하지 않고 즉시 `502 Bad Gateway`를 반환**한다.
  - OpenAI 옵션: 모델명은 환경변수 `OPENAI_MODEL`로 받고 `max_completion_tokens: 700`으로 제한.
- **Protection & Rate Limits:**
  - DTO Validation (`400 Bad Request`): `messages` 1~20개, 개별 `text` 최대 200자, 전체 `text` 합산 최대 1,000자.
  - Rate Limit (`429 Too Many Requests`):
    - IP당 분당 최대 **30회** (`X-Forwarded-For` 고려, 추적 IP 캐시 최대 **50,000개**)
    - 서버 전역 일일 최대 **30,000회** (KST 자정 기준 초기화)

## 4. Client Spec (`/client`)
- **Zero-Config UX:** 별도 영역 지정 UI 없이 프로그램과 게임만 켜면 즉시 번역 오버레이가 동작해야 한다.
- **필수 설정:** `app.manifest`에 `PerMonitorV2` DPI 인식 활성화. 전역 단축키는 백신 오탐 방지를 위해 Win32 `RegisterHotKey`만 사용(`SetWindowsHookEx` 금지).
- **State Machine & Polling Intervals:**
  - `WaitingForGame`: **3초 주기**로 `DeadlyTrick` 프로세스/창 감지. 오버레이 숨김 및 OCR 대기.
  - `GameRunning`: **0.8초 주기**로 `GetClientRect` + `ClientToScreen` 게임 렌더링 영역 추적(중앙 16:9 뷰포트 기준 채팅창 `NormalizedRect` 캡처: 기본 왼쪽 30%, 세로 전체; 가로 550px 리사이징), 로컬 OCR(`RapidOcrNet`) 실행 및 캐시 히트 오버레이 즉시 갱신.
- **OCR Cache (2,000개), API Throttling & `502` Retry:**
  - 섹션 2의 정규화 규칙을 Key(`(targetLanguage, normalizedText)`)로 사용하는 로컬 LRU 캐시(**최대 2,000개**) 운영.
  - **OCR API 스로틀링 및 직렬화:** 로컬 OCR은 0.8초마다 돌되, 서버 OCR 번역 호출은 단일 in-flight 잠금(`SemaphoreSlim(1, 1)`)으로 중복 동시 전송을 막고 요청 간 **최소 2.2초 간격**을 유지한다(마지막 호출 후 2.2초가 지났으면 즉시 전송, 미경과 시 대기 후 현재 화면의 미스 블록을 한 번의 배치로 묶어 전송).
  - **`502` 재시도 및 미캐싱 규칙:**
    - `502 Bad Gateway`(및 네트워크 타임아웃/`503`/`504`) 수신 시 로컬 캐시에 저장하지 않고, **1.2초 대기 후 최대 2회 자동 재시도**한다(`400`, `401`, `429`는 재시도하지 않음).
    - 최종 실패 시에도 번역 캐시에 저장하지 않는다. 단, `OCR` 모드에서는 화면에 남아 있는 동일 실패 블록의 무한 재요청을 막기 위해 별도 임시 실패 목록에 기록해 **15초 동안만 재요청을 보류**하며, `INPUT` 모드에서는 클립보드를 덮어쓰지 않고 입력창 원문을 유지한 채 짧은 실패 상태를 표시한다.
- **Modules (`Core/`, `Capture/`, `Ocr/`, `Translation/`, `UI/` 분리):**
  - `TrayIconManager`: 시스템 트레이 아이콘, 실행 알림, 우클릭 메뉴(중국방 `CN↔KO` / 일본방 `JP↔KO` 전환, 일시정지, 종료).
  - `OverlayWindow`: 투명 + Topmost + 클릭 통과(`WS_EX_TRANSPARENT`) 번역 출력 창.
  - `InputPopupWindow`: 게임이 전면에 있을 때 `Insert`, `Home`, `Page Up` 중 하나로 열리는 한 줄 역번역 입력창. 한국어 입력 후 Enter 시 현재 방 타겟 언어로 번역 요청 → 성공 시 클립보드 자동 복사 후 닫힘(`Esc` 취소).
  - 설정 분리: 빌드 시 주입되는 기본값(`ServerUrl`, `AppToken`, 기본 ROI 비율)은 `appsettings.json`, 사용자 개인 설정(방 모드, 폰트 크기 등)은 `%LocalAppData%\DeadlyTrickTranslator\config.json`에 저장.

## 5. Infra & CI/CD (`/infra`, `/.github/workflows`)
- `infra/nginx.conf`: 리버스 프록시 및 `client_max_body_size 16k;` (`413 Payload Too Large`), `X-Forwarded-For` 헤더 전달.
- `infra/docker-compose.yml`: `.env`(`OPENAI_API_KEY`, `OPENAI_MODEL`, `APP_TOKEN`) 런타임 주입.
- `deploy-server.yml`: `server-v*` 태그 푸시 시, 태그 커밋이 `main` 이력에 포함된 경우에만 Docker 이미지 빌드 및 OCI 서버 배포.
- `release-client.yml`: `client-v*` 태그 푸시 시, 태그 커밋이 `main` 이력에 포함된 경우에만 `appsettings.json`에 `SERVER_URL`, `APP_TOKEN` 주입 → `dotnet publish` → Windows ZIP 압축 후 해당 태그의 GitHub Release에 업로드.
