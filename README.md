# 獨立招生報名與錄取 Demo

採用 C# / ASP.NET Core 10 Razor Pages、PostgreSQL 18 與 Docker Compose。
本專案與 E 完全獨立，不連線至 E 的資料庫、不使用 E 的設定或檔案。
目前已接通首次報名、查詢碼與 PDF 憑證、學生登入與補件，以及管理端文件審核、代收補件、稽核、Excel 匯出、各系評分及 Gale–Shapley 正備取排序。排序成功後，學生登入原報名明細頁即可查詢本人正備取結果，無須另行發布。Demo 止於此，錄取後報到列為範圍外。最新狀態以 [專案進度樹](docs/專案進度樹.md) 為準。

PostgreSQL 是專案必要交付。志願選單透過網站專用帳號讀取獨立資料庫的學期系所。正式送出在同一交易寫入報名、志願和文件資訊（含切結書簽名），相同請求重試取得原報名編號。已接通回滾後附件清理、提交結果核對及手動清理未引用附件。個資告知不另建同意版本與時間的資料庫紀錄。

## 流程設計

目前功能拆分、頁面進度、未接通步驟與未規劃項目，統一從 [專案進度樹](docs/專案進度樹.md) 查看；它是進度入口，細部規則參考下列設計文件。

三套既有系統的唯讀盤點、Demo 流程與第一版範圍，請見 [Demo 報名流程與第一版範圍](docs/DEMO報名流程與第一版範圍.md)。該文件保留流程設計背景，實作狀態以進度樹為準。早鳥功能不納入本 Demo。

首頁為 http://localhost:8080/，隱私告知為 http://localhost:8080/Agree。首頁提供報名須知、開始報名、學生登入及右上角管理員入口。無學校名稱、校徽或瀏覽器端外部字型／腳本依賴。

Agree 保留 independent 原告知的八大項完整條文，僅將校名改為「招生單位」、「本校」改為「本單位」，採可捲動、可鍵盤操作的全文區域。勾選同意後以 POST 與防偽權杖交由伺服器建立填寫流程；同意時間、條款版本與學期暫存在伺服器 Session，尚未作為正式報名同意紀錄寫入資料庫。

Exam 預覽為 http://localhost:8080/Exam。學歷及附件欄位依資格顯示；本人市話、第二及第三志願選填，郵遞區號唯讀、自動帶入。證件號碼目前檢查臺灣身分證及新舊式統一證號格式與檢查碼，請勿輸入真實個資。緊急聯絡人關係使用固定示範選項，未讀取 E 的參照資料。

報考資格保留 independent 的 28 個選項及完整說明；代碼 01–07、09、10 顯示並要求學校、科系及離校年月，其餘資格隱藏並停止驗證這三欄。學校與科系自由輸入，離校年月使用西元年與月份。切換資格會保留本頁已填學歷；重新整理後不保證保留。這些是原流程的示範選項，尚未實作實際資格、年齡或修業年限審核。

地址採本機 JSON 的 22 縣市、368 行政區：先選縣市，才啟用鄉鎮市區選單；選定行政區後帶入三碼郵遞區號。切換或取消縣市會清空舊行政區與郵遞區號。沒有選行政區時不會顯示舊碼。地址資料載入失敗時有錯誤提示並停用檢查按鈕，重新整理後重試。資料來源、名稱補齊及特殊地區處理見 [行政區與郵遞區號資料來源](docs/行政區與郵遞區號資料來源.md)。

志願選填透過 /api/departments 讀取資料庫中目前學期的啟用系所；目前學期由 ADMISSIONS_SMTR 設定，預設 DEMO。可選 1–3 個志願，第一志願必填、不可重複、不可跳號；錯誤會顯示在欄位及摘要中。資料載入失敗或沒有系所時會停用選單與檢查按鈕並提示重新整理。

