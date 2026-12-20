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
    /// Samples every kHoursPerSample game hours, accumulating occupancy for each dynamically priced segment side.
    /// At the end of each adjustment period (options: 3, 6, 12 or 24 hours) the fee is adjusted by the average of that period's samples: at or above the upper target the fee rises by step, plus another step for every further 5 percentage points
    /// (e.g. upper 80%: 80–84% → +step, 85–89% → +2×step, ...); below the lower target it drops by step (step is set in the options),
    /// clamped to the configured minimum/maximum fee. Changes go through ParkingRuleEditSystem's deferred queue, a limited number per frame.
    ///
    /// Samples are not saved; after loading, accumulation starts over (the first adjustment comes after one full period).
    /// Runs on simulation time (GameSimulation phase), so it does not run while the game is paused.
    /// </summary>
    public partial class DynamicPricingSystem : GameSystemBase
    {
        /// <summary>Occupancy is sampled every 3 game hours; the adjustment period (options) is a multiple of this.</summary>
        public const int kSamplesPerDay = 8;
        public const int kHoursPerSample = 24 / kSamplesPerDay;
        public const int kDefaultStep = 5;
        /// <summary>Above the upper target, one more step is added for every this many percentage points.</summary>
        public const float kRaiseBand = 0.05f;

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

            // Adjust when the period set in the options has passed, using only the samples taken during it
            int periodHours = (int)(Mod.Setting?.DynamicPeriod ?? DynamicPeriod.Hours6);
            int samplesPerPeriod = math.clamp(periodHours / kHoursPerSample, 1, kSamplesPerDay);
            m_SampleIndex++;
            if (m_SampleIndex >= samplesPerPeriod)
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
            int step = math.max(1, setting?.DynamicStep ?? kDefaultStep);

            int changed = 0, sampled = 0;
            foreach (KeyValuePair<Entity, Accum> pair in m_Accum)
            {
                Entity edge = pair.Key;
                if (!EntityManager.Exists(edge) || !EntityManager.HasComponent<ParkingRule>(edge))
                    continue;
                ParkingRule rule = EntityManager.GetComponentData<ParkingRule>(edge);
                Accum a = pair.Value;
                if (a.m_CountLeft > 0) sampled++;
                if (a.m_CountRight > 0) sampled++;

                int2 direction = 0;
                int feeLeft = NewFee(rule, false, a.m_SumLeft, a.m_CountLeft, lower, upper, minFee, maxFee, step, ref direction.x);
                int feeRight = NewFee(rule, true, a.m_SumRight, a.m_CountRight, lower, upper, minFee, maxFee, step, ref direction.y);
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

            Mod.log.Info($"Dynamic pricing: end of period, {sampled} side(s) sampled, adjusting {changed} segment(s)");
        }

        /// <returns>The new fee, or −1 if it does not change.</returns>
        private static int NewFee(ParkingRule rule, bool rightSide, float sum, int count,
            float lower, float upper, int minFee, int maxFee, int step, ref int direction)
        {
            if (count == 0 || !rule.IsDynamic(rightSide) || rule.IsBanned(rightSide))
                return -1;

            // Bring the stored fee into the configured range first, so the adjustment starts from it
            // (e.g. minimum raised to 10 while the fee was 0: a raise of 15 gives 25, not 15)
            int stored = rule.GetFee(rightSide);
            int current = stored == ParkingRule.kUseDefaultFee ? minFee : math.clamp(stored, minFee, maxFee);

            float average = sum / count;
            int target = current;
            if (average >= upper)
            {
                // One step at the upper target, plus one more for every further kRaiseBand (small epsilon for float error)
                int steps = 1 + (int)math.floor((average - upper) / kRaiseBand + 1e-4f);
                target = current + step * steps;
            }
            else if (average < lower)
                target = current - step;
            target = math.clamp(target, minFee, maxFee);

            direction = math.sign(target - current);
            return target != stored ? target : -1;
        }
    }
}
