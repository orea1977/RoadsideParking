import { Component, ComponentType, ErrorInfo, PropsWithChildren, ReactNode } from "react";
import { getModule } from "cs2/modding";

/*
 * Note: types/ui.d.ts declares InfoSection / InfoRow in cs2/ui, but the game's runtime cs2/ui does not export them
 * (only Button, Dropdown, Panel, Tooltip, etc.). Importing them directly gives undefined, React throws,
 * and the whole game UI disappears. So they are taken from the game's own modules instead.
 */

const INFO_SECTION_MODULE =
    "game-ui/game/components/selected-info-panel/shared-components/info-section/info-section.tsx";
const INFO_ROW_MODULE =
    "game-ui/game/components/selected-info-panel/shared-components/info-row/info-row.tsx";

export interface InfoSectionProps {
    focusKey?: unknown;
    tooltip?: ReactNode;
    disableFocus?: boolean;
    className?: string;
}

export interface InfoRowProps {
    icon?: string;
    left?: ReactNode;
    center?: ReactNode;
    right?: ReactNode;
    tooltip?: ReactNode;
    uppercase?: boolean;
    subRow?: boolean;
    disableFocus?: boolean;
    className?: string;
}

const FallbackSection = ({ children }: PropsWithChildren<InfoSectionProps>) => <div>{children}</div>;

const FallbackRow = ({ left, right }: InfoRowProps) => (
    <div style={{ display: "flex", flexDirection: "row", justifyContent: "space-between" }}>
        <div>{left}</div>
        <div>{right}</div>
    </div>
);

const load = <T,>(path: string, name: string, fallback: T): T => {
    try {
        const module = getModule(path, name);
        if (module) return module as T;
    } catch (e) {
        // fall through to the fallback below
    }
    console.warn(`RoadsideParking: ${path} ${name} not found, using fallback`);
    return fallback;
};

export const InfoSection: ComponentType<PropsWithChildren<InfoSectionProps>> =
    load(INFO_SECTION_MODULE, "InfoSection", FallbackSection);

export const InfoRow: ComponentType<InfoRowProps> = load(INFO_ROW_MODULE, "InfoRow", FallbackRow);

/** If our section crashes, only that section disappears instead of the whole game UI. */
export class SafeBoundary extends Component<PropsWithChildren<{}>, { failed: boolean }> {
    state = { failed: false };

    static getDerivedStateFromError() {
        return { failed: true };
    }

    componentDidCatch(error: Error, info: ErrorInfo) {
        console.error("RoadsideParking: section crashed", error, info.componentStack);
    }

    render() {
        return this.state.failed ? null : this.props.children;
    }
}
