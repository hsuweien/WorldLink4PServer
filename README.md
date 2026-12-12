# WorldLink4PServer

獨立、零外部依賴的 **4 人跨機台聯機大廳＋TCP 中繼伺服器**，相容 WorldLink / NyanLink 協議。
伺服器本機**不需開啟遊戲**，且支援 **4 台單人模式（SinglePlayer）電腦或行動裝置**（包含未裝 4P Mod 的玩家）直接同局 4 人聯機對戰。

> Standalone, zero-dependency 4-player lobby & TCP relay bridge server compatible with WorldLink / NyanLink. Allows up to 4 single-player clients (including unmodded clients) to match and play together without running a game instance on the host server.

## 主要特色

- **免裝客戶端 4P Mod 即可 4 人同局**：伺服器內建透明 Party 協議橋接（`PartyRoomBridge`），自動聚合 4 台單人機台的房間同步、延遲測量（`RequestMeasure`）、同步起跑（`StartPlay`）、實時分數排名與總 `SYNC (Chain)`，同時也向下相容已裝 4P Mod 的客戶端。
- **每房人數上限控制**：預設每房上限 `4` 人（`MAX_PLAYERS=4`），滿員自動標示並拒絕第 5 人加入，且支援同時開啟多個獨立房間。
- **穩定外網連線保活**：主動雙向每 2.5 秒發送 Party `HeartBeatRequest`，防止 9 秒逾時斷線；內建 `Expect: 100-continue` 回應與 45 秒中繼逾時容錯。
- **支援 `/online` 與即時網頁監控儀表板**：
  - 顯示線上人數、活動／等待中房間、**歌曲名稱、曲師、分類、BPM 與曲繪封面**（內建 2,700+ 首曲庫 `music_db.json`，自動同步 [arcade-songs.zetaraku.dev](https://arcade-songs.zetaraku.dev/)，並支援**以曲繪封面自動比對識別新歌歌名**，遇到曲庫尚未收錄的數字 ID 新曲也能自動認出真實歌名與資訊）。
  - 顯示每位玩家獨立的難度標籤與準備狀態（`✓已準備`）。
  - **打歌即時 4 人分數榜＋24 小時對戰成績紀錄**：免裝任何客戶端外掛，完賽自動保存完整 4 人名次、達成率、評價（`SSS+ ~ D`）、`FC/AP` 與 `Max SYNC`（保存於 `scores_history.json`，超過 24 小時自動清理）。
- **原生支援反向代理（HTTPS）**：自動讀取 `X-Forwarded-Proto` 與 `Host`（如 Nginx Proxy Manager / Caddy / Cloudflare），亦可透過 `PUBLIC_URL` 指定顯示網址。
- **完全跨平台**：同一份 C# 原始碼同時支援 **Docker（Linux `arm64` / `amd64`，含 Apple Silicon Mac）** 與 **Windows 原生編譯（無需 .NET SDK）**。

---

## 快速開始

### 方式一：Docker / Mac / Linux（推薦）

需要安裝 Docker（macOS 可使用 Docker Desktop / OrbStack / Colima）。

```bash
docker compose up -d --build
```

常用指令：
```bash
# 查看即時連線日誌
docker compose logs -f

# 停止服務
docker compose down
```

- 預設開放兩個 TCP 埠口：
  - `20100`：HTTP 大廳 API & 監控網頁（`http://localhost:20100/`）
  - `20101`：WorldLink / NyanLink TCP 中繼連線
- 24 小時成績紀錄預設保存於 `./data/scores_history.json`。
- macOS 使用者也可先執行一次 `chmod +x start_mac.command`，之後直接雙擊啟動。

### 方式二：Windows 原生執行（免裝 .NET SDK）

1. 複製 `server.config.example.txt` 為 `server.config.txt`（若不需自訂設定也可直接略過）。
2. 在 PowerShell 執行編譯腳本（使用 Windows 內建的 .NET Framework 4.x `csc.exe`）：
   ```powershell
   powershell -ExecutionPolicy Bypass -File .\build.ps1
   ```
3. 雙擊 `start_server.bat` 即可啟動。

---

## 客戶端設定（`WorldLink.toml`）

將各玩家的 `WorldLink.toml` 指向你的伺服器位址：

```toml
# 若直接連 20100 埠
LobbyUrl="http://your-domain.example.com:20100"
Debug=false
```

```toml
# 若透過 Nginx Proxy Manager / Caddy 等反向代理提供 HTTPS
LobbyUrl="https://your-domain.example.com"
Debug=false
```

> **重要提醒**：反向代理（如 NPM）只代理 HTTP 大廳（`20100`）；遊戲房間的 TCP 中繼埠 **`20101`** 仍需在路由器／防火牆直接轉發 TCP `20101` 至伺服器。

---

## 設定項目

可透過環境變數（Docker）、`server.config.txt`（Windows）或命令列參數設定：

| 環境變數 (Docker) | `server.config.txt` | 預設值 | 說明 |
| --- | --- | --- | --- |
| `HTTP_PORT` | `HttpPort` | `20100` | HTTP 大廳與監控網頁埠 |
| `RELAY_PORT` | `RelayPort` | `20101` | TCP 中繼伺服器埠 |
| `PUBLIC_HOST` | `PublicHost` | *(留空自動偵測)* | 回傳給 `/info` 的中繼主機網域或 IP |
| `PUBLIC_URL` | `PublicUrl` | *(留空自動偵測)* | 網頁上顯示的完整 `LobbyUrl`（適合反向代理） |
| `BRIDGE_4P` | `Bridge4P` | `true` | 是否啟用 4 人自動橋接 |
| `MAX_PLAYERS` | `MaxPlayersPerRoom` | `4` | 每間房間人數上限（2～4） |
| `DATA_DIR` | *(程式同目錄)* | `/app/data` | `scores_history.json` 儲存目錄 |
| `GAME_ASSETS_DIR` | `GameAssetsDir` | *(留空)* | 選填：指定本機遊戲 `StreamingAssets` 目錄自動掃描新曲 `Music.xml` |
| `VERBOSE` | `Verbose` | `false` | 顯示詳細除錯日誌 |

---

## HTTP API 端點

| 端點 | 方法 | 說明 |
| --- | --- | --- |
| `/` | `GET` | 即時網頁監控儀表板與 24 小時對戰紀錄 |
| `/info` | `GET` | 回傳中繼伺服器位址與埠口（`relayHost` / `relayPort`） |
| `/online` | `GET` | 回傳目前線上人數與招募中房間數（相容 NyanLink） |
| `/recruit/list` | `GET` | 取得目前招募中的房間清單 |
| `/recruit/start` | `POST` | 房主開始／更新招募 |
| `/recruit/finish` | `POST` | 房主結束招募 |
| `/api/status` | `GET` | 伺服器狀態、活動房間與最近 24 小時戰績（JSON） |
| `/api/history` | `GET` | 最近 24 小時完整對戰紀錄（JSON） |
| `/api/music/refresh` | `GET / POST` | 立即線上重新同步 `arcade-songs.zetaraku.dev` 與本機曲庫 |
| `/covers/<file>` | `GET` | 本機自訂封面圖（若於 `covers/` 目錄放置 `.png`/`.jpg` 會優先使用） |

---

## 致謝與聲明

- 相容於 [MewoLab/worldlinkd](https://github.com/MewoLab/worldlinkd) 與 [MuNET-OSS/NyanLink](https://github.com/MuNET-OSS/NyanLink) 連線協議。
- 曲目資訊（曲繪、BPM 與分類）使用並自動同步自 [arcade-songs.zetaraku.dev](https://arcade-songs.zetaraku.dev/)。
- 本專案僅供學術研究與個人私人網路聯機測試使用，請勿用於任何商業用途。
