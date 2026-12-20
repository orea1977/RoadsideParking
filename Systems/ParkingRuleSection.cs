using System.Collections.Generic;
using Colossal.UI.Binding;
using Game;
using Game.Common;
using Game.Net;
using Game.Tools;
using Game.UI.InGame;
using RoadsideParking.Components;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace RoadsideParking.Systems
{
    /// <summary>
    /// The Roadside parking section of the road info panel.
    ///
    /// Clicking a road in the game selects the whole street (<see cref="Aggregate"/>), not a single segment.
    /// By default changes apply to the whole street; the player can pick one segment from the section's segment list,
    /// and changes then apply only to that segment (it is highlighted on the map).
    /// Segments do not all point the same way, so left and right are always expressed in the street's direction:
    /// following the AggregateElement order, left and right are swapped for segments that run the other way.
    ///
    /// The front-end component is registered under this class's full type name (see UI/src/index.tsx).
    /// </summary>
    public partial class ParkingRuleSection : InfoSectionBase
    {
        public const string kBindingGroup = "roadsideParking";

        private const int kLeft = 0;
        private const int kRight = 1;
        private const int kBoth = 2;
        private const int kMaxFee = 999;

        // Pricing modes (the front end uses the same numbers)
        private const int kModeDistrict = 0;
        private const int kModeFixed = 1;
        private const int kModeDynamic = 2;
        private const int kModeMixed = 3;

        /// <summary>Rules are applied in the next Modification1 and fees computed in ModificationEnd, so refresh for a few frames.</summary>
        private const int kRefreshFrames = 4;

        /// <summary>While the panel is open, refresh parked-car counts every this many frames.</summary>
        private const int kLiveRefreshInterval = 30;

        private ParkingRuleEditSystem m_EditSystem;
        private DynamicPricingSystem m_PricingSystem;
        private ParkingStats m_Stats;
        private int m_PendingRefresh;
        private int m_LiveRefreshCounter;

        /// <summary>The street being shown; the segment selection is cleared when it changes.</summary>
        private Entity m_Aggregate;
        /// <summary>Index of the selected segment in m_Edges, −1 = whole street.</summary>
        private int m_SelectedSegment = -1;
        private Entity m_HighlightedEdge;

        private readonly SideInfo[] m_Sides = { new SideInfo(), new SideInfo() };
        private readonly List<(Entity edge, bool reversed)> m_Edges = new List<(Entity, bool)>();
        private readonly List<SegmentInfo> m_Segments = new List<SegmentInfo>();

        protected override string group => nameof(ParkingRuleSection);

        protected override void OnCreate()
        {
            base.OnCreate();
            m_EditSystem = World.GetOrCreateSystemManaged<ParkingRuleEditSystem>();
            m_PricingSystem = World.GetOrCreateSystemManaged<DynamicPricingSystem>();
            m_Stats = new ParkingStats(this);
            m_InfoUISystem.AddMiddleSection(this);

            AddBinding(new TriggerBinding<int, bool>(kBindingGroup, "setBan", SetBan));
            AddBinding(new TriggerBinding<int, int>(kBindingGroup, "setFee", SetFee));
            AddBinding(new TriggerBinding<int, int>(kBindingGroup, "setMode", SetMode));
            AddBinding(new TriggerBinding<int>(kBindingGroup, "selectSegment", SelectSegment));
            AddBinding(new TriggerBinding(kBindingGroup, "clear", Clear));
            AddBinding(new TriggerBinding<int>(kBindingGroup, "evict", Evict));
        }

        protected override void OnUpdate()
        {
            Entity selected = selectedEntity;
            if (selected != m_Aggregate)
            {
                m_Aggregate = selected;
                m_SelectedSegment = -1;
            }

            visible = CollectEdges() && HasAnyParking();
            if (m_SelectedSegment >= m_Edges.Count)
                m_SelectedSegment = -1;
            UpdateHighlight();
        }

        protected override void OnPreUpdate()
        {
            if (m_PendingRefresh > 0)
            {
                m_PendingRefresh--;
                Refresh();
            }
            else if (++m_LiveRefreshCounter >= kLiveRefreshInterval)
            {
                // Parked-car counts change over time, so refresh periodically while the panel is open
                m_LiveRefreshCounter = 0;
                Refresh();
            }
        }

        private void Refresh()
        {
            RequestUpdate();
            m_InfoUISystem.RequestUpdate();
        }

        protected override void Reset()
        {
            m_Sides[kLeft].Reset();
            m_Sides[kRight].Reset();
            m_Segments.Clear();
        }

        protected override void OnProcess()
        {
            m_Stats.Update(this);
            for (int index = 0; index < m_Edges.Count; index++)
            {
                (Entity edge, bool reversed) = m_Edges[index];
                bool hasRule = EntityManager.HasComponent<ParkingRule>(edge);
                ParkingRule rule = hasRule ? EntityManager.GetComponentData<ParkingRule>(edge) : ParkingRule.Default;
                int2 lastChange = m_PricingSystem.GetLastChange(edge);
                bool target = m_SelectedSegment < 0 || m_SelectedSegment == index;

                var segment = new SegmentInfo { m_Length = EntityManager.GetComponentData<Curve>(edge).m_Length };
                segment.m_Sides[kLeft].Reset();
                segment.m_Sides[kRight].Reset();

                DynamicBuffer<SubLane> subLanes = EntityManager.GetBuffer<SubLane>(edge, isReadOnly: true);
                for (int i = 0; i < subLanes.Length; i++)
                {
                    if (!m_Stats.TryGetLane(subLanes[i].m_SubLane, out ParkingLane parkingLane, out int slots, out int parked))
                        continue;

                    bool edgeRight = ParkingStats.IsRightSide(parkingLane);
                    int streetSide = (edgeRight != reversed) ? kRight : kLeft;
                    int mode = rule.IsDynamic(edgeRight) ? kModeDynamic
                        : rule.GetFee(edgeRight) != ParkingRule.kUseDefaultFee ? kModeFixed
                        : kModeDistrict;
                    int trend = edgeRight ? lastChange.y : lastChange.x;

                    segment.m_Sides[streetSide].Add(rule.IsBanned(edgeRight), mode, parkingLane.m_ParkingFee, slots, parked, trend);
                    if (target)
                        m_Sides[streetSide].Add(rule.IsBanned(edgeRight), mode, parkingLane.m_ParkingFee, slots, parked, trend);
                }
                m_Segments.Add(segment);
            }
        }

        public override void OnWriteProperties(IJsonWriter writer)
        {
            writer.PropertyName("left");
            m_Sides[kLeft].Write(writer);
            writer.PropertyName("right");
            m_Sides[kRight].Write(writer);
            writer.PropertyName("selected");
            writer.Write(m_SelectedSegment);
            writer.PropertyName("segments");
            writer.ArrayBegin(m_Segments.Count);
            foreach (SegmentInfo segment in m_Segments)
            {
                writer.TypeBegin("RoadsideParking.Segment");
                writer.PropertyName("length");
                writer.Write(math.round(segment.m_Length));
                writer.PropertyName("left");
                segment.m_Sides[kLeft].Write(writer);
                writer.PropertyName("right");
                segment.m_Sides[kRight].Write(writer);
                writer.TypeEnd();
            }
            writer.ArrayEnd();
        }

        // ---- Front-end triggers ----

        private void SetBan(int side, bool banned)
        {
            Apply(side, (Entity edge, ref ParkingRule rule, bool edgeRight) => rule.SetBanned(edgeRight, banned));
        }

        /// <summary>Sets the fee manually (switches to a fixed fee). Negative = back to the district fee.</summary>
        private void SetFee(int side, int fee)
        {
            ushort value = fee < 0 ? ParkingRule.kUseDefaultFee : (ushort)math.min(fee, kMaxFee);
            Apply(side, (Entity edge, ref ParkingRule rule, bool edgeRight) =>
            {
                rule.SetDynamic(edgeRight, false);
                rule.SetFee(edgeRight, value);
            });
        }

        /// <summary>Switches the pricing mode: 0 = district, 1 = fixed (starting from the current fee), 2 = dynamic (starting from the current fee).</summary>
        private void SetMode(int side, int mode)
        {
            m_Stats.Update(this);
            RoadsideParkingSetting setting = Mod.Setting;
            int minFee = setting?.DynamicMinFee ?? 0;
            int maxFee = math.max(minFee, setting?.DynamicMaxFee ?? 50);

            Apply(side, (Entity edge, ref ParkingRule rule, bool edgeRight) =>
            {
                switch (mode)
                {
                    case kModeDistrict:
                        rule.SetDynamic(edgeRight, false);
                        rule.SetFee(edgeRight, ParkingRule.kUseDefaultFee);
                        break;
                    case kModeFixed:
                        if (rule.IsDynamic(edgeRight) || rule.GetFee(edgeRight) == ParkingRule.kUseDefaultFee)
                            rule.SetFee(edgeRight, (ushort)math.min(GetCurrentFee(edge, edgeRight), kMaxFee));
                        rule.SetDynamic(edgeRight, false);
                        break;
                    case kModeDynamic:
                        if (!rule.IsDynamic(edgeRight))
                            rule.SetFee(edgeRight, (ushort)math.clamp(GetCurrentFee(edge, edgeRight), minFee, maxFee));
                        rule.SetDynamic(edgeRight, true);
                        break;
                }
            });
        }

        /// <summary>Moves cars parked on the banned parking lanes of one side (or both) of the street or selected segment.</summary>
        private void Evict(int side)
        {
            if (!CollectEdges())
                return;
            for (int i = 0; i < m_Edges.Count; i++)
            {
                if (m_SelectedSegment >= 0 && m_SelectedSegment != i)
                    continue;
                (Entity edge, bool reversed) = m_Edges[i];
                // Street left = segment left, or segment right if the segment is reversed
                bool streetLeft = side == kLeft || side == kBoth;
                bool streetRight = side == kRight || side == kBoth;
                m_EditSystem.RequestEvict(edge,
                    left: reversed ? streetRight : streetLeft,
                    right: reversed ? streetLeft : streetRight);
            }
            ScheduleRefresh();
        }

        private void SelectSegment(int index)
        {
            m_SelectedSegment = index >= 0 && index < m_Edges.Count ? index : -1;
            UpdateHighlight();
            Refresh();
        }

        private void Clear()
        {
            if (!CollectEdges())
                return;
            for (int i = 0; i < m_Edges.Count; i++)
            {
                if (m_SelectedSegment < 0 || m_SelectedSegment == i)
                    m_EditSystem.RequestSetRule(m_Edges[i].edge, ParkingRule.Default);
            }
            ScheduleRefresh();
        }

        private delegate void SideModifier(Entity edge, ref ParkingRule rule, bool edgeRight);

        private void Apply(int side, SideModifier modify)
        {
            if (!CollectEdges())
                return;

            for (int i = 0; i < m_Edges.Count; i++)
            {
                if (m_SelectedSegment >= 0 && m_SelectedSegment != i)
                    continue;
                (Entity edge, bool reversed) = m_Edges[i];
                m_EditSystem.TryGetRule(edge, out ParkingRule rule);
                // Street left = segment left, or segment right if the segment is reversed
                if (side == kLeft || side == kBoth)
                    modify(edge, ref rule, edgeRight: reversed);
                if (side == kRight || side == kBoth)
                    modify(edge, ref rule, edgeRight: !reversed);
                m_EditSystem.RequestSetRule(edge, rule);
            }
            ScheduleRefresh();
        }

        /// <summary>Current actual fee of the parking lane on one side of a segment (0 if there is none).</summary>
        private int GetCurrentFee(Entity edge, bool edgeRight)
        {
            DynamicBuffer<SubLane> subLanes = EntityManager.GetBuffer<SubLane>(edge, isReadOnly: true);
            for (int i = 0; i < subLanes.Length; i++)
            {
                if (m_Stats.TryGetLane(subLanes[i].m_SubLane, out ParkingLane lane, out _, out _) &&
                    ParkingStats.IsRightSide(lane) == edgeRight)
                    return lane.m_ParkingFee;
            }
            return 0;
        }

        private void ScheduleRefresh()
        {
            m_PendingRefresh = kRefreshFrames;
            RequestUpdate();
        }

        // ---- Segment highlight ----

        /// <summary>
        /// Called every frame by ParkingUISystem: clears the highlight when the selected street changes or is deselected
        /// (the panel does not necessarily update this section then).
        /// </summary>
        public void ValidateHighlight()
        {
            if (m_HighlightedEdge != Entity.Null && m_InfoUISystem.selectedEntity != m_Aggregate)
            {
                m_SelectedSegment = -1;
                SetHighlight(Entity.Null);
            }
        }

        private void UpdateHighlight()
        {
            Entity edge = m_SelectedSegment >= 0 && m_SelectedSegment < m_Edges.Count ? m_Edges[m_SelectedSegment].edge : Entity.Null;
            SetHighlight(edge);
        }

        /// <summary>Same approach as the game's TransportationOverviewUISystem.ToggleHighlight: add/remove Highlighted at end of frame.</summary>
        private void SetHighlight(Entity edge)
        {
            if (edge == m_HighlightedEdge)
                return;

            EntityCommandBuffer buffer = m_EndFrameBarrier.CreateCommandBuffer();
            if (m_HighlightedEdge != Entity.Null && EntityManager.Exists(m_HighlightedEdge))
            {
                buffer.RemoveComponent<Highlighted>(m_HighlightedEdge);
                buffer.AddComponent<BatchesUpdated>(m_HighlightedEdge);
            }
            if (edge != Entity.Null && EntityManager.Exists(edge))
            {
                buffer.AddComponent<Highlighted>(edge);
                buffer.AddComponent<BatchesUpdated>(edge);
            }
            m_HighlightedEdge = edge;
        }

        // ---- Street segments and their directions ----

        private bool CollectEdges()
        {
            m_Edges.Clear();
            Entity selected = selectedEntity;
            if (selected == Entity.Null ||
                !EntityManager.HasComponent<Aggregate>(selected) ||
                !EntityManager.HasBuffer<AggregateElement>(selected))
                return false;

            DynamicBuffer<AggregateElement> elements = EntityManager.GetBuffer<AggregateElement>(selected, isReadOnly: true);
            var edges = new NativeList<Entity>(elements.Length, Allocator.Temp);
            for (int i = 0; i < elements.Length; i++)
            {
                Entity edge = elements[i].m_Edge;
                if (EntityManager.HasComponent<Road>(edge) &&
                    EntityManager.HasComponent<Edge>(edge) &&
                    EntityManager.HasComponent<Curve>(edge) &&
                    EntityManager.HasBuffer<SubLane>(edge))
                    edges.Add(edge);
            }

            for (int i = 0; i < edges.Length; i++)
                m_Edges.Add((edges[i], IsReversed(edges, i)));

            edges.Dispose();
            return m_Edges.Count > 0;
        }

        /// <summary>Whether the segment runs opposite to the street (AggregateElement order).</summary>
        private bool IsReversed(NativeList<Entity> edges, int index)
        {
            if (edges.Length < 2)
                return false;

            Edge edge = EntityManager.GetComponentData<Edge>(edges[index]);
            if (index < edges.Length - 1)
            {
                Edge next = EntityManager.GetComponentData<Edge>(edges[index + 1]);
                // If the start node touches the next segment, this segment runs backwards
                return edge.m_Start == next.m_Start || edge.m_Start == next.m_End;
            }

            Edge prev = EntityManager.GetComponentData<Edge>(edges[index - 1]);
            // Last segment: if the end node touches the previous segment, it runs backwards
            return edge.m_End == prev.m_Start || edge.m_End == prev.m_End;
        }

        private bool HasAnyParking()
        {
            foreach ((Entity edge, _) in m_Edges)
            {
                DynamicBuffer<SubLane> subLanes = EntityManager.GetBuffer<SubLane>(edge, isReadOnly: true);
                for (int i = 0; i < subLanes.Length; i++)
                {
                    Entity lane = subLanes[i].m_SubLane;
                    if (EntityManager.HasComponent<ParkingLane>(lane) &&
                        !ParkingStats.IsVirtual(EntityManager.GetComponentData<ParkingLane>(lane)))
                        return true;
                }
            }
            return false;
        }

        private class SegmentInfo
        {
            public float m_Length;
            public readonly SideInfo[] m_Sides = { new SideInfo(), new SideInfo() };
        }

        /// <summary>Summary of one side (in the street's direction).</summary>
        private class SideInfo
        {
            private int m_Lanes;
            private int m_Banned;
            private int m_Fixed;
            private int m_Dynamic;
            private int m_FeeMin;
            private int m_FeeMax;
            private int m_Slots;
            private int m_Parked;
            private int m_BannedParked;
            private int m_TrendUp;
            private int m_TrendDown;

            public void Reset()
            {
                m_Lanes = m_Banned = m_Fixed = m_Dynamic = m_Slots = m_Parked = m_BannedParked = m_TrendUp = m_TrendDown = 0;
                m_FeeMin = int.MaxValue;
                m_FeeMax = 0;
            }

            public void Add(bool banned, int mode, int fee, int slots, int parked, int trend)
            {
                m_Lanes++;
                if (banned) m_Banned++;
                if (mode == kModeFixed) m_Fixed++;
                if (mode == kModeDynamic)
                {
                    m_Dynamic++;
                    if (trend > 0) m_TrendUp++;
                    if (trend < 0) m_TrendDown++;
                }
                if (fee < m_FeeMin) m_FeeMin = fee;
                if (fee > m_FeeMax) m_FeeMax = fee;
                m_Slots += slots;
                m_Parked += parked;
                if (banned) m_BannedParked += parked;
            }

            /// <summary>0 = none / 1 = some / 2 = all</summary>
            private static int State(int count, int total) => count == 0 ? 0 : count == total ? 2 : 1;

            private int Mode()
            {
                if (m_Dynamic == m_Lanes) return kModeDynamic;
                if (m_Fixed == m_Lanes) return kModeFixed;
                if (m_Dynamic == 0 && m_Fixed == 0) return kModeDistrict;
                return kModeMixed;
            }

            public void Write(IJsonWriter writer)
            {
                writer.TypeBegin("RoadsideParking.Side");
                writer.PropertyName("lanes");
                writer.Write(m_Lanes);
                // 0 = allowed, 1 = banned on some segments, 2 = banned everywhere
                writer.PropertyName("ban");
                writer.Write(State(m_Banned, m_Lanes));
                // 0 = district, 1 = fixed, 2 = dynamic, 3 = mixed
                writer.PropertyName("mode");
                writer.Write(m_Lanes > 0 ? Mode() : kModeDistrict);
                writer.PropertyName("feeMin");
                writer.Write(m_Lanes > 0 ? m_FeeMin : 0);
                writer.PropertyName("feeMax");
                writer.Write(m_FeeMax);
                writer.PropertyName("slots");
                writer.Write(m_Slots);
                writer.PropertyName("parked");
                writer.Write(m_Parked);
                // Cars still parked where parking is banned (the "move parked cars" button shows when this is above 0)
                writer.PropertyName("bannedParked");
                writer.Write(m_BannedParked);
                // Last dynamic pricing adjustment: 1 = up, −1 = down, 0 = unchanged or mixed
                writer.PropertyName("trend");
                writer.Write(m_TrendUp > 0 && m_TrendDown == 0 ? 1 : m_TrendDown > 0 && m_TrendUp == 0 ? -1 : 0);
                writer.TypeEnd();
            }
        }
    }
}
