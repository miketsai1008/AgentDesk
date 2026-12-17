<#
.SYNOPSIS
    把指定 tag 的內容編譯成 Release，更新到 repo 同層的 AgentDesk_PROD。

.DESCRIPTION
    打 v* tag 時由 .githooks/reference-transaction 自動執行，也可以手動執行。
    編譯的是 tag 的內容，不是工作目錄，還沒 commit 的修改不會混進去。
    AgentDesk_PROD 會和編譯結果完全同步，自己放進去的檔案會被刪掉。
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$Tag
)

$ErrorActionPreference = 'Stop'

if ($Tag -notmatch '^v(\d+\.\d+\.\d+)$') {
    Write-Host "AgentDesk_PROD 沒有更新：版本 tag 的格式要像 v1.2.3，收到的是 $Tag" -ForegroundColor Red
    exit 1
}
$version = $Matches[1]

$repoDir = Split-Path $PSScriptRoot -Parent
$prodDir = Join-Path (Split-Path $repoDir -Parent) 'AgentDesk_PROD'
$prodExe = Join-Path $prodDir 'AgentDesk.exe'
$workDir = Join-Path ([IO.Path]::GetTempPath()) "AgentDesk-publish-$([guid]::NewGuid().ToString('N'))"
$outDir = Join-Path $workDir 'out'

Set-Location -LiteralPath $repoDir
New-Item -ItemType Directory -Path $workDir | Out-Null
try {
    Write-Host "編譯 $Tag ..."
    $commit = git rev-parse "refs/tags/$Tag^{commit}"
    if ($LASTEXITCODE) { throw "找不到 tag $Tag" }
    git archive --format=zip -o "$workDir\src.zip" $commit src
    if ($LASTEXITCODE) { throw "無法取出 $Tag 的原始碼" }
    Expand-Archive -LiteralPath "$workDir\src.zip" -DestinationPath $workDir

    # 出貨不帶 .pdb 與 .xml
    dotnet publish "$workDir\src\AgentDesk\AgentDesk\AgentDesk.csproj" -c Release -r win-x64 --self-contained false -o $outDir -v q --nologo `
        "-p:Version=$version" "-p:SourceRevisionId=$commit" `
        -p:DebugType=none -p:DebugSymbols=false -p:AllowedReferenceRelatedFileExtensions=.pri | Out-Host
    if ($LASTEXITCODE) { throw '編譯失敗' }

    # 編譯成功才關掉執行中的 PROD 版；開發版不受影響
    $running = @(Get-Process AgentDesk -ErrorAction SilentlyContinue | Where-Object Path -eq $prodExe)
    if ($running) {
        $running | Stop-Process -Force
        $running | Wait-Process -Timeout 10
    }

    robocopy $outDir $prodDir /MIR /R:5 /W:1 /NJH /NJS /NDL /NFL /NP | Out-Host
    if ($LASTEXITCODE -ge 8) { throw "複製到 $prodDir 失敗（robocopy 代碼 $LASTEXITCODE）" }

    # 由檔案總管啟動，才不會把這個終端機的環境變數（例如 NO_COLOR）傳給 CLI
    if ($running) { explorer.exe $prodExe }
    Write-Host "已更新 $prodDir 到 $Tag"
}
catch {
    Write-Host "AgentDesk_PROD 更新失敗：$($_.Exception.Message)" -ForegroundColor Red
    Write-Host "修正後可重新執行：pwsh tools/Publish-Prod.ps1 -Tag $Tag" -ForegroundColor Red
    exit 1
}
finally {
    Remove-Item -LiteralPath $workDir -Recurse -Force -ErrorAction SilentlyContinue
}
exit 0      # robocopy 成功時的代碼不是 0
