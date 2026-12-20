import { useState } from "react";
import { trigger } from "cs2/api";
import { Button, Icon } from "cs2/ui";
import { InfoRow, InfoSection } from "mods/game-components";
import { format, useText } from "mods/texts";
import styles from "./parking-rule-section.module.scss";

const GROUP = "roadsideParking";
const LEFT = 0;
const RIGHT = 1;
const MAX_FEE = 999;

const MODE_DISTRICT = 0;
const MODE_FIXED = 1;
const MODE_DYNAMIC = 2;

// The game's own glyphs (arrow characters such as ▴▾ are missing from the game font and show as boxes)
const ICON_EXPAND = "Media/Glyphs/StrokeArrowDown.svg";
const ICON_COLLAPSE = "Media/Glyphs/StrokeArrowUp.svg";

// The game's currency symbol
const formatMoney = (value: number) => `¢${value}`;

/** 0 = none / 1 = some segments / 2 = all segments */
type State = 0 | 1 | 2;

interface Side {
    lanes: number;
    ban: State;
    /** 0 = district, 1 = fixed, 2 = dynamic, 3 = mixed */
    mode: number;
    feeMin: number;
    feeMax: number;
    slots: number;
    parked: number;
    /** Cars still parked on banned lanes */
    bannedParked: number;
    /** Last dynamic pricing adjustment: 1 up, −1 down, 0 unchanged */
    trend: number;
}

interface Segment {
    length: number;
    left: Side;
    right: Side;
}

interface Props {
    left: Side;
    right: Side;
    selected: number;
    segments: Segment[];
}

const percent = (parked: number, slots: number) => (slots > 0 ? Math.min(100, Math.round((parked / slots) * 100)) : 0);

const feeText = (info: Side) =>
    formatMoney(info.feeMin) + (info.feeMax !== info.feeMin ? ` – ${formatMoney(info.feeMax)}` : "");

const SideRows = ({ side, info }: { side: number; info: Side }) => {
    const t = useText();
    const label = side === LEFT ? t("Left") : t("Right");

    const banLabel = info.ban === 2 ? t("Banned") : info.ban === 1 ? t("Mixed") : t("Allowed");
    const banClass = info.ban === 2 ? styles.banned : info.ban === 1 ? styles.mixed : styles.allowed;

    // Banned everywhere -> allow; otherwise (allowed or partly banned) -> ban everywhere
    const toggleBan = () => trigger(GROUP, "setBan", side, info.ban !== 2);
    const setFee = (fee: number) => trigger(GROUP, "setFee", side, Math.max(0, Math.min(MAX_FEE, fee)));
    const setMode = (mode: number) => trigger(GROUP, "setMode", side, mode);

    const modeButton = (mode: number, text: string) => (
        <Button
            variant="flat"
            className={`${styles.mode} ${info.mode === mode ? styles.modeActive : ""}`}
            onSelect={() => setMode(mode)}
        >
            {text}
        </Button>
    );

    const trend =
        info.mode === MODE_DYNAMIC && info.trend !== 0 ? (
            <Icon
                src={info.trend > 0 ? ICON_COLLAPSE : ICON_EXPAND}
                tinted={info.trend > 0 ? "rgb(240, 120, 100)" : "rgb(110, 210, 140)"}
                className={styles.trendIcon}
            />
        ) : null;

    return (
        <>
            <InfoRow
                left={label}
                tooltip={t("SideTooltip")}
                right={
                    <Button
                        variant="flat"
                        className={`${styles.toggle} ${banClass}`}
                        tooltipLabel={t("ToggleTooltip")}
                        onSelect={toggleBan}
                    >
                        {banLabel}
                    </Button>
                }
            />
            {info.ban !== 0 && info.bannedParked > 0 && (
                <InfoRow
                    subRow
                    left={t("StillParked")}
                    tooltip={t("EvictTooltip")}
                    right={
                        <Button variant="flat" className={styles.clear} onSelect={() => trigger(GROUP, "evict", side)}>
                            {format(t("Evict"), info.bannedParked)}
                        </Button>
                    }
                />
            )}
            {info.ban !== 2 && (
                <>
                    <InfoRow
                        subRow
                        left={t("Occupancy")}
                        right={format(t("OccupancyValue"), info.parked, info.slots, percent(info.parked, info.slots))}
                    />
                    <InfoRow
                        subRow
                        left={t("Pricing")}
                        tooltip={t("ModeTooltip")}
                        right={
                            <div className={styles.feeControls}>
                                {modeButton(MODE_DISTRICT, t("District"))}
                                {modeButton(MODE_FIXED, t("Fixed"))}
                                {modeButton(MODE_DYNAMIC, t("Dynamic"))}
                            </div>
                        }
                    />
                    <InfoRow
                        subRow
                        left={t("Fee")}
                        tooltip={
                            info.mode === MODE_DYNAMIC && info.trend !== 0
                                ? info.trend > 0 ? t("TrendUp") : t("TrendDown")
                                : undefined
                        }
                        right={
                            info.mode === MODE_FIXED ? (
                                <div className={styles.feeControls}>
                                    <Button variant="flat" className={styles.step} onSelect={() => setFee(info.feeMin - 1)}>
                                        −
                                    </Button>
                                    <span className={styles.fee}>{feeText(info)}</span>
                                    <Button variant="flat" className={styles.step} onSelect={() => setFee(info.feeMin + 1)}>
                                        +
                                    </Button>
                                </div>
                            ) : (
                                <span className={styles.fee}>
                                    {feeText(info)}
                                    {trend}
                                </span>
                            )
                        }
                    />
                </>
            )}
        </>
    );
};

