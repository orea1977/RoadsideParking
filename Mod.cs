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

        /// <summary>Current settings, read by the systems (null before the mod is loaded).</summary>
        public static RoadsideParkingSetting Setting { get; private set; }

        public void OnLoad(UpdateSystem updateSystem)
        {
            log.Info(nameof(OnLoad));

            if (GameManager.instance.modManager.TryGetExecutableAsset(this, out var asset))
                log.Info($"Current mod asset at {asset.path}");

            // Options page and translations; settings are saved to ModsSettings/RoadsideParking
            Setting = new RoadsideParkingSetting(this);
            Setting.RegisterInOptionsUI();
            var localization = GameManager.instance.localizationManager;
            localization.AddSource("en-US", new Locale(Setting, chinese: false));
            localization.AddSource("zh-HANT", new Locale(Setting, chinese: true));
            localization.AddSource("zh-HANS", new Locale(Setting, chinese: true));
            AssetDatabase.global.LoadSettings(nameof(RoadsideParking), Setting, new RoadsideParkingSetting(this));
            log.Info($"Settings: EvictOnBan={Setting.EvictOnBan}, dynamic {Setting.DynamicLowerTarget}-{Setting.DynamicUpperTarget}%, fee {Setting.DynamicMinFee}-{Setting.DynamicMaxFee}");

            // Applies UI requests: must run before ModificationEnd
            updateSystem.UpdateAt<ParkingRuleEditSystem>(SystemUpdatePhase.Modification1);

            // When a road is split or rebuilt, copy the old segments' rules to the new segments
            updateSystem.UpdateAt<ParkingRuleInheritSystem>(SystemUpdatePhase.Modification1);

            // Dynamic pricing: samples and adjusts fees on simulation time
            updateSystem.UpdateAt<DynamicPricingSystem>(SystemUpdatePhase.GameSimulation);

            // Overrides parking lane data right after the game's ParkingLaneDataSystem
            // (the next system is LanesModifiedSystem, which feeds pathfinding)
            updateSystem.UpdateAfter<ParkingRuleSystem, ParkingLaneDataSystem>(SystemUpdatePhase.ModificationEnd);

            // Global state for the front end (panel language, city statistics)
            updateSystem.UpdateAt<ParkingUISystem>(SystemUpdatePhase.UIUpdate);

            // Road info panel section: updated by SelectedInfoUISystem, so it needs no phase;
            // creating it is enough (OnCreate adds it to the panel)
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
