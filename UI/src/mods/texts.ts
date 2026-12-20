import { bindValue, useValue } from "cs2/api";
import { useLocalization } from "cs2/l10n";

/*
 * Texts of the info panel and the statistics panel.
 * When following the game language, the translations registered in C# are used (Locale in Setting.cs, ids RoadsideParking.*);
 * when the player picks a language in the mod options, these tables are used instead. Keep both in sync.
 * {0}, {1}... are filled in by format().
 */

const EN = {
    Title: "Roadside parking",
    Left: "Left side",
    Right: "Right side",
    Allowed: "Allowed",
    Banned: "No parking",
    Mixed: "Mixed",
    Occupancy: "Parked",
    OccupancyValue: "{0} / {1} spaces ({2}%)",
    Pricing: "Pricing",
    Fee: "Fee",
    District: "District",
    Fixed: "Fixed",
    Dynamic: "Dynamic",
    MixedMode: "Mixed",
    ModeTooltip:
        "District: use the district's parking fee policy. Fixed: set the fee yourself. " +
        "Dynamic: the fee goes up or down based on occupancy at the end of each adjustment period (period, targets and amount are in the mod settings).",
    TrendUp: "Raised at the last adjustment",
    TrendDown: "Lowered at the last adjustment",
    Clear: "Reset street",
    ClearSegment: "Reset segment",
    ToggleTooltip:
        "Click to switch. Cars already parked stay until they leave, unless you move them with the button below or turn on the option to move them in the mod settings.",
    StillParked: "Still parked",
    Evict: "Move {0} car(s)",
    EvictTooltip:
        "Move the cars still parked here to the nearest space where parking is allowed. " +
        "If none is found nearby, the car is put away the same way the game does when a road is demolished.",
    SideTooltip: "Left and right follow the direction the street was built in.",
    Segments: "Segments",
    SegmentsTooltip: "Click a segment to change only that segment. It is highlighted on the map.",
    WholeStreet: "Whole street",
    SegmentLabel: "#{0} · {1} m",
    EditingSegment: "Editing segment #{0}",
    EditingStreet: "Applies to all {0} segments of this street.",
    StatsButton: "Roadside parking statistics",
    StatsTitle: "Roadside parking",
    StatsRules: "Parking rules",
    StatsStreets: "Streets with rules",
    StatsSegments: "Segments with rules",
    StatsBanned: "Segments with no parking",
    StatsFixed: "Segments with a fixed fee",
    StatsDynamic: "Segments with dynamic pricing",
    StatsCity: "Whole city",
    StatsLanes: "Roadside parking lanes",
    StatsLanesValue: "{0} ({1} no parking)",
    StatsOccupancy: "Parked",
};

export type TextId = keyof typeof EN;

const ZH: Record<TextId, string> = {
    Title: "路邊停車",
    Left: "左側",
    Right: "右側",
    Allowed: "可停車",
    Banned: "禁止停車",
    Mixed: "部分禁停",
    Occupancy: "停車",
    OccupancyValue: "車位 {1}／已停 {0}（{2}%）",
    Pricing: "收費",
    Fee: "停車費",
    District: "行政區",
    Fixed: "固定",
    Dynamic: "動態",
    MixedMode: "混合",
    ModeTooltip:
        "行政區：沿用行政區的停車費政策。固定：自己設定費率。" +
        "動態：每個調整週期結束時依佔用率調整（週期、目標佔用率與每次調整金額在 mod 設定調整）。",
    TrendUp: "上次調整時漲價",
    TrendDown: "上次調整時降價",
    Clear: "清除整條街的設定",
    ClearSegment: "清除此路段的設定",
    ToggleTooltip: "點一下切換。已經停著的車會等它們自己開走；可以用下方的按鈕移車，或在 mod 設定開啟「禁止停車後立即趕走車輛」。",
    StillParked: "仍有車停放",
    Evict: "移走 {0} 台車",
    EvictTooltip: "把還停在這裡的車移到附近允許停車的車位。附近找不到車位時，比照遊戲拆除道路時的方式收起車輛。",
    SideTooltip: "左右是以街道建造時的方向為準，不一定是畫面上的左右。",
    Segments: "路段",
    SegmentsTooltip: "點選路段後，設定只套用到該路段，地圖上會標示出來。",
    WholeStreet: "整條街",
    SegmentLabel: "#{0} · {1} 公尺",
    EditingSegment: "正在設定路段 #{0}",
    EditingStreet: "套用到整條街的 {0} 個路段。",
    StatsButton: "路邊停車統計",
    StatsTitle: "路邊停車統計",
    StatsRules: "停車規則",
    StatsStreets: "有規則的街道",
    StatsSegments: "有規則的路段",
    StatsBanned: "禁停路段",
    StatsFixed: "固定費率路段",
    StatsDynamic: "動態收費路段",
    StatsCity: "全城",
    StatsLanes: "路邊停車道",
    StatsLanesValue: "{0} 條（{1} 條禁停）",
    StatsOccupancy: "停車",
};

/** Matches C# PanelLanguage: 0 = same as game, 1 = English, 2 = Traditional Chinese */
const language$ = bindValue<number>("roadsideParking", "language", 0);

export const format = (text: string, ...args: (string | number)[]) =>
    args.reduce<string>((s, arg, i) => s.split(`{${i}}`).join(String(arg)), text);

export const useText = () => {
    const { translate } = useLocalization();
    const language = useValue(language$);
    return (id: TextId): string => {
        if (language === 1) return EN[id];
        if (language === 2) return ZH[id];
        return translate(`RoadsideParking.${id}`, EN[id]) ?? EN[id];
    };
};
