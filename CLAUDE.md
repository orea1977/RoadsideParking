# RoadsideParking — Cities: Skylines II 路邊停車管理 mod

從 claude.ai 對話「尋找禁止停車設定mod」移交過來。可編譯並部署（2026-12-19，0 錯誤 0 警告）。遊戲內部分實測中：已修正資訊面板讓整個 UI 消失的問題，其餘功能待確認。

## 目標功能
1. 依路段（可分左右側）禁止路邊停車
2. 沒禁停的路段可依路段調整停車費
3. ~~時段性開放~~ — 放棄（2026-12-19）：遊戲中停車格是獨立的停車道，禁停不會多出行車道，
   現實中「尖峰禁停增加車道容量」的效果做不到；加上大量路段同時切換會造成尋路更新卡頓。
   依時段管理停車需求的用途改由「依佔用率動態收費」處理。

現有 mod「Parking Control」（Paradox Mods 155806）已有基本禁停，但沒有依路段收費與時段開放。

## 已確認的原版機制（反編譯 Game.dll 得知）
- 路邊停車位 = 道路 edge 的 `SubLane` buffer 中帶 `Game.Net.ParkingLane` 的 entity。
- `Game.Pathfind.ParkingLaneDataSystem` 負責重算停車費與 `ParkingDisabled` 旗標，
  跑在 `SystemUpdatePhase.ModificationEnd`，下一個是 `LanesModifiedSystem`（送進尋路）。
  它每次重算都會先清掉 `ParkingDisabled`，所以我們只需「加上」規則。
- `FixParkingLocationSystem`：禁停**不會驅離**已停車輛（原地放回時 `ignoreDisabled: false`），只阻止新車停入。
  → 預設沿用原版語意，不強制驅離；設定頁可開啟「禁止停車後立即趕走車輛」（見下方「趕車」）。
- 收費（2026-12-19 查 IL）：`PersonalCarAISystem.PersonalCarTickJob.StartDisembarking` 在私家車停進 `ParkingLane`
  且 `m_ParkingFee > 0` 時，若駕駛是有 `HouseholdMember` 的居民，就送出 `MoneyTransfer`（家戶 → 城市，金額 = 費率）
  與 `ServiceFeeSystem.FeeEvent`（`PlayerResource.Parking`，記入「停車費」收入）。**每次停車收一次，不是按時計費**；
  貨車、公務車等非私家車不付費。路邊停車道與建築停車場同一套流程，所以我們改的 `m_ParkingFee` 會真的收到錢。
- 貨車、送貨車不使用路邊停車位，直接開到建築物的出入點（`TransportCarAISystem` 等）→「卸貨專用格」沒有意義（2026-12-19 討論後放棄）。
  `ParkingLaneFlags.SpecialVehicles` 不是 `ParkingLaneDataSystem` 設定的（那裡的 65536 是 `ConnectionLaneFlags`），
  推測在 `LaneSystem` 建立車道時依 prefab/建築決定，用於服務建築的專用車位（未細查）。
- 費率也影響尋路：`PathUtils.GetParkingSpaceSpecification` 把 `m_ParkingFee` 乘上 `PathfindCarData.m_ParkingCost` 的金錢權重
  加進停車位成本，費率高的路段駕駛會傾向改停別處。
- 玩家改設定時只對停車道加 `PathfindUpdated`，**不要加 `Updated`**（會觸發 FixParkingLocationSystem 等一大串系統）。

## 趕車（設定 `EvictOnBan`，2026-12-19 實作，未實測）
- 原版 `FixParkingLocationSystem`（`Modification5`）處理帶 `Game.Vehicles.FixParkingLocation(m_ChangeLane, m_ResetLocation)` 的車輛：
  若 `ParkedCar.m_Lane` 仍是停車道，先呼叫 `LaneIterator.TryFindParkingSpace(lane, curve, ignoreDisabled: false, ...)` **原地放回且不看禁停**；
  失敗才在附近搜尋（`ignoreDisabled: true`，會跳過 `ParkingDisabled`），再找不到則在車主家附近找，最後 `RemoveCarKeeper` + `Unspawned`（與拆路時相同）。
  `m_ResetLocation` 必須是車輛本身，否則會被當成「重設到某處」並解除車主關聯；`m_ChangeLane` 的 `LaneObject` 會移除這台車。
