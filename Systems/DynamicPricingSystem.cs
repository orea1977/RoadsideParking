using System.Collections.Generic;
using Game;
using Game.Common;
using Game.Net;
using Game.Simulation;
using Game.Tools;
using RoadsideParking.Components;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace RoadsideParking.Systems
{
    /// <summary>
    /// Occupancy-based dynamic pricing (design: docs/dynamic-pricing-design.md).
    ///
    /// Samples kSamplesPerDay times per game day, accumulating occupancy for each dynamically priced segment side.
    /// At the end of the day the fee is adjusted by the average: +kStep above the upper target, −kStep below the lower target,
    /// clamped to the configured minimum/maximum fee. Changes go through ParkingRuleEditSystem's deferred queue, a limited number per frame.
    ///
    /// Samples are not saved; after loading, accumulation starts over (at most one day of delay).
    /// Runs on simulation time (GameSimulation phase), so it does not run while the game is paused.
    /// </summary>
    public partial class DynamicPricingSystem : GameSystemBase
    {
        public const int kSamplesPerDay = 8;
        public const int kStep = 5;

        private struct Accum
        {
            public float m_SumLeft, m_SumRight;
            public int m_CountLeft, m_CountRight;
        }

        private readonly Dictionary<Entity, Accum> m_Accum = new Dictionary<Entity, Accum>();

        /// <summary>Direction of the last adjustment per segment side (+1 up / −1 down / 0 unchanged), for display only.</summary>
        private readonly Dictionary<Entity, int2> m_LastChange = new Dictionary<Entity, int2>();

        private int m_SampleIndex;
        private EntityQuery m_RuleQuery;
        private ParkingStats m_Stats;
        private ParkingRuleEditSystem m_EditSystem;

        public override int GetUpdateInterval(SystemUpdatePhase phase) => TimeSystem.kTicksPerDay / kSamplesPerDay;

        protected override void OnCreate()
        {
            base.OnCreate();
            m_RuleQuery = GetEntityQuery(new EntityQueryDesc
            {
                All = new[] { ComponentType.ReadOnly<ParkingRule>(), ComponentType.ReadOnly<SubLane>() },
                None = new[] { ComponentType.ReadOnly<Deleted>(), ComponentType.ReadOnly<Temp>() },
            });
            RequireForUpdate(m_RuleQuery);
            m_Stats = new ParkingStats(this);
            m_EditSystem = World.GetOrCreateSystemManaged<ParkingRuleEditSystem>();
        }

        /// <summary>Direction of the last adjustment, 0 if none. x = segment left side, y = segment right side.</summary>
        public int2 GetLastChange(Entity edge) => m_LastChange.TryGetValue(edge, out int2 v) ? v : int2.zero;

        protected override void OnUpdate()
        {
            m_Stats.Update(this);
            Sample();

            m_SampleIndex++;
            if (m_SampleIndex >= kSamplesPerDay)
            {
                m_SampleIndex = 0;
                Adjust();
            }
        }

        private void Sample()
        {
            using NativeArray<Entity> edges = m_RuleQuery.ToEntityArray(Allocator.Temp);
            using NativeArray<ParkingRule> rules = m_RuleQuery.ToComponentDataArray<ParkingRule>(Allocator.Temp);

            for (int i = 0; i < edges.Length; i++)
            {
                ParkingRule rule = rules[i];
                if ((rule.m_Flags & ParkingRuleFlags.DynamicBoth) == 0)
                    continue;

                int2 slots = 0, parked = 0;
                DynamicBuffer<SubLane> subLanes = EntityManager.GetBuffer<SubLane>(edges[i], isReadOnly: true);
                for (int j = 0; j < subLanes.Length; j++)
                {
                    if (!m_Stats.TryGetLane(subLanes[j].m_SubLane, out ParkingLane lane, out int s, out int p))
                        continue;
                    int side = ParkingStats.IsRightSide(lane) ? 1 : 0;
                    slots[side] += s;
                    parked[side] += p;
                }

                m_Accum.TryGetValue(edges[i], out Accum a);
                if (rule.IsDynamic(false) && !rule.IsBanned(false) && slots.x > 0)
                {
                    a.m_SumLeft += math.min(1f, (float)parked.x / slots.x);
                    a.m_CountLeft++;
                }
                if (rule.IsDynamic(true) && !rule.IsBanned(true) && slots.y > 0)
                {
                    a.m_SumRight += math.min(1f, (float)parked.y / slots.y);
                    a.m_CountRight++;
                }
                m_Accum[edges[i]] = a;
            }
        }

        private void Adjust()
        {
            RoadsideParkingSetting setting = Mod.Setting;
            float lower = (setting?.DynamicLowerTarget ?? 60) / 100f;
            float upper = (setting?.DynamicUpperTarget ?? 85) / 100f;
            int minFee = setting?.DynamicMinFee ?? 0;
            int maxFee = math.max(minFee, setting?.DynamicMaxFee ?? 50);

            int changed = 0;
            foreach (KeyValuePair<Entity, Accum> pair in m_Accum)
            {
                Entity edge = pair.Key;
                if (!EntityManager.Exists(edge) || !EntityManager.HasComponent<ParkingRule>(edge))
                    continue;
                ParkingRule rule = EntityManager.GetComponentData<ParkingRule>(edge);
                Accum a = pair.Value;

                int2 direction = 0;
                int feeLeft = NewFee(rule, false, a.m_SumLeft, a.m_CountLeft, lower, upper, minFee, maxFee, ref direction.x);
                int feeRight = NewFee(rule, true, a.m_SumRight, a.m_CountRight, lower, upper, minFee, maxFee, ref direction.y);
                m_LastChange[edge] = direction;

                if (feeLeft >= 0 || feeRight >= 0)
                {
                    m_EditSystem.RequestDynamicFee(edge, feeLeft, feeRight);
                    changed++;
                }
            }
            m_Accum.Clear();

            // Segments whose rule was removed no longer need a direction
            var stale = new List<Entity>();
            foreach (Entity edge in m_LastChange.Keys)
            {
                if (!EntityManager.Exists(edge) || !EntityManager.HasComponent<ParkingRule>(edge))
                    stale.Add(edge);
            }
            foreach (Entity edge in stale)
                m_LastChange.Remove(edge);

            if (changed > 0)
                Mod.log.Info($"Dynamic pricing: adjusting {changed} segment(s)");
        }

        /// <returns>The new fee, or −1 if it does not change.</returns>
        private static int NewFee(ParkingRule rule, bool rightSide, float sum, int count,
            float lower, float upper, int minFee, int maxFee, ref int direction)
        {
            if (count == 0 || !rule.IsDynamic(rightSide) || rule.IsBanned(rightSide))
                return -1;

            int current = rule.GetFee(rightSide);
            if (current == ParkingRule.kUseDefaultFee)
                current = minFee;

            float average = sum / count;
            int target = current;
            if (average > upper)
                target = current + kStep;
            else if (average < lower)
                target = current - kStep;
            target = math.clamp(target, minFee, maxFee);

            direction = math.sign(target - current);
            return target != current ? target : -1;
        }
    }
}
