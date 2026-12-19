import { Component, ComponentType, ErrorInfo, PropsWithChildren, ReactNode } from "react";
import { getModule } from "cs2/modding";

/*
 * 注意：types/ui.d.ts 宣告了 cs2/ui 的 InfoSection / InfoRow，但遊戲執行時的 cs2/ui 並沒有匯出它們
 * （實際只有 Button、Dropdown、Panel、Tooltip… 等）。直接 import 會拿到 undefined，
 * React 拋錯後整個遊戲 UI 都會消失。所以改從遊戲自己的模組取得。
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
        // 落到下面的 fallback
    }
    console.warn(`RoadsideParking: ${path} ${name} not found, using fallback`);
    return fallback;
};

export const InfoSection: ComponentType<PropsWithChildren<InfoSectionProps>> =
    load(INFO_SECTION_MODULE, "InfoSection", FallbackSection);

export const InfoRow: ComponentType<InfoRowProps> = load(INFO_ROW_MODULE, "InfoRow", FallbackRow);

/** 我們的區塊出錯時只讓這個區塊消失，不要拖垮整個遊戲 UI。 */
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
