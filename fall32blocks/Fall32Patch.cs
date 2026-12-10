using System;
using System.Reflection;
using HarmonyLib;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace Fall32Blocks
{
    /// <summary>
    /// 核心补丁：拦截液体的“落地方块决定”环节，把达到累计落差的下落水改写成急流。
    ///
    /// 为什么选这个方法：
    ///   BlockBehaviorFiniteSpreadingLiquid.SpreadLiquid(int blockId, BlockPos pos, IWorldAccessor world)
    ///   是游戏里**所有液体方块最终落地**的唯一出口 —— 向下扩散、水平扩散、
    ///   寻找水源后扩散全部调用它，而且它同时拿到了“要放的方块 id”和“目标坐标”，
    ///   正好满足“在生成的瞬间决定方块类型”的要求。
    ///
    /// 为什么不能事后替换（这是本模组设计上的核心约束）：
    ///   实测：把瀑布中间某一格单独 SetBlock 成 rapidwater-d-6，并触发邻居更新，
    ///   20 秒后这一格会被上游的 water-d-6 重新覆盖回普通水。
    ///   原因是两者 level 相同（都是 6），CanSpreadIntoBlock 判定同类且 level 不低于我方，
    ///   急流无法再反向覆盖回来。所以必须在生成的那一刻就写对类型，不能事后修补。
    /// </summary>
    public static class Fall32Patch
    {
        /// <summary>目标类型的完整名称（私有方法，避免编译期直接引用 VSSurvivalMod）。</summary>
        private const string TargetType = "Vintagestory.GameContent.BlockBehaviorFiniteSpreadingLiquid";

        /// <summary>目标方法名。</summary>
        private const string TargetMethod = "SpreadLiquid";

        /// <summary>
        /// 下落急流的方块编码。
        /// 游戏里 GetFallingLiquidBlockId 固定返回 &lt;code&gt;-d-6：
        /// 下落水的 level 恒为 6，不随高度衰减，所以这里也固定用 d-6。
        /// </summary>
        private const string RapidFallingCode = "rapidwater-d-6";

        /// <summary>Harmony 实例 id，便于在日志/调试器里区分本模组的补丁。</summary>
        private const string HarmonyId = "fall32blocks.patch";

        private static int threshold;
        private static int maxSteps;
        private static bool logConversions;
        private static ICoreAPI api;

        /// <summary>补丁是否已安装，防止 Start 被重复调用时重复打补丁。</summary>
        private static bool applied;

        /// <summary>异常只完整记录一次，避免坏水流把日志刷爆。</summary>
        private static bool errorLogged;

        /// <summary>
        /// 安装补丁。找不到目标方法时**只记录错误并放弃**，绝不抛异常：
        /// 这样在游戏版本不匹配（例如 1.23 改了方法名）时，模组会安静地不生效，
        /// 而不是让服务器启动失败。
        /// </summary>
        public static void Apply(ICoreAPI coreApi, Fall32Config config)
        {
            if (applied) return;

            api = coreApi;

            // 阈值至少为 1；MaxTraceSteps 至少要够追到阈值，否则阈值调大后永远触发不了。
            threshold = Math.Max(1, config.FallDistance);
            maxSteps = Math.Max(threshold + 8, config.MaxTraceSteps);
            logConversions = config.LogConversions;

            MethodInfo target = AccessTools.Method(TargetType + ":" + TargetMethod);
            if (target == null)
            {
                api.Logger.Error(
                    "[fall32blocks] 找不到 {0}.{1}，本模组未生效（游戏版本可能不兼容）",
                    TargetType, TargetMethod);
                return;
            }

            try
            {
                var harmony = new Harmony(HarmonyId);
                harmony.Patch(
                    target,
                    prefix: new HarmonyMethod(typeof(Fall32Patch).GetMethod(
                        nameof(Prefix), BindingFlags.Public | BindingFlags.Static)));
            }
            catch (Exception e)
            {
                api.Logger.Error("[fall32blocks] 安装补丁失败，本模组未生效: {0}", e);
                return;
            }

            applied = true;
            api.Logger.Notification(
                "[fall32blocks] 已生效：累计落差 >= {0} 格的下落水将变为急流（最多追溯 {1} 步）",
                threshold, maxSteps);
        }

        /// <summary>
        /// 补丁前缀。保持极薄：只做异常隔离，具体逻辑在 <see cref="Rewrite"/>。
        ///
        /// 为什么要 try/catch：
        ///  SpreadLiquid 在液体更新回调里被调用，属于服务器主线程的常规流程。
        ///  这里抛出任何异常都会被游戏当作“液体系统崩溃”，轻则该次扩散被丢弃，
        ///  重则刷出大量错误日志甚至影响区块保存。
        ///  捕获后记录一次并放行，让原版逻辑照常执行 —— 最坏结果只是“这次没变急流”，
        ///  而不是“液体系统坏了”。
        /// </summary>
        public static void Prefix(ref int blockId, BlockPos pos, IWorldAccessor world)
        {
            try
            {
                Rewrite(ref blockId, pos, world);
            }
            catch (Exception e)
            {
                if (!errorLogged)
                {
                    errorLogged = true;
                    api?.Logger.Error("[fall32blocks] 转换过程中出现异常，已忽略（仅记录一次）: {0}", e);
                }
            }
        }

        /// <summary>
        /// 实际改写逻辑。按“由便宜到昂贵”的顺序逐层过滤，让绝大多数液体更新在这里立刻返回：
        ///
        ///  1) blockId 合法性检查         —— 空方块直接跳过
        ///  2) 只处理 water- 前缀         —— 排除 saltwater / lava / 其它模组液体
        ///  3) 只处理 *-d-* 下落变体      —— 水平流动水与静水不参与，避免影响正常水面
        ///  4) 快速预检：正上方必须有水    —— 瀑布柱内部上方必有水；孤立的 d 方块直接跳过，
        ///                                   避免无谓的完整追溯（性能）
        ///  5) 累计落差追溯               —— 核心判定
        ///  6) 解析目标急流方块并改写 id   —— 只在确实需要时做一次 GetBlock
        /// </summary>
        private static void Rewrite(ref int blockId, BlockPos pos, IWorldAccessor world)
        {
            // ---- 1) 非法输入 ----
            // blockId <= 0 表示“放空气”，不是液体，直接返回。
            if (blockId <= 0 || world == null || pos == null) return;

            Block target = world.GetBlock(blockId);
            string path = target?.Code?.Path;
            if (path == null) return;

            // ---- 2) 只处理普通水 ----
            // 用 StartsWith("water-") 而不是 "包含 water"，目的：
            //   - 排除 saltwater-*（盐水是另一种液体，不应被急流化）；
            //   - 排除 lava / boilingwater / glacierice 等；
            //   - 排除其它模组可能的 xxxwater 前缀。
            if (!path.StartsWith("water-", StringComparison.Ordinal)) return;

            // ---- 3) 只处理下落水 ----
            // 只改写 water-d-*，不碰 water-still-* 与 water-<dir>-*。
            // 这样：
            //   - 静态水体、湖泊、水平河段不会被改动；
            //   - 急流一旦生成，会通过上游 code 派生自然向下游传播，无需本模组再插手。
            if (path.IndexOf("-d-", StringComparison.Ordinal) < 0) return;

            // ---- 4) 快速预检 ----
            // 下落水柱中，除了最顶端，正上方必定还有水。
            // 若正上方不是水，说明这里并不是“竖直水流内部”（例如孤立的 d 方块），
            // 直接放弃，省掉一次最长 maxSteps 步的追溯。
            var upPos = new BlockPos(pos.X, pos.Y + 1, pos.Z);
            Block up = world.BlockAccessor.GetBlock(upPos, BlockLayersAccess.Fluid);
            if (!LiquidTrace.IsWaterFamily(up)) return;

            // ---- 5) 累计落差判定 ----
            // 返回“最上游水面 y - pos.y”。找不到源头时只会更小，不会误判成更大。
            int drop = LiquidTrace.CumulativeDrop(world, pos, maxSteps);
            if (drop < threshold) return;

            // ---- 6) 改写为急流 ----
            // 每次转换才查询一次方块表；方块不存在（被其它模组删掉）时保持原样。
            Block rapid = world.GetBlock(new AssetLocation("game", RapidFallingCode));
            if (rapid == null)
            {
                // 只在第一次缺失时提示，避免刷屏。
                if (!errorLogged)
                {
                    errorLogged = true;
                    api?.Logger.Error("[fall32blocks] 找不到方块 {0}，请确认游戏版本", RapidFallingCode);
                }
                return;
            }

            if (rapid.Id == blockId) return; // 已经是急流，无需处理

            blockId = rapid.Id;

            if (logConversions)
            {
                api?.Logger.Debug("[fall32blocks] ({0},{1},{2}) 累计落差 {3}，转换为急流",
                    pos.X, pos.Y, pos.Z, drop);
            }
        }
    }
}