- 做法（`ParkingRuleEditSystem.EvictParkedCars`）：對禁停車道 `LaneObject` 中的 `ParkedCar`，把 `m_Lane` 設為 `Entity.Null`
  （跳過原地放回），加上 `FixParkingLocation(原車道, 車輛本身)`，並對車道加 `PathfindUpdated` 讓空位重算。
- **必須晚一幀**：`ParkingDisabled` 在 `ModificationEnd` 才寫入，比 `Modification5` 晚；同一幀趕車會被放回同一個禁停車位。
  所以 `ApplyRule` 只把路段放進 `m_EvictNextFrame`，下一幀的 `OnUpdate` 開頭才處理。

## 架構
- `Components/ParkingRule.cs`：掛在道路 edge，存左右禁停旗標（`BanLeft/BanRight`）、動態收費旗標（`DynamicLeft/DynamicRight`）與費率；
  費率 `ushort.MaxValue` = 沿用原版（行政區）。動態收費時費率欄位存「目前算出的費率」，所以 `ParkingRuleSystem` 不必區分。
  `default(ParkingRule)` 費率為 0（免費），新規則要從 `ParkingRule.Default` 開始。實作 ISerializable，含版本號（仍為 1：
  動態旗標用的是同一個 byte 裡沒用到的位元，舊版 mod 讀到會忽略，不需升版）。
- `Systems/ParkingRuleSystem.cs`：排在 `ParkingLaneDataSystem` 之後覆蓋 ParkingLane 資料（Burst IJobChunk）。
- `Systems/ParkingRuleEditSystem.cs`：在 `Modification1` 接收 UI 請求（`RequestSetRule` / `RequestRemoveAll`），套用後標記 `PathfindUpdated`。
  動態收費改價走 `RequestDynamicFee` 延後佇列，每幀最多 64 筆，套用時只在該側仍是動態收費才改（不蓋掉玩家剛做的修改）。
- `Systems/ParkingRuleInheritSystem.cs`（`Modification1`）：道路切斷／重建時繼承規則。同一幀找 `Created` 的新路段與
  帶 `ParkingRule` 的 `Deleted` 舊路段，新路段在 1/4、1/2、3/4 處的點都在同一條舊路段中心線 2 公尺內才算來源，
  切線方向相反時左右對調（`ParkingRule.Swapped`）。**未實測**：假設工具在 ApplyTool phase 同一幀加上 Created/Deleted。
- `Systems/DynamicPricingSystem.cs`（`GameSimulation`，`GetUpdateInterval` = `kTicksPerDay / 8`）：每遊戲日取樣 8 次
  動態收費路段各側的佔用率，第 8 次後依平均調價（高於上限 +5、低於下限 −5，夾在最低/最高費率），取樣不存檔。
  上次調整方向（`GetLastChange`）只存在記憶體，給面板顯示 ▲▼。
- `Systems/ParkingStats.cs`：停車道車位數（`NetUtils.GetParkingSlotCount`；`m_SlotInterval` 為 0 時原版會除以 0，
  改用車道長度 ÷ 6 公尺估算）與已停車數（`LaneObject` 中 `ParkedCar.m_Lane == 該車道`）。面板、動態收費、統計共用。
- `Systems/ParkingUISystem.cs`：`UIUpdate` phase 的 `UISystemBase`。binding：`language`、`stats`（`RawValueBinding`，
  只在統計面板開著時每 60 幀計算）、觸發 `setStatsOpen(bool)`；每幀呼叫 `ParkingRuleSection.ValidateHighlight` 清掉過期的路段高亮。
- `Mod.cs`：照官方範本結構，註冊系統、建立資訊面板區塊、設定頁與翻譯；`Mod.Setting` 為靜態設定，
  用 `AssetDatabase.global.LoadSettings` 存到 `ModsSettings/RoadsideParking`（`Setting` 類別有 `[FileLocation]`）。