「檢查資料」通過後會開啟同頁確認視窗，並可返回修改。「確定送出」會重新驗證、私有保存附件並建立報名。Exam 必須從 Agree 同意後進入；直接開啟 /Exam 或使用無效流程會回到 Agree。前端檢查通過後，傳送文字、裁切後證件、簽名及目前啟用的其他附件到後端重新檢查；後端依證號、學歷及自傳填寫方式判斷附件必填。成績單每份限 10 MB、最多 6 份，自傳／履歷限 20 MB，裁切證件每面限 8 MB，學歷驗證限 10 MB，其他證明每份限 5 MB。附件總上限 112 MB（含簽名）；PDF 每份限 1–50 頁。圖片實際解碼檢查（證件長寬各限 1600 像素，其餘各限 6000）；PDF 使用 PdfPig 嚴格解析結構及逐頁讀取，不做畫面渲染或資格審核。後端檢查單張 800×240、1 MB 以內的簽名 PNG 是否可讀且有可見筆跡；成績單後端合併已通過元件、HTTP、瀏覽器下載及下載檔渲染驗證，檢查通過仍不代表報名成功。地址讀同站靜態 JSON、系所透過 API 從資料庫讀取；不使用 localStorage、sessionStorage 保存填寫內容。

成績單上傳區可分次加入檔案，顯示圖片或 PDF 第一頁縮圖，並用上移／下移及移除按鈕整理整份檔案順序；PDF 內頁不重排。預覽使用隨專案提供的 PDF.js，不依賴 CDN；縮圖不會壓縮或取代原始檔案，送到後端的是清單順序的原檔，後端以 PDFsharp 6.2.4 匯入原 PDF 頁面，圖片完整等比例放入 A4，保留像素；可在資料檢查通過後下載合併 PDF。正式保存只留合併成績單，合併成品大小不另作退件條件。

同意流程最長有效兩小時，綁定瀏覽器 Session 與招生學期；伺服器記憶體保存 Session，網站重啟後原同意狀態失效，需重新閱讀並開始。每次 Agree 同意建立不同的流程識別。過期時不自動清除目前表單，但後端拒絕檢查；重新開始後尚無草稿還原功能。未登入時的同意流程不等同學生帳號或正式簽署紀錄。

後端規則測試：`dotnet run --project tests/RegistrationChecks/RegistrationChecks.csproj`。本機網站更新啟動後可用 `dotnet run --project tests/RegistrationChecks/RegistrationChecks.csproj -- http://localhost:8080` 測試 HTTP；只傳送虛構文字、程式產生的色塊圖片與 PDF，不建立報名或永久保存附件。已驗證同意與防偽、有效混合附件、條件式缺件、非支援內容、損壞 PDF、數量及大小限制與偽造系所。

既有桌面 1280px 與手機 390px 瀏覽器驗收涵蓋必填及格式錯誤、地址連動、28 個學歷資格與志願必填／重複／跳號規則，未見水平溢出。截圖位於 `artifacts/ui-preview`；志願規則可用 `node tests/preferences.test.mjs` 檢查（Node.js 僅供測試，網站部署不需要）。目前流程的驗收摘要與限制統一見 [專案進度樹](docs/專案進度樹.md)。

## 互動部署（建議）

安裝 PowerShell 7.2 以上及 Docker Desktop，啟動 Linux containers。全新下載後直接在專案目錄執行以下指令，不必先複製 .env 或手動執行 SQL。

```powershell
pwsh -File ./Deploy.ps1
```

1. 選擇網站及 pgAdmin 的本機連接埠（預設 8080、5050），設定 pgAdmin Email、密碼及招生管理員帳密。密碼須為 12–128 字元。兩組資料庫密碼由腳本隨機產生。
2. 系主任人數可為 0。每位選擇所屬系所，設定不重複的後台帳號與密碼。
3. 測試學生預設 0 人。選擇 50 人及模式 2 可直接試排。模式 1 全部待審核；模式 2 全部已評分；模式 3 每四人依序為已評分、已評分、待審核、待補件。每位有三個志願、文字履歷與四張示範附件。書審及面試各占一半，各系名額為已評分人數除以八後無條件捨去，至少一名。人數少時可能沒有備取。
4. 確認後建置並初始化。完成時顯示網址，pgAdmin 內的 Admissions Demo 以資料庫管理員身分連線。若產生學生，可用 `.deployment/students.csv` 的證件號碼及查詢碼登入。測試證號僅依格式生成，不代表真實身分。請保護含密碼的 `.env`、`.deployment/pgpass` 及明文登入清單，勿分享或提交。

