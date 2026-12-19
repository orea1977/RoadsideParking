import { ModRegistrar } from "cs2/modding";
import { ParkingRuleSection } from "mods/parking-rule-section";
import { SafeBoundary } from "mods/game-components";
import { StatsButton } from "mods/stats-panel";

// The info panel finds components by the C# section's full type name (__Type in the JSON)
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

    // Top-left toolbar: city statistics
    moduleRegistry.append("GameTopLeft", () => (
        <SafeBoundary>
            <StatsButton />
        </SafeBoundary>
    ));
};

export default register;
