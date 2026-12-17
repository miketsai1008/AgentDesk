# AgentDesk — AI CLI 專案入口

給同時維護很多專案、每天使用 AI CLI 的人：開機後 AgentDesk 自動跳出，按一下 Enter 就回到上次的 session，不必再開資料夾、開終端機、選 CLI。

支援 **Claude Code**、**Codex**、**Antigravity**。AgentDesk 只負責找到專案並啟動 CLI，不取代 CLI 本身的對話介面。

## 功能特色

第一版的功能：

- **精簡畫面**：平常只有搜尋框和「接續上次」一行；打字就展開搜尋結果，按 ↓ 展開完整清單，按 Esc 縮回，再按一次 Esc 收到右下角
- **接續上次**：最近用過的專案放在最上面，按 Enter 直接接續
- **專案自動出現**：用過 CLI 的專案會自動列出，不必逐一登記；也可以手動加入資料夾
- **三種進入方式**：接續最近一次、從歷史對話挑選、開新的 session（Antigravity 沒有歷史對話選單，只能接續或新開）
- **整理清單**：搜尋、依 CLI 篩選（按 ←／→ 切換）、釘選、隱藏、更改顯示名稱
- **開啟目錄**：直接用檔案總管打開專案資料夾
- **系統匣**：按最小化或 X 都會收到右下角，點圖示或再執行一次 AgentDesk 就會叫回，並重新掃描專案；要結束程式，在圖示上按右鍵選「結束」。啟動 CLI 後預設也會收到右下角，可以在設定裡關掉
- **叫出快捷鍵**：在任何程式裡按 Alt+\` 就叫出 AgentDesk，已經在最前面時再按一次會收起來；可以在設定裡更改或停用
- **設定**：按搜尋列右邊的圖示開啟，改了立即生效
- **CLI 開新視窗**：預設在原本的終端機視窗開新分頁，可以在設定裡改成每次開新視窗
- **外觀**：跟隨系統、淺色或深色，在設定裡選擇
- **精簡畫面維持在最上層**：在設定裡勾選後，精簡畫面不會被其他視窗蓋住；展開時自動取消，縮回再恢復

> ⚠️ AgentDesk 會以「跳過權限確認」的參數啟動 CLI，CLI 執行指令前不會再詢問。

## 系統需求

- Windows 11
- Windows Terminal
- WebView2 Runtime
- 至少安裝一個支援的 CLI：`claude`、`codex`、`agy`
- 開發環境：.NET 9 SDK

## 專案狀態

第一階段開發中。可以列出與搜尋專案，並在 Windows Terminal 的新分頁或新視窗接續、挑選歷史對話或新開 session。「接續」會開啟畫面上顯示的那個 session。

## 未來目標

1. **第一階段**：專案清單，加上三個 CLI 的啟動與接續，開機自動跳出，系統匣
2. **第二階段**：直接列出 session 標題，一鍵進入指定的 session
3. **第三階段**：全域快捷鍵（已提前完成）

## 快速上手

在專案根目錄執行：

```powershell
dotnet run --project src/AgentDesk/AgentDesk -c Release
```

用瀏覽器開啟 `prototype/index.html`，可以操作畫面原型。原型使用範例資料，只會顯示將執行的指令，不會真的啟動 CLI。

## 發佈

平常使用的是 repo 同層的 `AgentDesk_PROD`，跟開發中的版本分開。打上 `v1.2.3` 格式的 tag，就會自動編譯該版本並更新過去；PROD 版正在執行的話會自動重開：

```powershell
git tag -a v0.2.0 -m "這一版的說明"
```

- 每個 clone 要先啟用一次：`git config core.hooksPath .githooks`（需要 PowerShell 7）
- 編譯的是 tag 的內容，修改要先 commit 才會包含進去
- 更新失敗時 tag 仍會留著，修正後執行 `pwsh tools/Publish-Prod.ps1 -Tag v0.2.0`；要退回舊版也是用這個指令
- `AgentDesk_PROD` 每次都會整個同步，不要把自己的檔案放在裡面；使用者設定存在 `%LOCALAPPDATA%\MCW\AgentDesk`，不受影響
- 開機自動執行靠「啟動」資料夾（`shell:startup`）裡指向 PROD 版的捷徑，不想用時刪掉捷徑即可