再次執行會沿用設定和資料。更新網站程式可加 `-Build` 重新建置，資料庫版本升級仍須依下方說明處理。舊版已有 .env 且沒有 .deployment 的環境只啟動網站和資料庫。初始化 SQL 失敗時保留 pending.json，排除原因後重跑。若缺少原設定但已有資料卷或部署紀錄，請先核對原環境，勿清空資料卷。首次部署需要連網，pgAdmin 初始化可能需一至數分鐘。

## 手動啟動（與互動部署擇一）

先安裝並啟動 Docker Desktop，使用 Linux containers。在此目錄執行：

```powershell
Copy-Item .env.example .env
notepad .env
```

將 POSTGRES_PASSWORD 及 APP_DB_PASSWORD 分別改為不同的隨機長密碼並儲存；現有 .env 需補上 APP_DB_PASSWORD。再執行：

```powershell
docker compose -f docker_compose.yml config --quiet
docker compose -f docker_compose.yml up -d --build
```

瀏覽 http://localhost:8080；可在 .env 修改 WEB_PORT。
檔名依本專案需求使用 docker_compose.yml，因此每次命令都需指定 -f。
首次建置需連網下載官方映像及還原 .NET 專案，不需要主機預先安裝 .NET 或 PostgreSQL。

## 全新資料庫初始化

等 db 容器就緒後，在專案目錄執行一次。使用 PostgreSQL 18、空白的 admissions 資料庫與尚未建立 admissions_web 的獨立環境。請勿用於升級。SQL 檔為 UTF-16 LE BOM，透過 PowerShell 轉為 UTF-8 傳給 psql。

```powershell
$OutputEncoding = [System.Text.UTF8Encoding]::new($false)
Get-Content database/initialize.sql -Raw -Encoding Unicode -ErrorAction Stop | docker compose -f docker_compose.yml exec -T db psql -X -v ON_ERROR_STOP=1 -U admissions -d admissions
if ($LASTEXITCODE -ne 0) { throw '資料庫初始化失敗，請檢查上述錯誤。' }
```

腳本在同一交易建立網站角色及權限、截至 031 的結構與函式、四個 DEMO 系所及相容版本紀錄。002 只設定角色，不列入版本表。已有資料表、函式或同名角色時會拒絕執行。成功後依下節建立管理員，報名名單起初為空。容器啟動時尚不會自動執行此腳本。

## 既有環境更新

既有部署請依序套用尚未執行的 migration 至 031_admission_ranking，再更新網站。031 新增 Gale–Shapley 配對、各期結果版本及原子稽核；排序成功即供學生本人查詢。相同輸入沿用上一版，資料改變才建立新版，重排成功前學生仍可看上一版。比較依精確加權總分、書審、固定籤號；正取至多一系，只保留較高志願備取，未正取者保留全部志願。030 提供每位學生跨系共用的固定籤號，舊號不更新，新生補號。029 將成績改為學生＋系所，舊分數只歸第一志願；Scoring 各學生－志願各一筆，管理員可代填各系，系主任限本系，共用申請文件。028 提供比重、名額及稽核保存。排序前要求資格通過者各志願兩項評分及設定完整，資料庫再次檢查與鎖定。009–016 提供登入、查詢碼及附件讀取與補件授權；若僅建立稽核表，已套用 004 的環境可單獨執行 012。

PrivateFileStore 由系統產生不含證號的隨機儲存鍵，以串流保存並計算 SHA-256，單次檔案寫入失敗時清除該份半成品。檔案不加密；SHA-256 只是內容摘要。此層只儲存上層已驗證的內容，檔案格式與身分授權由上層檢查。正式送出保存第 1 版，補件保留舊版並建立新版；學生及管理端已接通授權預覽與下載。內部儲存測試可用 `dotnet run --project tests/StorageChecks/StorageChecks.csproj` 執行。未引用附件的維護步驟見下方。

變更 APP_DB_PASSWORD 時，先重新建立 db 容器，沿用上方命令將檔名換成 database/002_web_role.sql 執行，再重新建立 web 容器。002 會更新同名 admissions_web 角色的密碼；若資料庫原已存在此角色，應先確認它是此 Demo 的專用角色。此腳本會拒絕具超級使用者等高權限屬性的同名角色，但不會移除角色既有的其他授權或角色成員資格。正式部署應另外審核完整權限。

## 建立第一個 Demo 管理員

網站更新、017 套用後，從專案目錄以 PowerShell 7 執行下列命令。設定 12 至 128 字元的密碼。資料庫只收到雜湊，同名帳號已存在時保留原帳號與密碼。

