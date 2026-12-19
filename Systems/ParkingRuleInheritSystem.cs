using Colossal.Mathematics;
using Game;
using Game.Common;
using Game.Net;
using Game.Tools;
using RoadsideParking.Components;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace RoadsideParking.Systems
{
    /// <summary>
    /// When a road is split (a new road connected in the middle), a node is moved, etc., the game deletes the old segments
    /// and creates new ones, and the rules would be lost. In the same frame this system matches newly created segments
    /// with deleted segments that have a rule. If a new segment lies on an old one, the rule is copied, with left and right
    /// swapped when the direction is reversed.
    ///
    /// Runs in Modification1: tools have finished creating/deleting in the ApplyTool phase, Created / Deleted stay until
    /// the end of the frame, and ParkingRuleSystem applies rules to the new lanes later in ModificationEnd.
    /// </summary>
    public partial class ParkingRuleInheritSystem : GameSystemBase
    {
        /// <summary>Maximum distance (meters) from a new segment's sample points to an old segment's center line to count as the same road.</summary>
        private const float kMaxDistance = 2f;

        private EntityQuery m_CreatedQuery;
        private EntityQuery m_DeletedRuleQuery;

        protected override void OnCreate()
        {
            base.OnCreate();
            m_CreatedQuery = GetEntityQuery(new EntityQueryDesc
            {
                All = new[] { ComponentType.ReadOnly<Created>(), ComponentType.ReadOnly<Edge>(), ComponentType.ReadOnly<Road>(), ComponentType.ReadOnly<Curve>() },
                None = new[] { ComponentType.ReadOnly<Temp>(), ComponentType.ReadOnly<Deleted>(), ComponentType.ReadOnly<ParkingRule>() },
            });
            m_DeletedRuleQuery = GetEntityQuery(new EntityQueryDesc
            {
                All = new[] { ComponentType.ReadOnly<Deleted>(), ComponentType.ReadOnly<ParkingRule>(), ComponentType.ReadOnly<Curve>() },
                None = new[] { ComponentType.ReadOnly<Temp>() },
            });
            RequireForUpdate(m_CreatedQuery);
            RequireForUpdate(m_DeletedRuleQuery);
        }

        protected override void OnUpdate()
        {
            using NativeArray<Entity> created = m_CreatedQuery.ToEntityArray(Allocator.Temp);
            using NativeArray<Entity> deleted = m_DeletedRuleQuery.ToEntityArray(Allocator.Temp);
            using NativeArray<Curve> deletedCurves = m_DeletedRuleQuery.ToComponentDataArray<Curve>(Allocator.Temp);
            using NativeArray<ParkingRule> deletedRules = m_DeletedRuleQuery.ToComponentDataArray<ParkingRule>(Allocator.Temp);

            var targets = new NativeList<Entity>(Allocator.Temp);
            var rules = new NativeList<ParkingRule>(Allocator.Temp);

            for (int i = 0; i < created.Length; i++)
            {
                Bezier4x3 curve = EntityManager.GetComponentData<Curve>(created[i]).m_Bezier;
                if (TryFindSource(curve, deletedCurves, out int source, out bool reversed))
                {
                    targets.Add(created[i]);
                    rules.Add(reversed ? deletedRules[source].Swapped() : deletedRules[source]);
                }
            }

            for (int i = 0; i < targets.Length; i++)
                EntityManager.AddComponentData(targets[i], rules[i]);

            if (targets.Length > 0)
                Mod.log.Info($"Inherited parking rules to {targets.Length} new segment(s)");

            targets.Dispose();
            rules.Dispose();
        }

        /// <summary>
        /// The points at 1/4, 1/2 and 3/4 of the new segment must all lie on the same old segment.
        /// Checking only the midpoint could match a new road that merely crosses the old one.
        /// </summary>
        private static bool TryFindSource(Bezier4x3 curve, NativeArray<Curve> candidates, out int source, out bool reversed)
        {
            source = -1;
            reversed = false;
            float best = float.MaxValue;

            for (int c = 0; c < candidates.Length; c++)
            {
                Bezier4x2 old = candidates[c].m_Bezier.xz;
                float worst = 0f;
                float tMid = 0f;
                for (int k = 1; k <= 3; k++)
                {
                    float2 p = MathUtils.Position(curve, k * 0.25f).xz;
                    float d = MathUtils.Distance(old, p, out float t);
                    worst = math.max(worst, d);
                    if (k == 2)
                        tMid = t;
                }

                if (worst <= kMaxDistance && worst < best)
                {
                    best = worst;
                    source = c;
                    float2 newDir = MathUtils.Tangent(curve, 0.5f).xz;
                    float2 oldDir = MathUtils.Tangent(old, tMid);
                    reversed = math.dot(newDir, oldDir) < 0f;
                }
            }
            return source >= 0;
        }
    }
}
