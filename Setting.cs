using System.Collections.Generic;
using Colossal;
using Colossal.IO.AssetDatabase;
using Game.Modding;
using Game.Settings;
using Game.UI;
using RoadsideParking.Systems;
using Unity.Entities;

namespace RoadsideParking
{
    public enum PanelLanguage
    {
        /// <summary>Same as the game language</summary>
        Game = 0,
        English = 1,
        TraditionalChinese = 2,
    }

    /// <summary>How often dynamic pricing adjusts fees. The value is the period in game hours (a multiple of the 3-hour sampling interval).</summary>
    public enum DynamicPeriod
    {
        Hours3 = 3,
        Hours6 = 6,
        Hours12 = 12,
        Hours24 = 24,
    }

    /// <summary>
    /// Mod options page. Rules are edited in the road info panel (<see cref="ParkingRuleSection"/>).
    /// The class name must be unique across all mods: Setting.ApplyAndSave saves by GetType().Name and the game writes the
    /// first registered setting with that name, so a class called "Setting" (as in the official template) may never be saved.
    /// </summary>
    [FileLocation("ModsSettings/" + nameof(RoadsideParking) + "/" + nameof(RoadsideParking))]
    [SettingsUIGroupOrder(kBehaviorGroup, kDynamicGroup, kInterfaceGroup, kCleanupGroup)]
    [SettingsUIShowGroupName(kBehaviorGroup, kDynamicGroup, kInterfaceGroup, kCleanupGroup)]
    public class RoadsideParkingSetting : ModSetting
    {
        public const string kSection = "Main";
        public const string kBehaviorGroup = "Behavior";
        public const string kDynamicGroup = "Dynamic";
        public const string kInterfaceGroup = "Interface";
        public const string kCleanupGroup = "Cleanup";

        public RoadsideParkingSetting(IMod mod) : base(mod)
        {
            SetDefaults();
        }

        /// <summary>When parking is banned, move cars already parked there to nearby spaces (the game's default is to wait until they leave).</summary>
        [SettingsUISection(kSection, kBehaviorGroup)]
        public bool EvictOnBan { get; set; }

        /// <summary>Dynamic pricing: lower the fee when average occupancy (%) is below this.</summary>
        [SettingsUISlider(min = 0, max = 100, step = 5, unit = Unit.kPercentage)]
        [SettingsUISection(kSection, kDynamicGroup)]
        public int DynamicLowerTarget { get; set; }

        /// <summary>Dynamic pricing: raise the fee when average occupancy (%) is above this.</summary>
        [SettingsUISlider(min = 0, max = 100, step = 5, unit = Unit.kPercentage)]
        [SettingsUISection(kSection, kDynamicGroup)]
        public int DynamicUpperTarget { get; set; }

        /// <summary>Dynamic pricing: how often fees are adjusted, based on the occupancy sampled during that period only.</summary>
        [SettingsUISection(kSection, kDynamicGroup)]
        public DynamicPeriod DynamicPeriod { get; set; }

        /// <summary>Dynamic pricing: amount the fee goes up or down per adjustment.</summary>
        [SettingsUISlider(min = 1, max = 50, step = 1, unit = Unit.kMoney)]
        [SettingsUISection(kSection, kDynamicGroup)]
        public int DynamicStep { get; set; }

        [SettingsUISlider(min = 0, max = 200, step = 5, unit = Unit.kMoney)]
        [SettingsUISection(kSection, kDynamicGroup)]
        public int DynamicMinFee { get; set; }

        [SettingsUISlider(min = 5, max = 500, step = 5, unit = Unit.kMoney)]
        [SettingsUISection(kSection, kDynamicGroup)]
        public int DynamicMaxFee { get; set; }

        /// <summary>Language of the Roadside parking section in the road info panel.</summary>
        [SettingsUISection(kSection, kInterfaceGroup)]
        public PanelLanguage PanelLanguage { get; set; }

        [SettingsUIButton]
        [SettingsUIConfirmation]
        [SettingsUISection(kSection, kCleanupGroup)]
        public bool RemoveAll
        {
            set
            {
                World.DefaultGameObjectInjectionWorld?.GetExistingSystemManaged<ParkingRuleEditSystem>()?.RequestRemoveAll();
                Mod.log.Info("Requested: remove all rules");
            }
        }

