# 獨立報名與報到系統

採用 C# / ASP.NET Core 10 Razor Pages、PostgreSQL 18 與 Docker Compose。
本專案與 E 完全獨立，不連線至 E 的資料庫、不使用 E 的設定或檔案。
目前已完成首頁（Default 對應 Index）、隱私告知（Agree），以及 Exam 的基本資料、聯絡資料與緊急聯絡人前端。可從首頁開始，勾選同意後進入表單；「檢查資料」只驗證前端欄位，不會送出或儲存資料。尚無報名送出、報到、登入或資料表功能。

## 流程設計

三套既有系統的唯讀盤點、Demo 流程與分批範圍，請見 [Demo 報名流程與第一版範圍](docs/DEMO報名流程與第一版範圍.md)。目前完成第 1 批及第 2 批的基本／聯絡／緊急聯絡人欄位，其餘為規劃。早鳥功能不納入本次移植。

首頁為 http://localhost:8080/，隱私告知為 http://localhost:8080/Agree。首頁僅保留報名須知與一個開始報名入口，沒有頁首切換導覽、宣傳標語或裝飾性卡片。無學校名稱、校徽或外部字型／腳本依賴。

Agree 保留 independent 原告知的八大項完整條文，僅將校名改為「招生單位」、「本校」改為「本單位」，採可捲動、可鍵盤操作的全文區域。條文已逐字比對，除上述名稱替換外無刪減。勾選同意只控制前端互動，不保存正式同意紀錄。

Exam 預覽為 http://localhost:8080/Exam。共 15 個欄位；本人市話選填，郵遞區號唯讀、自動帶入，其他欄位必填。證件號碼可用 DEMO0001，生日用西元日期，未做真實證件檢查碼驗證。緊急聯絡人關係使用固定示範選項，未讀取 E 的參照資料。

地址採本機 JSON 的 22 縣市、368 行政區：先選縣市，才啟用鄉鎮市區選單；選定行政區後帶入三碼郵遞區號。切換或取消縣市會清空舊行政區與郵遞區號。沒有選行政區時不會顯示舊碼。地址資料載入失敗時有錯誤提示並停用檢查按鈕，重新整理後重試。資料來源、名稱補齊及特殊地區處理見 [行政區與郵遞區號資料來源](docs/行政區與郵遞區號資料來源.md)。

本批沒有早鳥、學歷資格、志願、附件、伺服器驗證或資料庫存取。可直接開啟 /Exam 預覽；正式的後端同意狀態保護在後續批次處理。頁面只讀取同站靜態 JSON，不使用 localStorage、sessionStorage 或網路 API 保存欄位，離開後不保證保留輸入。

前端驗證截圖位於 artifacts/ui-preview。2026-11-10 已通過 .NET 編譯、Docker 網站建置、Agree → Exam 往返、13 個必填提示、空白字元、Email／電話／郵遞區號格式、未來生日、錯誤連結定位及修正後通過檢查。桌面 1280px 與手機 390px 寬度無水平溢出，瀏覽器未見 JavaScript 錯誤。

地址連動更新後已驗證全部 22 縣市選單合計 368 行政區、切換清空、未選縣市時停用行政區、啟用後必填驗證、新竹市／嘉義市共用三碼、頭份市／員林市完整名稱、離島與完整表單檢查。郵遞區號不再接受手動輸入或 5／6 碼。截圖為 artifacts/ui-preview/address-desktop.png 與 address-mobile.png。

## 啟動（PowerShell）

先安裝並啟動 Docker Desktop，使用 Linux containers。在此目錄執行：

```powershell
Copy-Item .env.example .env
notepad .env
```

將 POSTGRES_PASSWORD 改為自己的隨機長密碼並儲存，再執行：

```powershell
docker compose -f docker_compose.yml config --quiet
docker compose -f docker_compose.yml up -d --build
```

瀏覽 http://localhost:8080；可在 .env 修改 WEB_PORT。
檔名依本專案需求使用 docker_compose.yml，因此每次命令都需指定 -f。
首次建置需連網下載官方映像及還原 .NET 專案，不需要主機預先安裝 .NET 或 PostgreSQL。

## 檢查與停止

```powershell
docker compose -f docker_compose.yml ps
docker compose -f docker_compose.yml logs --tail 100
Invoke-RestMethod http://localhost:8080/health
docker compose -f docker_compose.yml down
```

/health 僅確認網站程序能回應，不代表已測試資料庫連線。
網站會等待 PostgreSQL 的 pg_isready 檢查通過後啟動；此檢查也不驗證網站的資料庫帳密。

## 設定與資料保存

- 網站僅綁定主機 127.0.0.1，供 localhost Demo；資料庫未公開主機連接埠。
- 網站內部的資料庫位址為 db:5432。Database__* 設定已傳入，後續資料存取功能需讀取這些設定；目前未安裝資料庫驅動。
- postgres_data 保存資料庫；uploads 保存附件；data_protection 保存 ASP.NET Core 資料保護金鑰。
- Storage__UploadPath 已設定為 /app/data/uploads，供後續附件功能使用；目前沒有上傳功能。
- docker compose down 保留上述 volumes。不要加 --volumes / -v，除非確定要刪除所有持久化資料。Volume 不是備份。
- .env 不納入版控或映像。環境變數仍可被有 Docker 管理權限的人讀取，此為本機 Demo 設定。
- POSTGRES_USER 在官方映像中是初始化超級使用者，目前帳號只供建置環境；實作資料存取與正式上線前需另建最小權限應用帳號。
- POSTGRES_PASSWORD 僅在首次初始化空資料 volume 時設定密碼。修改 .env 不會變更既有資料庫密碼，需同步變更資料庫帳號密碼。
- PostgreSQL 使用固定主版本 18，其 volume 掛載於 /var/lib/postgresql；未來升級主版本需另外安排資料遷移。
- 正式對外部署前需完成帳號授權、HTTPS、備份及資料庫權限設定。
