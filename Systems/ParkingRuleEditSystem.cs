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
        /// </summary>
        private readonly List<Entity> m_EvictNextFrame = new List<Entity>();
        private readonly List<Entity> m_EvictNow = new List<Entity>();
        private EntityQuery m_RuleQuery;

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
                m_EvictNow.AddRange(m_EvictNextFrame);
                m_EvictNextFrame.Clear();
                foreach (Entity edge in m_EvictNow)
                    EvictParkedCars(edge);
                m_EvictNow.Clear();
            }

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

            if ((rule.m_Flags & ParkingRuleFlags.BanBoth) != 0 && Mod.Setting != null && Mod.Setting.EvictOnBan &&
                !m_EvictNextFrame.Contains(edge))
                m_EvictNextFrame.Add(edge);
        }

        /// <summary>
        /// Moves cars parked on banned parking lanes away.
        /// The game's FixParkingLocationSystem first tries to put a car back in place without checking the ban,
        /// so ParkedCar.m_Lane is cleared to skip that step and the old lane is passed as FixParkingLocation.m_ChangeLane.
        /// The game then removes the car from that lane's LaneObject list and looks for a nearby space that is not banned;
        /// if none is found it falls back to the game's own handling (the car becomes Unspawned, as when a road is demolished).
        /// </summary>
        private void EvictParkedCars(Entity edge)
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
                if ((EntityManager.GetComponentData<ParkingLane>(lane).m_Flags & ParkingLaneFlags.ParkingDisabled) == 0)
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