```powershell
$adminPassword = Read-Host '設定 admin 密碼' -MaskInput
try {
    $adminHash = $adminPassword | docker compose -f docker_compose.yml exec -T web dotnet Admissions.Web.dll --hash-admin-password
    if ($LASTEXITCODE -ne 0 -or $adminHash -cnotmatch '^[A-Za-z0-9+/]+={0,2}$') { throw '無法產生密碼雜湊。' }
    "INSERT INTO public.admin_accounts (username, password_hash) VALUES ('admin', '$adminHash') ON CONFLICT (username) DO NOTHING RETURNING username;" |
        docker compose -f docker_compose.yml exec -T db psql -v ON_ERROR_STOP=1 -U admissions -d admissions
    if ($LASTEXITCODE -ne 0) { throw '無法建立管理員帳號。' }
} finally {
    Remove-Variable adminPassword, adminHash -ErrorAction SilentlyContinue
}
```

從報名首頁右上角進入「管理員登入」，登入後會開啟管理後台。停用帳號時，由部署者在資料庫將 `admin_accounts.is_active` 改為 `false`，下次開啟後台便會要求重新登入。

### 系主任帳號與評分入口（026）

管理員與系主任共用 `admin_accounts`。026 新增 `role`（`admin`／`chair`）及 `department_id`：原有帳號預設維持管理員、系所為空；系主任必須指定 `departments.id`，該資料列包含招生期別與系所。帳號仍由部署者維護，網站無帳號寫入權限，不提供線上帳號管理。

先用 pgAdmin 查詢 `SELECT id, smtr, code, name FROM public.departments WHERE is_active ORDER BY smtr, sort_order, code;`，確認要指派的招生期別及系所 ID。以下建立示範帳號 `chair-demo`；同名帳號已存在時不覆寫，密碼不寫入腳本。

```powershell
$chairDepartmentId = Read-Host '輸入已確認的系所 ID'
if ($chairDepartmentId -notmatch '^[1-9][0-9]*$') { throw '系所 ID 格式錯誤。' }
$chairPassword = Read-Host '設定 chair-demo 密碼（12 至 128 字元）' -MaskInput
try {
    $chairHash = $chairPassword | docker compose -f docker_compose.yml exec -T web dotnet Admissions.Web.dll --hash-admin-password
    if ($LASTEXITCODE -ne 0 -or $chairHash -cnotmatch '^[A-Za-z0-9+/]+={0,2}$') { throw '無法產生密碼雜湊。' }
    "INSERT INTO public.admin_accounts (username, password_hash, role, department_id) VALUES ('chair-demo', '$chairHash', 'chair', $chairDepartmentId) ON CONFLICT (username) DO NOTHING RETURNING username;" |
        docker compose -f docker_compose.yml exec -T db psql -v ON_ERROR_STOP=1 -U admissions -d admissions
    if ($LASTEXITCODE -ne 0) { throw '無法建立系主任帳號。' }
} finally {
    Remove-Variable chairPassword, chairHash, chairDepartmentId -ErrorAction SilentlyContinue
}
```

管理員登入仍進「報名與文件審核」，另可進「教授評分」；系主任登入只進 `/Admin/Scoring`，不能直接開其他管理頁或呼叫其寫入、取檔端點。每次請求重新核對資料庫身分，停用及角色／系所調整立即反映於既有登入。評分頁已接通名單、文件預覽及成績輸入。可用 `./tests/AdminRoleChecks.ps1` 驗證，腳本建立臨時帳號與虛構學生後清除，不建立永久示範帳號。

評分頁 `/Admin/Scoring` 由報名與文件審核頁複製修改，保留摘要、志願、學歷、聯絡資料及圖片／PDF 預覽；只列整筆資格結果通過者，隱藏審核、補件、重發查詢碼、備註及切結書簽名，依身分顯示華語文、財力或國外學歷證明及實際履歷方式。管理員預設本期、可查各期各系；系主任限帳號綁定的期別及第一志願系所。直接取檔也重新核對資格、系所及目前版本，資格被撤銷後舊連結無法取檔。名單與預覽沿用既有欄位；成績儲存另需套用 027。可用 `./tests/ScoringListChecks.ps1` 驗收，測試會清除虛構資料、臨時帳號及測試檔；加上 `-Preview` 可暫留資料供目視，按 Enter 後清除。

