# AgentDesk — AI CLI 專案入口

給同時維護很多專案、每天使用 AI CLI 的人：開機後 AgentDesk 自動跳出，按一下 Enter 就回到上次的 session，不必再開資料夾、開終端機、選 CLI。

支援 **Claude Code**、**Codex**、**Antigravity**。AgentDesk 只負責找到專案並啟動 CLI，不取代 CLI 本身的對話介面。

## 功能特色

以下是第一版的目標。目前完成的是精簡畫面、專案自動列出與搜尋，其餘尚未實作：

- **精簡畫面**：平常只有搜尋框和「接續上次」一行；打字就展開搜尋結果，按 ↓ 展開完整清單，按 Esc 縮回
- **接續上次**：最近用過的專案放在最上面，按 Enter 直接接續
- **專案自動出現**：用過 CLI 的專案會自動列出，不必逐一登記；也可以手動加入資料夾
- **三種進入方式**：接續最近一次、從歷史對話挑選、開新的 session（Antigravity 沒有歷史對話選單，只能接續或新開）
- **整理清單**：搜尋、釘選、隱藏、更改顯示名稱
- **開啟目錄**：直接用檔案總管打開專案資料夾

> ⚠️ AgentDesk 會以「跳過權限確認」的參數啟動 CLI，CLI 執行指令前不會再詢問。

## 系統需求

- Windows 11
- Windows Terminal
- WebView2 Runtime
- 至少安裝一個支援的 CLI：`claude`、`codex`、`agy`
- 開發環境：.NET 9 SDK

## 專案狀態

第一階段開發中。程式已經可以執行，會列出用過 CLI 的專案並提供搜尋；還不能啟動 CLI，按下「接續」「歷史對話」「新開」只會顯示提示。

## 未來目標

1. **第一階段**：專案清單，加上三個 CLI 的啟動與接續，開機自動跳出，系統匣
2. **第二階段**：直接列出 session 標題，一鍵進入指定的 session
3. **第三階段**：全域快捷鍵

## 快速上手

在專案根目錄執行：

```powershell
dotnet run --project Src/AgentDesk -c Release
```

用瀏覽器開啟 `prototype/index.html`，可以操作畫面原型。原型使用範例資料，只會顯示將執行的指令，不會真的啟動 CLI。
