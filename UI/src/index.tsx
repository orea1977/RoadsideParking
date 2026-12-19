import { ModRegistrar } from "cs2/modding";
import { ParkingRuleSection } from "mods/parking-rule-section";
import { SafeBoundary } from "mods/game-components";
import { StatsButton } from "mods/stats-panel";

// 資訊面板依 C# 區塊的完整型別名稱（JSON 的 __Type）找對應的元件
const SECTIONS_MODULE =
    "game-ui/game/components/selected-info-panel/selected-info-sections/selected-info-sections.tsx";
const SECTION_TYPE = "RoadsideParking.Systems.ParkingRuleSection";

const register: ModRegistrar = (moduleRegistry) => {
    moduleRegistry.extend(SECTIONS_MODULE, "selectedInfoSectionComponents", ((components: any) => {
        components[SECTION_TYPE] = (props: any) => (
            <SafeBoundary>
                <ParkingRuleSection {...props} />
            </SafeBoundary>
        );
        return components;
    }) as any);

    // 左上角工具列：全城統計
    moduleRegistry.append("GameTopLeft", () => (
        <SafeBoundary>
            <StatsButton />
        </SafeBoundary>
    ));
};

export default register;