## 已驗證（編譯 + IL 檢查，2026-12-19）
1. `UpdateSystem.UpdateAfter<SystemType, OtherType>(phase)` 雙泛型多載存在，第一個泛型是要註冊的系統、第二個是參照系統（呼叫 `Register(int, system, other, phase)`）。Mod.cs 用法正確。
2. `ISerializable` 的 `Serialize<TWriter>/Deserialize<TReader>` 簽名符合（編譯通過）。
3. 存檔：`Colossal.Serialization.Entities.ComponentSerializerLibrary.Initialize` 掃描 `TypeManager` 全部型別，
   凡實作 `ISerializable` 就建立 `ComponentDataSerializer<T>`；非 Game.dll 的型別（即 mod 的）另外回傳，
   `Game.Serialization.SerializerSystem.CreateQuery` 會把它們加進存檔查詢的 `Any`。→ `ParkingRule` 會自動存檔。
   **仍需遊戲內實測**：存檔→讀檔確認規則還在；以及移除 mod 後讀檔是否正常（推測由 `ObsoleteComponentSerializer` 略過未知型別，未確認）。

## IL 檢查方法
沒有 ilspycmd 時，可用模組工具鏈內附的 Cecil：在 PowerShell 用
`[Reflection.Assembly]::Load([IO.File]::ReadAllBytes(".../com.unity.burst@1.8.23/Unity.Burst.CodeGen/Unity.Burst.Cecil.dll"))`
載入（`Add-Type -Path` 會因檔案封鎖失敗），再 `[Mono.Cecil.ModuleDefinition]::ReadModule(Game.dll)` 傾印方法 IL。

## 已知限制
- 規則繼承用幾何比對，新路段若和舊路段偏離超過 2 公尺（例如大幅移動節點）就不會繼承。
- 動態收費的取樣累計不存檔，讀檔後最多延後一個遊戲日才調價。

## 道路資訊面板 UI（2026-12-19 實作，未實測）
- **在遊戲中點道路選到的是整條街（`Game.Net.Aggregate`），不是單一路段**（原版 `RoadSection` 也是讀 `AggregateElement`）。
  面板預設一次套用到整條街；區塊底部的「路段」清單可點選單一路段（`selectSegment(index)`，−1 = 整條街），
  之後的設定只套用到該路段，換街道時自動回到整條街。選取的路段用 `Game.Tools.Highlighted` + `BatchesUpdated`
  （經 `EndFrameBarrier`，做法同原版 `TransportationOverviewUISystem.ToggleHighlight`）在地圖上標示，**未實測是否看得到**。
- 左右以「整條街方向」換算：沿 `AggregateElement` 順序比對相鄰路段的 `Edge.m_Start/m_End`，方向相反的路段左右對調（`ParkingRuleSection.IsReversed`）。
- C#：`Systems/ParkingRuleSection.cs` 繼承 `InfoSectionBase`，`OnCreate` 時 `m_InfoUISystem.AddMiddleSection(this)`；
  在 `Mod.OnLoad` 用 `World.GetOrCreateSystemManaged` 建立即可，不排 phase（由 `SelectedInfoUISystem.UpdateSections` 驅動）。
  JSON：`left`/`right` 各含 `lanes, ban(0/1/2 = 無/部分/全部), mode(0 行政區/1 固定/2 動態/3 混合), feeMin, feeMax, slots, parked, trend`，
  加上 `selected` 與 `segments`（陣列，每項 `length, left, right`）。
  觸發（group `roadsideParking`）：`setBan(side, bool)`、`setFee(side, fee)`（改為固定費率；fee < 0 = 行政區）、
  `setMode(side, mode)`（切到固定／動態時從目前實際費率開始）、`selectSegment(index)`、`clear()`；side 0 = 左、1 = 右、2 = 兩側。
  規則下一幀才套用，所以觸發後用 `OnPreUpdate` 連續幾幀 `RequestUpdate`；另外每 30 幀自動刷新停車數。
