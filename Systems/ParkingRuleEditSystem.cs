using System.Collections.Generic;
using Colossal.Serialization.Entities;
using Game;
using Game.Common;
using Game.Net;
using Game.Objects;
using Game.Tools;
using Game.Vehicles;
using RoadsideParking.Components;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace RoadsideParking.Systems
{
    /// <summary>
    /// Collects change requests from the UI and applies them in Modification1.
    /// Entities are not changed inside UI callbacks so that PathfindUpdated is always added
    /// before ModificationEnd of the same frame and is not removed by cleanup first.
    /// </summary>
    public partial class ParkingRuleEditSystem : GameSystemBase
    {
        private readonly List<(Entity edge, ParkingRule rule)> m_Pending = new List<(Entity, ParkingRule)>();
        private bool m_RemoveAllRequested;

        /// <summary>
        /// Segments whose parked cars are moved away next frame. This cannot happen in the same frame: the game's
        /// FixParkingLocationSystem moves cars in Modification5, but ParkingDisabled is only written in ModificationEnd,
        /// so a car moved in the same frame would be put back in the same banned space.
        /// The value is the segment sides to clear (ParkingRuleFlags.BanLeft / BanRight, in the segment's own direction).
        /// </summary>
        private readonly Dictionary<Entity, ParkingRuleFlags> m_EvictNextFrame = new Dictionary<Entity, ParkingRuleFlags>();
        private readonly List<(Entity edge, ParkingRuleFlags sides)> m_EvictNow = new List<(Entity, ParkingRuleFlags)>();
        private EntityQuery m_RuleQuery;

        /// <summary>Dynamic pricing fee range last applied; when the options change, dynamic fees are moved into the new range.</summary>
        private int m_AppliedMinFee = -1;
        private int m_AppliedMaxFee = -1;

        /// <summary>
        /// Parked cars left waiting by older versions of this mod: they have FixParkingLocation but no Updated,
        /// so the game never processed them. See RepairStuckCars.
        /// </summary>
        private EntityQuery m_StuckCarQuery;
        private EntityQuery m_ParkedCarQuery;

        /// <summary>
        /// Fee updates from dynamic pricing. There can be many, so at most kDeferredPerFrame are applied per frame to spread pathfinding updates.
        /// The current rule is read when applying, and the fee only changes if that side still uses dynamic pricing, so recent player changes are kept.
        /// </summary>
        private readonly Queue<(Entity edge, int feeLeft, int feeRight)> m_DeferredFees = new Queue<(Entity, int, int)>();
        private const int kDeferredPerFrame = 64;

        protected override void OnCreate()
        {
            base.OnCreate();
            m_RuleQuery = GetEntityQuery(ComponentType.ReadOnly<ParkingRule>());
            m_StuckCarQuery = GetEntityQuery(new EntityQueryDesc
            {
                All = new[] { ComponentType.ReadOnly<ParkedCar>(), ComponentType.ReadOnly<FixParkingLocation>() },
                None = new[] { ComponentType.ReadOnly<Updated>(), ComponentType.ReadOnly<Deleted>(), ComponentType.ReadOnly<Temp>() },
            });
            m_ParkedCarQuery = GetEntityQuery(new EntityQueryDesc
            {
                All = new[] { ComponentType.ReadOnly<ParkedCar>() },
                None = new[]
                {
                    ComponentType.ReadOnly<Unspawned>(), ComponentType.ReadOnly<FixParkingLocation>(),
                    ComponentType.ReadOnly<Deleted>(), ComponentType.ReadOnly<Temp>(),
                },
            });
        }

        /// <summary>
        /// FixParkingLocation is not saved but ParkedCar is, so cars left stuck by older versions of this mod come back
        /// from a save as visible parked cars with ParkedCar.m_Lane = Null and nothing pending. The game itself only leaves
        /// m_Lane = Null on cars it also marks Unspawned, so those are sent through FixParkingLocationSystem once after loading.
        /// </summary>
        protected override void OnGameLoadingComplete(Purpose purpose, GameMode mode)
        {
            base.OnGameLoadingComplete(purpose, mode);
            if (mode != GameMode.Game)
                return;

            // Recalculate the parking lanes of every segment with a rule once, so data saved by older versions is
            // brought up to date (e.g. virtual lanes, which used to get the ban and fee and no longer do)
            using (NativeArray<Entity> ruleEdges = m_RuleQuery.ToEntityArray(Allocator.Temp))
            {
                for (int i = 0; i < ruleEdges.Length; i++)
                    MarkParkingLanes(ruleEdges[i]);
            }

            using NativeArray<Entity> candidates = m_ParkedCarQuery.ToEntityArray(Allocator.Temp);
            var cars = new NativeList<Entity>(Allocator.Temp);
            for (int i = 0; i < candidates.Length; i++)
            {
                if (EntityManager.GetComponentData<ParkedCar>(candidates[i]).m_Lane == Entity.Null)
                    cars.Add(candidates[i]);
            }

            for (int i = 0; i < cars.Length; i++)
                EntityManager.AddComponentData(cars[i], new FixParkingLocation(Entity.Null, cars[i]));
            if (cars.Length > 0)
            {
                EntityManager.AddComponent<Updated>(cars.AsArray());
                Mod.log.Info($"Found {cars.Length} parked car(s) without a parking lane after loading; asking the game to re-park them");
            }
            cars.Dispose();
        }

        /// <summary>Sets the rule of a road segment. Passing ParkingRule.Default clears it.</summary>
        public void RequestSetRule(Entity edge, ParkingRule rule) => m_Pending.Add((edge, rule));

        /// <summary>Fee change from dynamic pricing (negative = leave that side unchanged).</summary>
        public void RequestDynamicFee(Entity edge, int feeLeft, int feeRight) => m_DeferredFees.Enqueue((edge, feeLeft, feeRight));

        /// <summary>
        /// When the minimum or maximum dynamic fee changes in the options (or after loading), moves every dynamically priced
        /// side whose fee is outside the range to the nearest limit right away, instead of waiting for the next adjustment.
        /// Goes through the deferred queue, so many segments are spread over several frames.
        /// </summary>
        private void ApplyDynamicFeeRange()
        {
            RoadsideParkingSetting setting = Mod.Setting;
            if (setting == null)
                return;
            int minFee = setting.DynamicMinFee;
            int maxFee = math.max(minFee, setting.DynamicMaxFee);
            if (minFee == m_AppliedMinFee && maxFee == m_AppliedMaxFee)
                return;
            m_AppliedMinFee = minFee;
            m_AppliedMaxFee = maxFee;

            using NativeArray<Entity> edges = m_RuleQuery.ToEntityArray(Allocator.Temp);
            using NativeArray<ParkingRule> rules = m_RuleQuery.ToComponentDataArray<ParkingRule>(Allocator.Temp);
            int count = 0;
            for (int i = 0; i < edges.Length; i++)
            {
                int feeLeft = ClampedDynamicFee(rules[i], false, minFee, maxFee);
                int feeRight = ClampedDynamicFee(rules[i], true, minFee, maxFee);
                if (feeLeft >= 0 || feeRight >= 0)
                {
                    RequestDynamicFee(edges[i], feeLeft, feeRight);
                    count++;
                }
            }
            if (count > 0)
                Mod.log.Info($"Dynamic pricing: moving {count} segment(s) into the fee range {minFee}-{maxFee}");
        }

        /// <returns>The fee clamped to the range if that side is dynamic and outside it, otherwise −1.</returns>
        private static int ClampedDynamicFee(ParkingRule rule, bool rightSide, int minFee, int maxFee)
        {
            if (!rule.IsDynamic(rightSide))
                return -1;
            int fee = rule.GetFee(rightSide);
            int clamped = fee == ParkingRule.kUseDefaultFee ? minFee : math.clamp(fee, minFee, maxFee);
            return clamped != fee ? clamped : -1;
        }

        /// <summary>
        /// Moves cars parked on the banned parking lanes of the given segment sides (the info panel button).
        /// Sides that are not banned are left alone.
        /// </summary>
        public void RequestEvict(Entity edge, bool left, bool right)
        {
            ParkingRuleFlags sides = (left ? ParkingRuleFlags.BanLeft : 0) | (right ? ParkingRuleFlags.BanRight : 0);
            if (sides != 0)
                QueueEviction(edge, sides);
        }

        private void QueueEviction(Entity edge, ParkingRuleFlags sides)
        {
            m_EvictNextFrame.TryGetValue(edge, out ParkingRuleFlags existing);
            m_EvictNextFrame[edge] = existing | sides;
        }

        /// <summary>Removes all rules (for the "clean up before uninstalling" options button).</summary>
        public void RequestRemoveAll() => m_RemoveAllRequested = true;

        public bool TryGetRule(Entity edge, out ParkingRule rule)
        {
            if (EntityManager.HasComponent<ParkingRule>(edge))
            {
                rule = EntityManager.GetComponentData<ParkingRule>(edge);
                return true;
            }
            rule = ParkingRule.Default;
            return false;
        }

        protected override void OnUpdate()
        {
            if (!m_StuckCarQuery.IsEmptyIgnoreFilter)
                RepairStuckCars();

            // Segments changed last frame: their parking lanes now have ParkingDisabled, so cars can be moved
            if (m_EvictNextFrame.Count > 0)
            {
                foreach (KeyValuePair<Entity, ParkingRuleFlags> pair in m_EvictNextFrame)
                    m_EvictNow.Add((pair.Key, pair.Value));
                m_EvictNextFrame.Clear();
                foreach ((Entity edge, ParkingRuleFlags sides) in m_EvictNow)
                    EvictParkedCars(edge, sides);
                m_EvictNow.Clear();
            }

            ApplyDynamicFeeRange();

            if (m_RemoveAllRequested)
            {
                m_RemoveAllRequested = false;
                m_Pending.Clear();
                m_DeferredFees.Clear();
                using NativeArray<Entity> edges = m_RuleQuery.ToEntityArray(Allocator.Temp);
                for (int i = 0; i < edges.Length; i++)
                    ApplyRule(edges[i], ParkingRule.Default);
                return;
            }

            foreach ((Entity edge, ParkingRule rule) in m_Pending)
                ApplyRule(edge, rule);
            m_Pending.Clear();

            for (int n = 0; n < kDeferredPerFrame && m_DeferredFees.Count > 0; n++)
            {
                (Entity edge, int feeLeft, int feeRight) = m_DeferredFees.Dequeue();
                if (!EntityManager.Exists(edge) || !EntityManager.HasComponent<ParkingRule>(edge))
                    continue;
                ParkingRule rule = EntityManager.GetComponentData<ParkingRule>(edge);
                if (feeLeft >= 0 && rule.IsDynamic(false))
                    rule.m_FeeLeft = (ushort)feeLeft;
                if (feeRight >= 0 && rule.IsDynamic(true))
                    rule.m_FeeRight = (ushort)feeRight;
                ApplyRule(edge, rule);
            }
        }

        private void ApplyRule(Entity edge, ParkingRule rule)
        {
            if (!EntityManager.Exists(edge) ||
                !EntityManager.HasComponent<Road>(edge) ||
                EntityManager.HasComponent<Deleted>(edge))
                return;

            // Make structural changes (adding/removing components) before reading the SubLane buffer,
            // because structural changes invalidate buffers obtained earlier
            bool hasRule = EntityManager.HasComponent<ParkingRule>(edge);
            if (rule.IsDefault)
            {
                if (!hasRule)
                    return;
                EntityManager.RemoveComponent<ParkingRule>(edge);
            }
            else if (hasRule)
            {
                EntityManager.SetComponentData(edge, rule);
            }
            else
            {
                EntityManager.AddComponentData(edge, rule);
            }

            MarkParkingLanes(edge);

            ParkingRuleFlags banned = rule.m_Flags & ParkingRuleFlags.BanBoth;
            if (banned != 0 && Mod.Setting != null && Mod.Setting.EvictOnBan)
                QueueEviction(edge, banned);
        }

        /// <summary>
        /// Moves cars parked on banned parking lanes away.
        /// The game's FixParkingLocationSystem first tries to put a car back in place without checking the ban,
        /// so ParkedCar.m_Lane is cleared to skip that step and the old lane is passed as FixParkingLocation.m_ChangeLane.
        /// The game then removes the car from that lane's LaneObject list and looks for a nearby space that is not banned;
        /// if none is found it falls back to the game's own handling (the car becomes Unspawned, as when a road is demolished).
        /// </summary>
        private void EvictParkedCars(Entity edge, ParkingRuleFlags sides)
        {
            if (!EntityManager.Exists(edge) || !EntityManager.HasBuffer<SubLane>(edge))
                return;

            var cars = new NativeList<Entity>(Allocator.Temp);
            var lanes = new NativeList<Entity>(Allocator.Temp);

            DynamicBuffer<SubLane> subLanes = EntityManager.GetBuffer<SubLane>(edge, isReadOnly: true);
            for (int i = 0; i < subLanes.Length; i++)
            {
                Entity lane = subLanes[i].m_SubLane;
                if (!EntityManager.HasComponent<ParkingLane>(lane) || !EntityManager.HasBuffer<LaneObject>(lane))
                    continue;
                ParkingLane parkingLane = EntityManager.GetComponentData<ParkingLane>(lane);
                if ((parkingLane.m_Flags & ParkingLaneFlags.ParkingDisabled) == 0 || ParkingStats.IsVirtual(parkingLane))
                    continue;
                ParkingRuleFlags laneSide = ParkingStats.IsRightSide(parkingLane) ? ParkingRuleFlags.BanRight : ParkingRuleFlags.BanLeft;
                if ((sides & laneSide) == 0)
                    continue;

                DynamicBuffer<LaneObject> objects = EntityManager.GetBuffer<LaneObject>(lane, isReadOnly: true);
                for (int j = 0; j < objects.Length; j++)
                {
                    Entity car = objects[j].m_LaneObject;
                    if (EntityManager.HasComponent<ParkedCar>(car) &&
                        !EntityManager.HasComponent<FixParkingLocation>(car) &&
                        !EntityManager.HasComponent<Deleted>(car) &&
                        EntityManager.GetComponentData<ParkedCar>(car).m_Lane == lane)
                    {
                        cars.Add(car);
                        lanes.Add(lane);
                    }
                }
            }

            // Collect first, then modify: structural changes invalidate buffers
            for (int i = 0; i < cars.Length; i++)
            {
                Entity car = cars[i];
                ParkedCar parked = EntityManager.GetComponentData<ParkedCar>(car);
                parked.m_Lane = Entity.Null;
                EntityManager.SetComponentData(car, parked);
                // m_ResetLocation = the vehicle itself: no position reset, just find a new space (as the game's AI systems do when parking)
                EntityManager.AddComponentData(car, new FixParkingLocation(lanes[i], car));
            }
            // FixParkingLocationSystem only picks up FixParkingLocation on entities that also have Updated
            // (its query is All = Updated, Any = ParkingLane / SpawnLocation / FixParkingLocation), as the game's ReleaseCar does
            if (cars.Length > 0)
                EntityManager.AddComponent<Updated>(cars.AsArray());

            if (cars.Length > 0)
            {
                // Cars are moved in Modification5 of this frame; let the game recompute free space on these lanes in ModificationEnd
                MarkParkingLanes(edge);
                Mod.log.Info($"Evicted {cars.Length} parked car(s) from {edge}");
            }

            cars.Dispose();
            lanes.Dispose();
        }

        /// <summary>
        /// Versions before this fix added FixParkingLocation without Updated, so the game never moved those cars and they
        /// stayed with ParkedCar.m_Lane = Null. Only cars in exactly that state are repaired, so the game's own pending
        /// FixParkingLocation (which keeps a valid lane) is left alone.
        /// </summary>
        private void RepairStuckCars()
        {
            using NativeArray<Entity> candidates = m_StuckCarQuery.ToEntityArray(Allocator.Temp);
            var cars = new NativeList<Entity>(candidates.Length, Allocator.Temp);
            for (int i = 0; i < candidates.Length; i++)
            {
                if (EntityManager.GetComponentData<ParkedCar>(candidates[i]).m_Lane == Entity.Null)
                    cars.Add(candidates[i]);
            }

            if (cars.Length > 0)
            {
                EntityManager.AddComponent<Updated>(cars.AsArray());
                Mod.log.Info($"Repaired {cars.Length} parked car(s) waiting to be moved");
            }
            cars.Dispose();
        }

        /// <summary>
        /// Adds PathfindUpdated to the segment's parking lanes, which triggers the game's recalculation and our override.
        /// Updated is not used because it would trigger FixParkingLocationSystem and many other systems.
        /// </summary>
        private void MarkParkingLanes(Entity edge)
        {
            if (!EntityManager.HasBuffer<SubLane>(edge))
                return;

            DynamicBuffer<SubLane> subLanes = EntityManager.GetBuffer<SubLane>(edge, isReadOnly: true);
            var targets = new NativeList<Entity>(subLanes.Length, Allocator.Temp);
            for (int i = 0; i < subLanes.Length; i++)
            {
                Entity lane = subLanes[i].m_SubLane;
                // Lanes that already have Updated will be recalculated anyway; skip them as the game does
                if (EntityManager.HasComponent<ParkingLane>(lane) &&
                    !EntityManager.HasComponent<Updated>(lane) &&
                    !EntityManager.HasComponent<PathfindUpdated>(lane))
                {
                    targets.Add(lane);
                }
            }

            if (targets.Length > 0)
                EntityManager.AddComponent<PathfindUpdated>(targets.AsArray());
            targets.Dispose();
        }
    }
}
