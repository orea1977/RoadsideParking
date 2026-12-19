using Colossal.IO.AssetDatabase;
using Colossal.Logging;
using Game;
using Game.Modding;
using Game.Pathfind;
using Game.SceneFlow;
using RoadsideParking.Systems;

namespace RoadsideParking
{
    public class Mod : IMod
    {
        public static ILog log = LogManager.GetLogger($"{nameof(RoadsideParking)}.{nameof(Mod)}").SetShowsErrorsInUI(false);

        /// <summary>目前的設定，供各系統讀取（mod 載入前為 null）。</summary>
        public static Setting Setting { get; private set; }

        public void OnLoad(UpdateSystem updateSystem)
        {
            log.Info(nameof(OnLoad));

            if (GameManager.instance.modManager.TryGetExecutableAsset(this, out var asset))
                log.Info($"Current mod asset at {asset.path}");

            // 設定頁與翻譯；設定會存到 ModsSettings/RoadsideParking
            Setting = new Setting(this);
            Setting.RegisterInOptionsUI();
            var localization = GameManager.instance.localizationManager;
            localization.AddSource("en-US", new Locale(Setting, chinese: false));
            localization.AddSource("zh-HANT", new Locale(Setting, chinese: true));
            localization.AddSource("zh-HANS", new Locale(Setting, chinese: true));
            AssetDatabase.global.LoadSettings(nameof(RoadsideParking), Setting, new Setting(this));

            // 接收 UI 請求：要在 ModificationEnd 之前套用
            updateSystem.UpdateAt<ParkingRuleEditSystem>(SystemUpdatePhase.Modification1);

            // 道路被切斷、重建時，把舊路段的規則複製到新路段
            updateSystem.UpdateAt<ParkingRuleInheritSystem>(SystemUpdatePhase.Modification1);

            // 動態收費：跟著模擬時間取樣與調價
            updateSystem.UpdateAt<DynamicPricingSystem>(SystemUpdatePhase.GameSimulation);

            // 覆蓋停車道資料：緊接在原版 ParkingLaneDataSystem 之後
            // （原版下一個就是 LanesModifiedSystem，負責送進尋路）
            updateSystem.UpdateAfter<ParkingRuleSystem, ParkingLaneDataSystem>(SystemUpdatePhase.ModificationEnd);

            // 前端全域狀態（面板語言）
            updateSystem.UpdateAt<ParkingUISystem>(SystemUpdatePhase.UIUpdate);

            // 道路資訊面板的區塊：由 SelectedInfoUISystem 驅動更新，不需要排進 phase，
            // 只要建立出來（OnCreate 會把自己加進面板）
            updateSystem.World.GetOrCreateSystemManaged<ParkingRuleSection>();
        }

        public void OnDispose()
        {
            log.Info(nameof(OnDispose));
            if (Setting != null)
            {
                Setting.UnregisterInOptionsUI();
                Setting = null;
            }
        }
    }
}