### 成績輸入與稽核（027）

每位學生在 `application_scores` 只有一組書審及面試成績，各 0–100 分、最多一位小數。兩項都可留空、任選一項先填、修改或清空；空白是未評分，與 0 分分開，不自動捨入精度不符的輸入。管理員可填各期各系符合資格的學生，系主任限綁定期別、本系第一志願學生；不另設填完鎖定。

儲存函式重新核對實際帳號、第一志願及整筆資格，並與審核／補件鎖住同一筆報名。舊成績版次拒絕覆寫，重新查詢後才能再改；清空仍保留版次。實際異動與 `application_score` 稽核同一交易保存，記錄操作者、身分及前後分數；原值儲存不增加稽核。網站只有成績讀取及函式執行權限，不能直接新增、修改或刪除成績表。

管理員從「教授評分」輸入並按「儲存成績」，再至「操作紀錄」篩選「評分異動」核對前後值。可用 `./tests/ScoringSaveChecks.ps1` 驗收，測試會清除虛構學生、成績、稽核與臨時帳號；`-Preview` 可暫留資料供目視，按 Enter 後清除。既有環境先套用 027，再重建網站；本機 8080 已完成部署。

管理後台的報名名單依完整招生期別代碼查詢，預設使用 `ADMISSIONS_SMTR`。同一學年的不同期別分開列，切換期別時依該期帶出系組。名單搜尋支援姓名片段、完整證件號碼及完整手機號碼。018 新增名單所需欄位的讀取權限。019 加入管理員審核、學生可見的整筆備註，以及與學生補件共用的版本檢查。020 開放未通過的文字履歷補正、改傳檔案與切結書退件重簽，保留舊版。021 增加後台核對原送出資格、學歷、聯絡與其他報名資料所需的讀取權限。022 讓管理員核對本人後重發本期查詢碼，並撤銷舊碼、舊登入及首次交付。新碼只在成功的那次視窗顯示，由管理員交付。023 開放管理員在本期報名名單代收附件。新版待審，舊版保留，並記錄操作帳號。024 開放把未通過的文字履歷改傳為檔案。原文字保留在歷史，新檔回到待審。在已套用 024 的隔離資料庫可執行 `database/verify_admin_document_receipt.sql` 檢查代收、轉檔、通過鎖定及稽核。

025 授權網站唯讀查閱稽核。管理員從左側「操作紀錄」可依期別、報名編號、操作類型查詢，每頁 25 筆，時間為臺灣時間。學生與文件版本由稽核對象反查，詳細內容可展開中文欄位及原始 JSON。

管理端名單頁提供「匯出 Excel」，沿用表單的期別、第一志願系組、關鍵字及審核篩選，匯出全部符合條件的報名。共 37 欄，包含考生及聯絡資料、資格學歷、志願、各文件及整筆審核狀況、備註。採 ClosedXML 0.105.1 產生 .xlsx，電話與證號保留文字格式。可執行 "./tests/AdminExportChecks.ps1" 驗收，腳本會在 8080 建立虛構資料與臨時帳號並於結束時清除。

## 檢查與停止

### 報名憑證 PDF

送出成功後，原報名流程可在建檔起 10 分鐘內取得查詢碼及 PDF。同次重送沿用原截止時間。學生可用報名時的證件號碼及憑證上的查詢碼從首頁登入，目前只開放招生學期的報名。網站啟動時及運作期間每分鐘清空已過期的加密副本與截止時間，保留登入用雜湊。

