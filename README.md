# Roadside Parking（路邊停車）

Cities: Skylines II 的路邊停車管理 mod：可以依街道或單一路段、分左右側禁止路邊停車，
設定停車費，或讓停車費依佔用率自動調整。

> **開發中**：功能都已實作並可編譯，但大多還沒在遊戲中完整測試。使用前請先備份存檔。

[English](#english)

## 功能

- **禁止路邊停車**：整條街或單一路段都可以設，左右兩側分開設定。
- **停車費**，每一側可選三種模式：
  - **行政區**：沿用行政區的停車費政策（遊戲原本的行為）
  - **固定**：自己設定費率
  - **動態**：依佔用率自動調整，太滿就漲價、太空就降價，把車流分散到附近較空的街道
- **停車資訊**：顯示每一側的車位數、已停車數與佔用率。
- **單一路段設定**：從路段清單點選一段，只修改該路段，地圖上會標示出來。
- **道路切斷後保留規則**：在路中間接新路、重建道路時，新路段會沿用原本的規則。
- **禁停後移走車輛**（選用）：設為禁停時，已停在那裡的車會移到附近的車位。
- **全城統計**：左上角按鈕開啟統計面板，顯示有規則的街道與路段數、禁停路段數、全城路邊停車佔用率。
- 介面支援英文與繁體中文。

## 使用方式

1. 在遊戲中點選一條道路，資訊面板會多出「路邊停車」區塊。
2. 點左側或右側的狀態按鈕，切換「可停車／禁止停車」。
3. 在「收費」列選擇「行政區／固定／動態」；選「固定」後可用 −/+ 調整費率。
4. 預設套用到整條街。要只改一段，展開區塊底部的「路段」清單並點選該路段；點「整條街」回到整條街設定。
5. 右上角的「清除」按鈕會移除整條街（或目前選取路段）的所有設定。

**左右側**是以街道建造時的方向為準，不一定是畫面上的左右。

### 動態收費怎麼運作

每個遊戲日取樣 8 次佔用率，一天結束時依平均值調整一次：

| 平均佔用率 | 調整 |
|---|---|
| 高於上限（預設 85%） | 漲 ¢5 |
| 介於上下限之間 | 不變 |
| 低於下限（預設 60%） | 降 ¢5 |

費率會限制在設定的最低與最高費率之間。面板上的 ▲▼ 表示上次調整的方向。
這個做法參考現實中的需求導向停車收費（例如舊金山的 SFpark）。

## 設定

在遊戲的「選項 → 路邊停車」：

| 設定 | 預設 | 說明 |
|---|---|---|
| 禁止停車後立即趕走車輛 | 關 | 開啟後，已停的車會移到附近允許停車的車位；關閉時等車主自己開走 |
| 目標佔用率下限／上限 | 60% / 85% | 動態收費的調價門檻 |
| 最低／最高費率 | ¢0 / ¢50 | 動態收費的費率範圍 |
| 資訊面板語言 | 跟隨遊戲 | 可指定 English 或繁體中文 |
| 移除所有規則 | — | 移除這座城市所有規則，**移除 mod 前請先按這個並存檔** |

## 遊戲機制說明

以下是從遊戲程式確認過的行為：

- 停車費是**每次停車收一次**，從家戶轉給城市，記入「停車費」收入。只有私家車付費。
- 費率越高，駕駛越傾向改停別處，所以調整費率可以分散停車需求。
- 遊戲中路邊停車格是獨立的停車道，禁止停車**不會增加行車道容量**。
- 貨車與送貨車直接開到建築物裝卸貨，不使用路邊停車位。

## 已知限制

- 點選道路時，遊戲選到的是整條街，所以單一路段要從面板的路段清單點選。
- 規則繼承是比對新舊路段的位置；若移動節點使道路偏離原位超過 2 公尺，新路段不會繼承規則。
- 動態收費的取樣累計不存檔，讀檔後最多延後一個遊戲日才調價。
- 移除 mod 前沒有先清除規則的話，讀檔是否正常尚未測試。

## 從原始碼建置

需要：

- Cities: Skylines II 官方模組工具鏈（設定好 `CSII_TOOLPATH` 等環境變數）
- .NET SDK
- Node.js（建置前端 UI 用）

```powershell
$env:DOTNET_ROLL_FORWARD="Major"
dotnet build
```

建置會自動：

1. 編譯 C#，部署到 `%USERPROFILE%\AppData\LocalLow\Colossal Order\Cities Skylines II\Mods\RoadsideParking`
2. 在 `UI/` 執行 `npm install`（第一次）與 `npm run build`

只改 UI 時，可以在 `UI/` 直接執行 `npm run build`。發布用 `dotnet build -c Release`。

### 專案結構

| 路徑 | 內容 |
|---|---|
| `Components/ParkingRule.cs` | 存在道路路段上的規則（禁停、收費模式、費率），會寫進存檔 |
| `Systems/ParkingRuleSystem.cs` | 在原版重算停車資料後套用規則 |
| `Systems/ParkingRuleEditSystem.cs` | 套用 UI 的修改、移走車輛 |
| `Systems/ParkingRuleInheritSystem.cs` | 道路切斷後繼承規則 |
| `Systems/DynamicPricingSystem.cs` | 動態收費 |
| `Systems/ParkingRuleSection.cs` | 道路資訊面板的區塊 |
| `Systems/ParkingUISystem.cs` | 面板語言與全城統計 |
| `UI/src/` | 前端 React 元件 |
| `docs/` | 設計文件 |

開發細節與已確認的遊戲內部機制記錄在 [CLAUDE.md](CLAUDE.md)。

---

## English

A roadside parking management mod for Cities: Skylines II.

> **Work in progress**: all features are implemented and build, but most have not been fully tested in game yet.
> Back up your saves before using it.

### Features

- **Ban roadside parking** per street or per segment, separately for the left and right side.
- **Parking fees** with three modes per side: **District** (the game's district policy), **Fixed** (set it yourself),
  or **Dynamic** (adjusted automatically by occupancy).
- **Parking info**: spaces, parked cars and occupancy for each side.
- **Per-segment editing**: pick a segment from the list in the panel; it is highlighted on the map.
- **Rules survive road splits**: when a road is split or rebuilt, the new segments keep the old rules.
- **Move parked cars when banning** (optional).
- **City statistics** panel from a button in the top-left corner.
- English and Traditional Chinese UI.

### How to use

Select a road. The info panel gets a **Roadside parking** section where you can toggle parking per side,
choose the pricing mode and set the fee. Changes apply to the whole street unless you pick a single segment
from the **Segments** list. Left and right follow the direction the street was built in.

**Dynamic pricing** samples occupancy 8 times per game day. Once a day the fee goes up by 5 if the average is
above the upper target (default 85%), or down by 5 if it is below the lower target (default 60%), within the
minimum and maximum fee set in the mod options.

### Before uninstalling

Use **Options → Roadside Parking → Remove all rules** and save your city before removing the mod.

### Building

Requires the official CS2 modding toolchain, the .NET SDK and Node.js.

```powershell
$env:DOTNET_ROLL_FORWARD="Major"
dotnet build
```

The build compiles the mod, builds the UI in `UI/` and deploys both to your local Mods folder.