const sideSummary = (info: Side, t: ReturnType<typeof useText>) => {
    if (info.lanes === 0) return "–";
    if (info.ban === 2) return t("Banned");
    return `${feeText(info)} · ${percent(info.parked, info.slots)}%`;
};

const SegmentList = ({ segments, selected }: { segments: Segment[]; selected: number }) => {
    const t = useText();
    const [open, setOpen] = useState(selected >= 0);
    const select = (index: number) => trigger(GROUP, "selectSegment", index);

    return (
        <>
            <InfoRow
                left={`${t("Segments")} (${segments.length})`}
                tooltip={t("SegmentsTooltip")}
                right={
                    <Button variant="flat" className={`${styles.clear} ${styles.expand}`} onSelect={() => setOpen(!open)}>
                        <Icon src={open ? ICON_COLLAPSE : ICON_EXPAND} tinted className={styles.expandIcon} />
                    </Button>
                }
            />
            {open && (
                <div className={styles.segmentList}>
                    <Button
                        variant="flat"
                        className={`${styles.segment} ${selected < 0 ? styles.segmentActive : ""}`}
                        onSelect={() => select(-1)}
                    >
                        <span>{t("WholeStreet")}</span>
                    </Button>
                    {segments.map((segment, index) => (
                        <Button
                            key={index}
                            variant="flat"
                            className={`${styles.segment} ${selected === index ? styles.segmentActive : ""}`}
                            onSelect={() => select(index)}
                        >
                            <span className={styles.segmentName}>{format(t("SegmentLabel"), index + 1, segment.length)}</span>
                            <span className={styles.segmentSides}>
                                {`${t("Left")} ${sideSummary(segment.left, t)}  ·  ${t("Right")} ${sideSummary(segment.right, t)}`}
                            </span>
                        </Button>
                    ))}
                </div>
            )}
        </>
    );
};

export const ParkingRuleSection = (props: Props) => {
    const t = useText();
    const { left, right, selected } = props;
    const segments = props.segments ?? [];
    if (!left || !right) return null;
    const hasCustom = left.ban !== 0 || right.ban !== 0 || left.mode !== MODE_DISTRICT || right.mode !== MODE_DISTRICT;
    const editingSegment = selected >= 0;

    return (
        <InfoSection disableFocus>
            <InfoRow
                left={t("Title")}
                uppercase
                tooltip={
                    editingSegment ? format(t("EditingSegment"), selected + 1) : format(t("EditingStreet"), segments.length)
                }
                right={
                    hasCustom ? (
                        <Button variant="flat" className={styles.clear} onSelect={() => trigger(GROUP, "clear")}>
                            {editingSegment ? t("ClearSegment") : t("Clear")}
                        </Button>
                    ) : undefined
                }
            />
            {editingSegment && (
                <InfoRow subRow left={<span className={styles.editing}>{format(t("EditingSegment"), selected + 1)}</span>} />
            )}
            {left.lanes > 0 && <SideRows side={LEFT} info={left} />}
            {right.lanes > 0 && <SideRows side={RIGHT} info={right} />}
            {segments.length > 1 && <SegmentList segments={segments} selected={selected} />}
        </InfoSection>
    );
};