- 前端：`UI/`（從官方 `npx-create-csii-ui-mod` 範本複製），`src/index.tsx` 用
  `moduleRegistry.extend("game-ui/game/components/selected-info-panel/selected-info-sections/selected-info-sections.tsx", "selectedInfoSectionComponents", ...)`
  以 C# 型別全名 `RoadsideParking.Systems.ParkingRuleSection` 當 key 註冊元件（面板依 JSON `__Type` 找元件）。
  **`types/ui.d.ts` 宣告的 `InfoSection`/`InfoRow` 在執行時的 `cs2/ui` 並不存在**（實際只匯出 Button、Dropdown、Panel、Tooltip 等），
  直接 import 會是 undefined → React #130，整個遊戲 UI 消失、Esc 也失效（2026-12-19 實測踩到）。
  改在 `UI/src/mods/game-components.tsx` 用 `getModule("game-ui/.../info-section/info-section.tsx", "InfoSection")` 取得，並用 `SafeBoundary` 錯誤邊界包住區塊。
  新增 import 前，先在遊戲的 `Cities2_Data/Content/Game/UI/index.js` 搜尋 `n.d(c,{...})` 確認實際匯出。錯誤看 `Logs/UI.log`。`cs2/l10n` 的 `LocalizedNumber` 型別宣告和 interface 撞名不能用，金額自行格式化為 `¢N`。
- 翻譯：`Setting.cs` 的 `Locale` 註冊 en-US / zh-HANT / zh-HANS，面板字串 id 為 `RoadsideParking.*`。
  設定「資訊面板語言」（`PanelLanguage`：跟隨遊戲 / English / 繁體中文）由 `ParkingUISystem` 的 `language` binding 傳到前端，
  指定語言時前端改用 `UI/src/mods/texts.ts` 的字串表。**面板文字改動時，`Setting.cs` 與 `texts.ts` 兩邊要一起改。**
  `Setting.cs` 的面板字串是用腳本從 `texts.ts` 的 EN/ZH 表產生的（字串含 `{0}` 佔位符，由前端 `format()` 代入）。
- 全城統計面板：`UI/src/mods/stats-panel.tsx`，`moduleRegistry.append("GameTopLeft", ...)` 放一個 `FloatingButton`
  （圖示 `Media/Game/Icons/Parking.svg`），點開後用 `Portal` + `Panel` 顯示。**未實測位置與外觀**。
- 設定頁：趕車開關、動態收費參數（目標佔用率上下限 60/85%、最低/最高費率 0/50）、面板語言、「移除所有規則」。
- 費率單位：原版 `GetDistrictParkingFee` 把行政區政策值 `RoundToInt` 後直接存進 `m_ParkingFee`，即遊戲貨幣單位。

## 下一步
- 遊戲內實測：面板是否出現、左右是否與畫面一致、禁停後新車不再停入、費率顯示更新；存檔→讀檔規則還在。
- 實測趕車：開啟設定後禁停，車是否移到附近車位、有無例外（看 `Logs/RoadsideParking.Mod.log` 的 `Evicted` 行）。
- 實測面板語言切換。
- 實測（2026-12-19 新增，皆未進遊戲）：切斷道路後規則是否繼承、停車數與佔用率是否合理、路段清單與地圖高亮、
  收費模式切換、動態收費一天後是否調價（log 有 `Dynamic pricing: adjusting` 行）、左上角統計按鈕與面板。

## 建置
PowerShell：
```
$env:DOTNET_ROLL_FORWARD="Major"
dotnet build
```
發布用 `-c Release`。使用者用 VS Code；追蹤 Game.dll 內部讀寫者需用獨立版 ILSpy（Analyze）。
`RoadsideParking.csproj` 由 BuildingExtraExit 複製改來，已明確設定 `AssemblyName`/`RootNamespace` = `RoadsideParking`。
`Properties/`（PublishConfiguration.xml、PublishProfiles、Thumbnail.png）也從 BuildingExtraExit 複製；縮圖仍是舊 mod 的，發布前要換。
建置後會自動部署到 `%USERPROFILE%\AppData\LocalLow\Colossal Order\Cities Skylines II\Mods\RoadsideParking`。
`dotnet build` 會在 `DeployWIP`（它會先刪掉整個部署資料夾）之後自動執行 `UI/` 的 `npm run build`（`BuildUI` target），
`node_modules` 不存在時先 `npm install`。只改 UI 時可在 `UI/` 直接 `npm run build`。

## 語言
- 所有回覆、處理過程說明、總結都使用繁體中文（台灣用語）
- 程式碼、指令、檔名、API 名稱維持原文
- **程式註解一律用英文**（2026-12-20 起；專案公開在 GitHub）。介面翻譯字串（`Setting.cs` 的 `Locale`、`texts.ts` 的 ZH 表）維持中文。