憑證由既有 PDFsharp 6.2.4 產生。Docker 建置時下載並校驗 [Noto Sans CJK TC 2.004](https://github.com/notofonts/noto-cjk/blob/Sans2.004/Sans/Variable/TTF/NotoSansCJKtc-VF.ttf)，以 FontTools 4.61.1 固定為 Regular 字重並保留字形。網站直接讀取容器內的字型檔。若用 `dotnet run` 啟動網站，可用環境變數 `Pdf__FontPath` 指向本機的靜態 TrueType 字型檔絕對路徑。字型授權見 `src/Admissions.Web/Assets/Fonts/OFL.txt`。

### 以 pgAdmin 查看資料庫（選用）

互動部署已啟動 pgAdmin 並建立連線。以下僅適用於手動部署。在 `.env` 設定 `PGADMIN_EMAIL` 和與其他帳號不同的隨機 `PGADMIN_PASSWORD`，然後在專案目錄執行：

```powershell
docker compose -f docker_compose.yml --profile tools up -d pgadmin
```

在部署電腦開啟 http://localhost:5050，以 `.env` 的 pgAdmin 帳密登入；`PGADMIN_EMAIL` 僅為登入名稱，無需使用真實信箱。可用 `PGADMIN_PORT` 修改本機連接埠。新增伺服器連線時，名稱可自訂；Connection 填入 Host `db`、Port `5432`、Maintenance database `admissions`。只看系所可用帳號 `admissions_web` 與 `.env` 的 `APP_DB_PASSWORD`；需要管理資料庫時使用 `admissions` 與 `POSTGRES_PASSWORD`。這些是資料庫帳密，與 pgAdmin 登入帳密不同。連線後可在 Databases → admissions → Schemas → public → Tables 查看資料表。

停止管理介面可使用 `docker compose -f docker_compose.yml --profile tools stop pgadmin`，不會停止網站或資料庫。管理介面綁定 `127.0.0.1`，PostgreSQL 不公開主機連接埠；其他電腦無法透過該綁定直接連線。`pgadmin_data` volume 保存 pgAdmin 自身設定及伺服器連線；第一次建立 volume 時的登入帳密會初始化 pgAdmin，之後只改 `.env` 不會自動變更既有帳密，需透過 pgAdmin 自行更改。不要把 `.env`、備份或憑證推送到 Git。

```powershell
docker compose -f docker_compose.yml ps
docker compose -f docker_compose.yml logs --tail 100
Invoke-RestMethod http://localhost:8080/health
docker compose -f docker_compose.yml down
```

/health 僅確認網站程序能回應，不代表已測試資料庫連線。
網站會等待 PostgreSQL 的 pg_isready 檢查通過後啟動；此檢查也不驗證網站的資料庫帳密。

### 維護時清理未引用附件

容器中斷可能留下已寫入私有儲存、但未寫入文件表的檔案。在同一台部署電腦的 PowerShell 7 中操作，整個維護過程請保持網站停止，且避免其他程序寫入此資料庫及附件 volume。

```powershell
docker compose -f docker_compose.yml stop web
./database/Remove-UnreferencedUploads.ps1
# 看過候選清單後，才執行刪除。
./database/Remove-UnreferencedUploads.ps1 -Apply
docker compose -f docker_compose.yml start web
```

預覽和刪除都會重新比對目前的全部文件版本。網站仍在運作、資料庫讀取失敗，或有文件紀錄找不到對應檔案時，指令會停止。指令只處理私有儲存根目錄內符合系統儲存鍵格式的檔案。

## 設定與資料保存

- 網站僅綁定主機 127.0.0.1，供 localhost Demo；資料庫未公開主機連接埠。
- 網站以 admissions_web 連線 db:5432，查詢 departments 並依 005_application_writes 與 006_submission_replay 取得正式寫入及重送查詢所需權限；建立表格及授權使用初始化帳號 admissions，不由網站執行。
- postgres_data 保存資料庫；uploads 保存附件；data_protection 保存 ASP.NET Core 資料保護金鑰。
- Storage__UploadPath 已設定為 /app/data/uploads；正式報名及補件的私有附件保存於 uploads volume，「檢查資料」不永久保存附件。
- docker compose down 保留上述 volumes。不要加 --volumes / -v，除非確定要刪除所有持久化資料。Volume 不是備份。
- .env 不納入版控或映像。環境變數仍可被有 Docker 管理權限的人讀取，此為本機 Demo 設定。
- POSTGRES_USER 在官方映像中是初始化超級使用者，只供初始化與維護；網站日常使用獨立的 admissions_web。未來新增功能所需權限必須逐項設定。
- POSTGRES_PASSWORD 僅在首次初始化空資料 volume 時設定密碼。修改 .env 不會變更既有資料庫密碼，需同步變更資料庫帳號密碼。
- PostgreSQL 使用固定主版本 18，其 volume 掛載於 /var/lib/postgresql；未來升級主版本需另外安排資料遷移。
- 正式對外部署前需完成帳號授權、HTTPS、備份及資料庫權限設定。
