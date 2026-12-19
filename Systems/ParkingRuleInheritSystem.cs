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
    /// 道路被切斷（中間接新路）、移動節點等操作時，原版會刪掉舊路段、建立新路段，規則會跟著消失。
    /// 這個系統在同一幀找出「新建的路段」與「帶規則、正被刪除的舊路段」，
    /// 新路段若落在舊路段上（幾何重疊），就把規則複製過去；方向相反時左右對調。
    ///
    /// 排在 Modification1：工具在 ApplyTool phase 已建立/刪除完畢，Created / Deleted 標記保留到本幀結束，
    /// 而新車道要到 ModificationEnd 才由 ParkingRuleSystem 套用規則，時間來得及。
    /// </summary>
    public partial class ParkingRuleInheritSystem : GameSystemBase
    {
        /// <summary>新路段的取樣點離舊路段中心線多遠以內，算是同一條路（公尺）。</summary>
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
        /// 新路段在 1/4、1/2、3/4 處的點都要落在同一條舊路段上，才算是由它切出來的。
        /// 只看中點的話，與舊路相交的新路也可能被誤判。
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
