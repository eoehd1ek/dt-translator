# Deadly Trick Translator

[![Latest Release](https://img.shields.io/github/v/release/eoehd1ek/dt-translator?label=download)](https://github.com/eoehd1ek/dt-translator/releases/latest)

스팀 게임 [데들리 트릭(DeadlyTrick)](https://store.steampowered.com/app/3088400)의 다국어 채팅 플레이를 위한 실시간 양방향 채팅 번역기입니다.

> [NOTE]
> 본 프로그램은 데들리 트릭 개발사와 무관한 비공식 팬 제작 도구입니다. 게임 파일·메모리·패킷 변조나 자동 입력(매크로) 없이 화면 캡처(OCR)와 투명 오버레이로만 동작하며, 사용에 따른 책임은 사용자에게 있습니다.

1. 게임 채팅창을 로컬 OCR로 읽어 한국어 투명 오버레이로 실시간 번역합니다. 게임 중 `F2` 단축키로 실시간 번역을 켜거나 끌 수 있습니다.
2. 게임 중 단축키(Insert / Home / Page Up)를 눌러 채팅을 위한 번역 후 클립보드로 복사합니다. 예를 들어 Insert를 누르고 한국어로 입력하면, 중국어나 일본어로 번역된 내용이 클립보드에 저장됩니다.

---

## 설치

[Releases 페이지](https://github.com/eoehd1ek/dt-translator/releases)에서 최신 zip 파일을 내려받아 압축을 해제한 뒤 `DeadlyTrickTranslator.exe`를 실행합니다.

### 최초 실행 시 Windows SmartScreen 안내

코드 서명 인증서가 없는 개인 오픈소스 배포 파일이라 첫 실행 시 Windows의 평판 기반 보호(SmartScreen)가 작동할 수 있습니다.  
경고 창에서 `추가 정보`를 누르면 `실행` 버튼이 나타나며, 첫 실행 이후에는 다시 등장하지 않습니다.

| 1. `추가 정보` 클릭 | 2. `실행` 클릭 |
| :---: | :---: |
| <img src="image/ms-defender1.png" alt="Windows SmartScreen 추가 정보" width="500" /> | <img src="image/ms-defender2.png" alt="Windows SmartScreen 실행 버튼" width="500" /> |

---

## 사용 방법

### 1. 트레이 메뉴

윈도우 트레이 아이콘을 우클릭하여 번역 대상을 변경하거나 번역을 비활성화·종료할 수 있습니다.

<img src="image/tray-preview.png" alt="트레이 메뉴" width="420" />

### 2. 실시간 채팅 번역

기본적으로 번역이 활성화 상태입니다.

> ## [!CAUTION]
>
> ## 🚨 사용할 필요가 없다면 <kbd>F2</kbd> 단축키를 눌러 번역을 비활성화/활성화해 주세요

![실시간 채팅 번역](image/overlay-preview.png)

### 3. 채팅 입력 번역

`Insert`, `Home`, `Page Up` 키를 누르면 번역 창이 나타납니다.  
채팅에 칠 내용을 입력하고 `Enter`를 누르면 번역된 내용이 클립보드에 복사됩니다.  
`Esc`를 눌러 창을 닫을 수 있습니다.

![채팅 입력 번역](image/usage-preview.png)

> ## [!WARNING]
>
> ## AI 번역 API 비용은 개발자가 개인 사비로 감당합니다
>
> ## 어느 날 요금 폭탄을 맞아 번역기가 멈추지 않도록 악용은 자제해 주세요... <img src="https://cdn.discordapp.com/emojis/1295304147456753719.png" alt="덜덜떠는 설" width="96" align="absmiddle" />

---

## 인프라 및 저장소 가이드

### 1. 전체 런타임 인프라 구조

```mermaid
flowchart TD
    Client["WPF Client<br/>OCR / 캐시"]
    CF["Cloudflare<br/>HTTPS 프록시"]

    subgraph OCI["OCI ARM64"]
        Nginx["Nginx<br/>443 / 16KB 제한"]
        Spring["Spring<br/>번역 API / 캐시"]
        Nginx -->|"8080"| Spring
    end

    OpenAI["OpenAI API"]

    Client -->|"HTTPS"| CF
    CF -->|"443"| Nginx
    Spring -->|"캐시 미스"| OpenAI
```

---

### 2. CI/CD 배포 흐름

#### 서버 배포 (`deploy-server.yml`)

```mermaid
flowchart TD
    S1["main(server / infra)<br/>server-v* 태그"]
    S2["GitHub Runner<br/>테스트 / ARM64 빌드"]
    S3["GHCR<br/>이미지 푸시"]
    S4["OCI Runner<br/>이미지 pull / 배포"]
    S5["Nginx 리로드"]

    S1 --> S2 --> S3 --> S4 --> S5
```

#### 클라이언트 릴리즈 (`release-client.yml`)

```mermaid
flowchart TD
    C1["client-v* 태그<br/>수동 실행"]
    C2["Windows Runner<br/>시크릿 주입"]
    C3["dotnet publish<br/>win-x64 / zip"]
    C4["GitHub Releases<br/>자동 업로드"]

    C1 --> C2 --> C3 --> C4
```

---

### 3. GitHub Secrets & Variables 설정

`Settings → Secrets and variables → Actions`에 아래 항목을 등록합니다.

#### Repository Secrets (필수 2개)

| 이름 | 용도 | 예시 / 형식 |
| --- | --- | --- |
| `SERVER_URL` | 클라이언트 릴리즈 시 `appsettings.json`에 주입할 서버 주소 | `https://dt.eoehd1ek.com` (`https://` 필수) |
| `APP_TOKEN` | 클라이언트-서버 간 `X-App-Token` 인증 토큰 | 공백 없는 긴 난수 문자열 (OCI `.env`와 동일) |

#### Repository Variables (선택)

| 이름 | 기본값 | 설명 |
| --- | --- | --- |
| `OCI_DEPLOY_PATH` | `dt-translator` | OCI 홈 디렉터리 기준 배포 루트 경로 (`$HOME/<OCI_DEPLOY_PATH>/infra`) |

---

### 4. OCI Self-hosted Runner 초기 설정 (최초 1회)

OCI Ubuntu ARM64 인스턴스에 Docker 및 Docker Compose v2가 설치된 상태에서 아래 순서로 준비합니다.

#### ① 배포 디렉터리 구조

워크플로우가 `docker-compose.yml`과 `nginx.conf`를 자동으로 동기화하며, 아래 **3개 비밀/인증 파일**은 OCI 서버에 직접 1회 배치해야 합니다.

```text
~/dt-translator/infra/
├── .env                  # (수동 생성, chmod 600) 런타임 시크릿
├── certs/
│   ├── origin.pem        # (수동 생성) Cloudflare Origin Certificate
│   └── origin.key        # (수동 생성, chmod 600) Cloudflare Origin Private Key
├── docker-compose.yml    # (자동 동기화)
└── nginx.conf            # (자동 동기화)
```

#### ② `~/dt-translator/infra/.env` 작성 항목

템플릿은 [`infra/.env.example`](infra/.env.example)을 참고하세요.

| 키 | 필수 여부 | 설명 |
| --- | --- | --- |
| `OPENAI_API_KEY` | 필수 | OpenAI API 키 (서버 전용, 외부 미노출) |
| `OPENAI_MODEL` | 필수 | 사용할 OpenAI 모델명 |
| `APP_TOKEN` | 필수 | GitHub Secret `APP_TOKEN`과 동일한 인증 토큰 |
| `SERVER_IMAGE` | 자동 기록 | 배포 시 워크플로우가 현재 배포된 GHCR 이미지 태그를 자동 갱신 |
| `JAVA_TOOL_OPTIONS` | 선택 | 미지정 시 기본값 `-XX:MaxRAMPercentage=75.0` |

```bash
mkdir -p ~/dt-translator/infra/certs
cat <<'EOF' > ~/dt-translator/infra/.env
OPENAI_API_KEY=sk-...
OPENAI_MODEL=your-openai-model
APP_TOKEN=same-token-as-github-secret
EOF
chmod 600 ~/dt-translator/infra/.env
```

#### ③ Cloudflare Origin Certificate 배치

1. Cloudflare 대시보드 → `SSL/TLS → Origin Server → Create Certificate`에서 인증서와 개인키를 발급합니다.
2. OCI 서버의 아래 경로에 저장하고 개인키 권한을 제한합니다.
   - 인증서: `~/dt-translator/infra/certs/origin.pem`
   - 개인키: `~/dt-translator/infra/certs/origin.key` (`chmod 600 ~/dt-translator/infra/certs/origin.key`)
3. Cloudflare `SSL/TLS → Overview`에서 암호화 모드를 **Full (strict)**로 설정합니다.

#### ④ Docker 권한 및 Self-hosted Runner 서비스 등록

1. 러너 실행 계정에 `docker` 그룹 권한을 부여합니다.

   ```bash
   sudo usermod -aG docker "$USER"
   ```

2. GitHub 리포지토리 `Settings → Actions → Runners → New self-hosted runner`에서 **Linux / ARM64** 선택 후 안내 명령으로 `~/actions-runner`에 설치·구성합니다(기본 라벨 `self-hosted`, `Linux`, `ARM64` 유지).
3. `systemd` 서비스로 등록하고 시작합니다.

   ```bash
   cd ~/actions-runner
   sudo ./svc.sh install "$USER"
   sudo ./svc.sh start
   ```

---

### 5. 기술 스택 및 주요 특징

| 영역 | 스택 |
| --- | --- |
| Client (`/client`) | C# WPF (.NET 10, Windows `win-x64` self-contained), RapidOcrNet (PP-OCRv6 ONNX) |
| Server (`/server`) | Kotlin, Java 25 (Virtual Threads), Spring Boot 4.x, Spring AI (OpenAI), Caffeine Cache |
| Infra (`/infra`) | Docker Compose, Nginx (`nginx:latest`), Cloudflare Proxy + Origin Certificate |
| CI/CD (`/.github/workflows`) | GitHub Actions, GHCR, OCI ARM64 Self-hosted Runner |

- 무설정 실행: 별도 채팅 영역 지정 없이 게임과 프로그램만 실행하면 16:9 뷰포트 기준으로 채팅창을 자동 추적합니다.
- 클릭 통과 투명 오버레이: `PerMonitorV2` DPI 인식과 `WS_EX_TRANSPARENT` 오버레이로 게임 조작을 방해하지 않으며, 백신 오탐 방지를 위해 Win32 `RegisterHotKey`만 사용합니다.
- 2단 캐싱 및 비용 최적화: 클라이언트 로컬 LRU 캐시(2,000건), 서버 인메모리 부분 배치 캐시(Caffeine 10,000건), OpenAI Prompt Caching(`glossary.yml` 정적 시스템 프롬프트)으로 중복 호출과 지연 시간을 최소화합니다.
- 안전한 프록시 아키텍처: OpenAI API 키는 서버에만 보관하며, Cloudflare + Nginx + Spring Rate Limit(IP당 분당 30회, 전역 일일 30,000회)과 16KB 요청 제한으로 남용을 방어합니다.
