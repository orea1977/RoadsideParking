import { useEffect, useState } from "react";
import { bindValue, trigger, useValue } from "cs2/api";
import { FloatingButton, Panel, Portal } from "cs2/ui";
import { format, useText } from "mods/texts";
import styles from "./stats-panel.module.scss";

const GROUP = "roadsideParking";
const ICON = "Media/Game/Icons/Parking.svg";

interface Stats {
    streets: number;
    segments: number;
    bannedSegments: number;
    fixedSegments: number;
    dynamicSegments: number;
    roadLanes: number;
    bannedLanes: number;
    slots: number;
    parked: number;
}

const EMPTY: Stats = {
    streets: 0, segments: 0, bannedSegments: 0, fixedSegments: 0, dynamicSegments: 0,
    roadLanes: 0, bannedLanes: 0, slots: 0, parked: 0,
};

const stats$ = bindValue<Stats>(GROUP, "stats", EMPTY);

const Row = ({ label, value }: { label: string; value: string | number }) => (
    <div className={styles.row}>
        <span>{label}</span>
        <span className={styles.value}>{value}</span>
    </div>
);

const StatsContent = () => {
    const t = useText();
    const stats = useValue(stats$) ?? EMPTY;
    const percent = stats.slots > 0 ? Math.min(100, Math.round((stats.parked / stats.slots) * 100)) : 0;

    return (
        <>
            <div className={styles.group}>{t("StatsRules")}</div>
            <Row label={t("StatsStreets")} value={stats.streets} />
            <Row label={t("StatsSegments")} value={stats.segments} />
            <Row label={t("StatsBanned")} value={stats.bannedSegments} />
            <Row label={t("StatsFixed")} value={stats.fixedSegments} />
            <Row label={t("StatsDynamic")} value={stats.dynamicSegments} />
            <div className={styles.group}>{t("StatsCity")}</div>
            <Row label={t("StatsLanes")} value={format(t("StatsLanesValue"), stats.roadLanes, stats.bannedLanes)} />
            <Row label={t("StatsOccupancy")} value={format(t("OccupancyValue"), stats.parked, stats.slots, percent)} />
        </>
    );
};

/** Button in the top-left toolbar that opens the city statistics panel. */
export const StatsButton = () => {
    const t = useText();
    const [open, setOpen] = useState(false);

    // C# only computes statistics while the panel is open
    useEffect(() => {
        trigger(GROUP, "setStatsOpen", open);
    }, [open]);
    useEffect(() => () => trigger(GROUP, "setStatsOpen", false), []);

    return (
        <>
            <FloatingButton src={ICON} selected={open} tooltipLabel={t("StatsButton")} onSelect={() => setOpen(!open)} />
            {open && (
                <Portal>
                    <Panel className={styles.panel} header={t("StatsTitle")} onClose={() => setOpen(false)}>
                        <StatsContent />
                    </Panel>
                </Portal>
            )}
        </>
    );
};