        public override void SetDefaults()
        {
            EvictOnBan = false;
            PanelLanguage = PanelLanguage.Game;
            DynamicLowerTarget = 60;
            DynamicUpperTarget = 85;
            DynamicStep = 5;
            DynamicPeriod = DynamicPeriod.Hours6;
            DynamicMinFee = 0;
            DynamicMaxFee = 50;
        }
    }

    /// <summary>
    /// Translations for the options page and for the panels when they follow the game language. Panel string ids are "RoadsideParking.*".
    /// UI/src/mods/texts.ts holds the same texts for when the player picks a language; keep both in sync.
    /// </summary>
    public class Locale : IDictionarySource
    {
        private readonly RoadsideParkingSetting m_Setting;
        private readonly bool m_Chinese;

        public Locale(RoadsideParkingSetting setting, bool chinese)
        {
            m_Setting = setting;
            m_Chinese = chinese;
        }

        private string T(string en, string zh) => m_Chinese ? zh : en;

        public IEnumerable<KeyValuePair<string, string>> ReadEntries(IList<IDictionaryEntryError> errors, Dictionary<string, int> indexCounts)
        {
            return new Dictionary<string, string>
            {
                // Options page
                { m_Setting.GetSettingsLocaleID(), T("Roadside Parking", "路邊停車") },
                { m_Setting.GetOptionTabLocaleID(RoadsideParkingSetting.kSection), T("General", "一般") },
                { m_Setting.GetOptionGroupLocaleID(RoadsideParkingSetting.kBehaviorGroup), T("Behavior", "行為") },
                { m_Setting.GetOptionGroupLocaleID(RoadsideParkingSetting.kDynamicGroup), T("Dynamic pricing", "動態收費") },
                { m_Setting.GetOptionGroupLocaleID(RoadsideParkingSetting.kInterfaceGroup), T("Interface", "介面") },
                { m_Setting.GetOptionGroupLocaleID(RoadsideParkingSetting.kCleanupGroup), T("Cleanup", "清理") },

                { m_Setting.GetOptionLabelLocaleID(nameof(RoadsideParkingSetting.EvictOnBan)), T("Move parked cars away when parking is banned", "禁止停車後立即趕走車輛") },
                { m_Setting.GetOptionDescLocaleID(nameof(RoadsideParkingSetting.EvictOnBan)),
                    T("When on, cars already parked on a side you ban are moved to the nearest allowed parking space right away. " +
                      "If none is found nearby, the car is put away the same way the game does when a road is demolished. " +
                      "When off (the game's default behavior), parked cars stay until their owners drive away.",
                      "開啟後，設為禁止停車時，已經停在那一側的車會立刻移到附近允許停車的車位；" +
                      "附近找不到車位時，比照遊戲拆除道路時的方式收起車輛。" +
                      "關閉時（遊戲原本的行為），已停的車會等車主自己開走。") },

                { m_Setting.GetOptionLabelLocaleID(nameof(RoadsideParkingSetting.DynamicLowerTarget)), T("Lower target occupancy", "目標佔用率下限") },
                { m_Setting.GetOptionDescLocaleID(nameof(RoadsideParkingSetting.DynamicLowerTarget)),
                    T("Streets using dynamic pricing lower their fee when the average occupancy over the adjustment period is below this value.",
                      "採動態收費的路段，調整週期內的平均佔用率低於此值時調降費率。") },
                { m_Setting.GetOptionLabelLocaleID(nameof(RoadsideParkingSetting.DynamicUpperTarget)), T("Upper target occupancy", "目標佔用率上限") },
                { m_Setting.GetOptionDescLocaleID(nameof(RoadsideParkingSetting.DynamicUpperTarget)),
                    T("Streets using dynamic pricing raise their fee when the average occupancy over the adjustment period reaches this value: " +
                      "by the adjustment amount, plus the amount again for every further 5%. " +
                      "For example, with 80% and ¢5: 80% → +¢5, 85% → +¢10, 90% → +¢15.",
                      "採動態收費的路段，調整週期內的平均佔用率達到此值時調漲費率：漲一次調整金額，之後每多 5% 再加一次。" +
                      "例如設 80%、每次 ¢5：80% 漲 ¢5、85% 漲 ¢10、90% 漲 ¢15。") },
                { m_Setting.GetOptionLabelLocaleID(nameof(RoadsideParkingSetting.DynamicStep)), T("Fee change per adjustment", "每次調整金額") },
                { m_Setting.GetOptionDescLocaleID(nameof(RoadsideParkingSetting.DynamicStep)),
                    T("How much the fee goes down below the lower target, and goes up per 5% band at or above the upper target. " +
                      "Fees are adjusted at the end of each adjustment period.",
                      "低於下限時調降的金額；達到上限時，每 5% 一級調漲的金額。" +
                      "每個調整週期結束時調整一次。") },
                { m_Setting.GetOptionLabelLocaleID(nameof(RoadsideParkingSetting.DynamicPeriod)), T("Adjustment period", "調整週期") },
                { m_Setting.GetOptionDescLocaleID(nameof(RoadsideParkingSetting.DynamicPeriod)),
                    T("How often dynamic pricing adjusts fees. Occupancy is sampled every 3 game hours, and each adjustment only uses " +
                      "the samples taken since the previous one, so a short period follows current demand closely. " +
                      "Samples are not saved: after loading a save, the first adjustment comes after one full period.",
                      "動態收費多久調整一次。每 3 個遊戲小時取樣一次佔用率，每次調整只看上次調整後的取樣，" +
                      "週期越短越貼近當下的需求。取樣不存檔，讀檔後要經過一個完整週期才會第一次調整。") },
                { m_Setting.GetEnumValueLocaleID(DynamicPeriod.Hours3), T("Every 3 hours", "每 3 小時") },
                { m_Setting.GetEnumValueLocaleID(DynamicPeriod.Hours6), T("Every 6 hours", "每 6 小時") },
                { m_Setting.GetEnumValueLocaleID(DynamicPeriod.Hours12), T("Every 12 hours", "每 12 小時") },
                { m_Setting.GetEnumValueLocaleID(DynamicPeriod.Hours24), T("Once a day", "每天一次") },
                { m_Setting.GetOptionLabelLocaleID(nameof(RoadsideParkingSetting.DynamicMinFee)), T("Minimum fee", "最低費率") },
                { m_Setting.GetOptionDescLocaleID(nameof(RoadsideParkingSetting.DynamicMinFee)),
                    T("Dynamic pricing never goes below this fee.", "動態收費不會低於這個費率。") },
                { m_Setting.GetOptionLabelLocaleID(nameof(RoadsideParkingSetting.DynamicMaxFee)), T("Maximum fee", "最高費率") },
                { m_Setting.GetOptionDescLocaleID(nameof(RoadsideParkingSetting.DynamicMaxFee)),
                    T("Dynamic pricing never goes above this fee.", "動態收費不會高於這個費率。") },

                { m_Setting.GetOptionLabelLocaleID(nameof(RoadsideParkingSetting.PanelLanguage)), T("Info panel language", "資訊面板語言") },
                { m_Setting.GetOptionDescLocaleID(nameof(RoadsideParkingSetting.PanelLanguage)),
                    T("Language of the Roadside parking section in the road info panel.",
                      "道路資訊面板中「路邊停車」區塊使用的語言。") },
                { m_Setting.GetEnumValueLocaleID(PanelLanguage.Game), T("Same as game", "跟隨遊戲語言") },
                { m_Setting.GetEnumValueLocaleID(PanelLanguage.English), "English" },
                { m_Setting.GetEnumValueLocaleID(PanelLanguage.TraditionalChinese), "繁體中文" },

                { m_Setting.GetOptionLabelLocaleID(nameof(RoadsideParkingSetting.RemoveAll)), T("Remove all rules", "移除所有規則") },
                { m_Setting.GetOptionDescLocaleID(nameof(RoadsideParkingSetting.RemoveAll)),
                    T("Remove every parking rule from every road in this city. Use this before uninstalling the mod. " +
                      "To change a single street, select it in the game and use the Roadside parking section of its info panel.",
                      "移除這座城市所有道路的停車規則。移除 mod 前請先按這個並存檔。" +
                      "要設定個別街道，請在遊戲中點選道路，在資訊面板的「路邊停車」區塊調整。") },
                { m_Setting.GetOptionWarningLocaleID(nameof(RoadsideParkingSetting.RemoveAll)), T("Remove all roadside parking rules in this city?", "確定要移除這座城市所有的路邊停車規則？") },

                // Info panel and statistics panel (same as UI/src/mods/texts.ts, generated from it)
                { "RoadsideParking.Title", T("Roadside parking", "路邊停車") },
                { "RoadsideParking.Left", T("Left side", "左側") },
                { "RoadsideParking.Right", T("Right side", "右側") },
                { "RoadsideParking.Allowed", T("Allowed", "可停車") },
                { "RoadsideParking.Banned", T("No parking", "禁止停車") },
                { "RoadsideParking.Mixed", T("Mixed", "部分禁停") },
                { "RoadsideParking.Occupancy", T("Parked", "停車") },
                { "RoadsideParking.OccupancyValue", T("{0} / {1} spaces ({2}%)", "車位 {1}／已停 {0}（{2}%）") },
                { "RoadsideParking.Pricing", T("Pricing", "收費") },
                { "RoadsideParking.Fee", T("Fee", "停車費") },
                { "RoadsideParking.District", T("District", "行政區") },
                { "RoadsideParking.Fixed", T("Fixed", "固定") },
                { "RoadsideParking.Dynamic", T("Dynamic", "動態") },
                { "RoadsideParking.MixedMode", T("Mixed", "混合") },
                { "RoadsideParking.ModeTooltip", T("District: use the district's parking fee policy. Fixed: set the fee yourself. Dynamic: the fee goes up or down based on occupancy at the end of each adjustment period (period, targets and amount are in the mod settings).", "行政區：沿用行政區的停車費政策。固定：自己設定費率。動態：每個調整週期結束時依佔用率調整（週期、目標佔用率與每次調整金額在 mod 設定調整）。") },
                { "RoadsideParking.TrendUp", T("Raised at the last adjustment", "上次調整時漲價") },
                { "RoadsideParking.TrendDown", T("Lowered at the last adjustment", "上次調整時降價") },
                { "RoadsideParking.Clear", T("Reset street", "清除整條街的設定") },
                { "RoadsideParking.ClearSegment", T("Reset segment", "清除此路段的設定") },
                { "RoadsideParking.ToggleTooltip", T("Click to switch. Cars already parked stay until they leave, unless you move them with the button below or turn on the option to move them in the mod settings.", "點一下切換。已經停著的車會等它們自己開走；可以用下方的按鈕移車，或在 mod 設定開啟「禁止停車後立即趕走車輛」。") },
                { "RoadsideParking.StillParked", T("Still parked", "仍有車停放") },
                { "RoadsideParking.Evict", T("Move {0} car(s)", "移走 {0} 台車") },
                { "RoadsideParking.EvictTooltip", T("Move the cars still parked here to the nearest space where parking is allowed. If none is found nearby, the car is put away the same way the game does when a road is demolished.", "把還停在這裡的車移到附近允許停車的車位。附近找不到車位時，比照遊戲拆除道路時的方式收起車輛。") },
                { "RoadsideParking.SideTooltip", T("Left and right follow the direction the street was built in.", "左右是以街道建造時的方向為準，不一定是畫面上的左右。") },
                { "RoadsideParking.Segments", T("Segments", "路段") },
                { "RoadsideParking.SegmentsTooltip", T("Click a segment to change only that segment. It is highlighted on the map.", "點選路段後，設定只套用到該路段，地圖上會標示出來。") },
                { "RoadsideParking.WholeStreet", T("Whole street", "整條街") },
                { "RoadsideParking.SegmentLabel", T("#{0} · {1} m", "#{0} · {1} 公尺") },
                { "RoadsideParking.EditingSegment", T("Editing segment #{0}", "正在設定路段 #{0}") },
                { "RoadsideParking.EditingStreet", T("Applies to all {0} segments of this street.", "套用到整條街的 {0} 個路段。") },
                { "RoadsideParking.StatsButton", T("Roadside parking statistics", "路邊停車統計") },
                { "RoadsideParking.StatsTitle", T("Roadside parking", "路邊停車統計") },
                { "RoadsideParking.StatsRules", T("Parking rules", "停車規則") },
                { "RoadsideParking.StatsStreets", T("Streets with rules", "有規則的街道") },
                { "RoadsideParking.StatsSegments", T("Segments with rules", "有規則的路段") },
                { "RoadsideParking.StatsBanned", T("Segments with no parking", "禁停路段") },
                { "RoadsideParking.StatsFixed", T("Segments with a fixed fee", "固定費率路段") },
                { "RoadsideParking.StatsDynamic", T("Segments with dynamic pricing", "動態收費路段") },
                { "RoadsideParking.StatsCity", T("Whole city", "全城") },
                { "RoadsideParking.StatsLanes", T("Roadside parking lanes", "路邊停車道") },
                { "RoadsideParking.StatsLanesValue", T("{0} ({1} no parking)", "{0} 條（{1} 條禁停）") },
                { "RoadsideParking.StatsOccupancy", T("Parked", "停車") },
            };
        }

        public void Unload()
        {
        }
    }
}
