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
    /// 道路資訊面板裡的「路邊停車」區塊。
    ///
    /// 在遊戲中點道路時選到的是整條街（<see cref="Aggregate"/>），不是單一路段。
    /// 預設設定一次套用到整條街；玩家也可以在區塊的路段清單點選單一路段，之後的設定只套用到該路段
    /// （被選的路段會在畫面上高亮）。
    /// 各路段的方向不一定一致，左右側一律換算成「整條街的方向」：
    /// 沿著 AggregateElement 的順序走，路段方向相反時左右對調。
    ///
    /// 前端元件以本類別的完整型別名稱註冊（見 UI/src/index.tsx）。
    /// </summary>
    public partial class ParkingRuleSection : InfoSectionBase
    {
        public const string kBindingGroup = "roadsideParking";

        private const int kLeft = 0;
        private const int kRight = 1;
        private const int kBoth = 2;
        private const int kMaxFee = 999;

        // 收費模式（前端用同樣的數字）
        private const int kModeDistrict = 0;
        private const int kModeFixed = 1;
        private const int kModeDynamic = 2;
        private const int kModeMixed = 3;

        /// <summary>規則在下一個 Modification1 才會套用、ModificationEnd 才會算出費率，所以多刷新幾幀。</summary>
        private const int kRefreshFrames = 4;

        /// <summary>面板開著時，每隔幾幀重新整理一次停車數。</summary>
        private const int kLiveRefreshInterval = 30;

        private ParkingRuleEditSystem m_EditSystem;
        private DynamicPricingSystem m_PricingSystem;
        private ParkingStats m_Stats;
        private int m_PendingRefresh;
        private int m_LiveRefreshCounter;

        /// <summary>目前顯示的街道；換街道時清掉路段選擇。</summary>
        private Entity m_Aggregate;
        /// <summary>選取的路段在 m_Edges 中的索引，−1 = 整條街。</summary>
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
                // 停車數會隨時間變動，面板開著時定期更新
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

        // ---- 前端觸發 ----

        private void SetBan(int side, bool banned)
        {
            Apply(side, (Entity edge, ref ParkingRule rule, bool edgeRight) => rule.SetBanned(edgeRight, banned));
        }

        /// <summary>手動設定費率（改成固定費率）。負數 = 改回行政區費率。</summary>
        private void SetFee(int side, int fee)
        {
            ushort value = fee < 0 ? ParkingRule.kUseDefaultFee : (ushort)math.min(fee, kMaxFee);
            Apply(side, (Entity edge, ref ParkingRule rule, bool edgeRight) =>
            {
                rule.SetDynamic(edgeRight, false);
                rule.SetFee(edgeRight, value);
            });
        }

        /// <summary>切換收費模式：0 = 行政區、1 = 固定（從目前費率開始）、2 = 動態（從目前費率開始）。</summary>
        private void SetMode(int side, int mode)
        {
            m_Stats.Update(this);
            Setting setting = Mod.Setting;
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
                // 街道左側 = 路段左側，方向相反時為路段右側
                if (side == kLeft || side == kBoth)
                    modify(edge, ref rule, edgeRight: reversed);
                if (side == kRight || side == kBoth)
                    modify(edge, ref rule, edgeRight: !reversed);
                m_EditSystem.RequestSetRule(edge, rule);
            }
            ScheduleRefresh();
        }

        /// <summary>路段某一側停車道目前實際的費率（沒有停車道時為 0）。</summary>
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

        // ---- 路段高亮 ----

        /// <summary>
        /// 由 ParkingUISystem 每幀呼叫：選取的街道換掉或取消選取時（此時面板不一定會更新本區塊），清掉高亮。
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

        /// <summary>做法與原版 TransportationOverviewUISystem.ToggleHighlight 相同：在幀尾加減 Highlighted。</summary>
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

        // ---- 取得整條街的路段與方向 ----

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

        /// <summary>路段方向是否與整條街（AggregateElement 順序）相反。</summary>
        private bool IsReversed(NativeList<Entity> edges, int index)
        {
            if (edges.Length < 2)
                return false;

            Edge edge = EntityManager.GetComponentData<Edge>(edges[index]);
            if (index < edges.Length - 1)
            {
                Edge next = EntityManager.GetComponentData<Edge>(edges[index + 1]);
                // 與下一段相接的若是起點，代表這段是倒著走的
                return edge.m_Start == next.m_Start || edge.m_Start == next.m_End;
            }

            Edge prev = EntityManager.GetComponentData<Edge>(edges[index - 1]);
            // 最後一段：與上一段相接的若是終點，代表倒著走
            return edge.m_End == prev.m_Start || edge.m_End == prev.m_End;
        }

        private bool HasAnyParking()
        {
            foreach ((Entity edge, _) in m_Edges)
            {
                DynamicBuffer<SubLane> subLanes = EntityManager.GetBuffer<SubLane>(edge, isReadOnly: true);
                for (int i = 0; i < subLanes.Length; i++)
                {
                    if (EntityManager.HasComponent<ParkingLane>(subLanes[i].m_SubLane))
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

        /// <summary>單側（以整條街的方向）的彙總狀態。</summary>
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
            private int m_TrendUp;
            private int m_TrendDown;

            public void Reset()
            {
                m_Lanes = m_Banned = m_Fixed = m_Dynamic = m_Slots = m_Parked = m_TrendUp = m_TrendDown = 0;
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
            }

            /// <summary>0 = 沒有 / 1 = 部分 / 2 = 全部</summary>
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
                // 0 = 允許、1 = 部分路段禁停、2 = 全部禁停
                writer.PropertyName("ban");
                writer.Write(State(m_Banned, m_Lanes));
                // 0 = 行政區、1 = 固定、2 = 動態、3 = 混合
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
                // 動態收費上次調整方向：1 = 漲、−1 = 降、0 = 不變或不一致
                writer.PropertyName("trend");
                writer.Write(m_TrendUp > 0 && m_TrendDown == 0 ? 1 : m_TrendDown > 0 && m_TrendUp == 0 ? -1 : 0);
                writer.TypeEnd();
            }
        }
    }
}
