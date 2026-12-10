using System;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace Fall32Blocks
{
    /// <summary>
    /// 上游追溯工具：从某个即将生成的水方块出发，沿水流反方向回溯，
    /// 求出它距离“最上游水面”的累计垂直落差。
    ///
    /// 为什么需要这类：Vintage Story 的液体模型里没有“这条水下落了多少格”的记录。
    /// 下落水的 level 被硬编码为 6（见下方说明），瀑布从顶到底每一格都是 water-d-6，
    /// 只靠方块本身无法判断落差，必须自己去数。
    ///
    /// 为什么是“累计”而不是“连续”：水可以从悬崖落下 20 格、在平台上横流 5 格、
    /// 再落下 20 格。若只数连续下落，两次都只有 20，永远到不了 32；
    /// 累计落差则按“源头高度 - 当前位置高度”计算，水平段不参与但也清零。
    /// </summary>
    public static class LiquidTrace
    {
        /// <summary>瀑布下落方块在变体中的固定片段，例如 water-d-6 的 "-d-"。</summary>
        private const string FallingMarker = "-d-";

        /// <summary>
        /// 判断一个方块是否属于“水家族”（普通水或急流）。
        ///
        /// 只认 water- / rapidwater- 前缀，原因：
        ///  1) saltwater 的 liquidCode 是 "saltwater"，与淡水是两种液体，
        ///     盐水瀑布不应该被转成急流，也不该被当作上游继续追溯；
        ///  2) lava / 其他液体同理；
        ///  3) 用前缀而不是 LiquidCode，是为了把 saltwater 一并排除（它的 liquidCode 不同）。
        ///
        /// 注意：Block 可能为 null（区块未加载时 GetBlock 返回 null），此时返回 false，
        /// 追溯会安全停止，结果只会“低估落差”，不会误产出急流。
        /// </summary>
        public static bool IsWaterFamily(Block block)
        {
            string path = block?.Code?.Path;
            if (path == null) return false;

            return path.StartsWith("water-", StringComparison.Ordinal)
                || path.StartsWith("rapidwater-", StringComparison.Ordinal);
        }

        /// <summary>
        /// 判断是否为“下落”变体（water-d-6 / rapidwater-d-6 等）。
        /// 横向流动水（water-n-5）与静水（water-still-7）都不算。
        /// </summary>
        public static bool IsFalling(Block block)
        {
            string path = block?.Code?.Path;
            return path != null && path.IndexOf(FallingMarker, StringComparison.Ordinal) >= 0;
        }

        /// <summary>
        /// 计算 pos 位置相对其上游水面的累计垂直落差。
        ///
        /// 追溯规则（按优先级）：
        ///  1) 正上方是同族水 → 视为上游，向上走一格；
        ///     但如果正上方是 level 7 的水（still-7 源，或悬空源被改写的 d-7），
        ///     说明已经抵达源头/水面，记下它的 y 后立即停止。
        ///  2) 否则在四个水平方向找 level 更高的同族水（level 更高 = 更靠近源头）→ 走过去，高度不变。
        ///  3) 两者都不存在 → 停止。
        ///
        /// 返回值 = 最上游方块 y - pos.y。
        ///
        /// 关键防护（每条都对应一个曾经踩到或推演出的坑）：
        ///  - level 7 终止：没有这一条时，一个 35 格深的静水池在底部开洞排水，
        ///    下落水会向上穿过整池 still-7 直达水面，把“水深”误判成“落差”，
        ///    导致洞口下方第一格就变成急流。实测复现过，见项目 README。
        ///  - maxSteps 兜底：病态水流（超长河道、环形结构）下保证方法一定会返回，
        ///    不会阻塞服务器主线程。
        ///  - 只读不写：整个过程不修改世界，任何异常都不会损坏存档。
        ///  - 区块未加载时 GetBlock 返回 null，IsWaterFamily 返回 false，
        ///    追溯提前结束，落差被低估 → 宁可不变急流，也不误变。
        /// </summary>
        /// <param name="world">世界访问器，用于读取方块。</param>
        /// <param name="pos">即将被写入水的目标位置。</param>
        /// <param name="maxSteps">最多向上追溯的步数。</param>
        /// <returns>累计垂直落差（格）。找不到上游时返回本次已累计的高度差（通常为 0）。</returns>
        public static int CumulativeDrop(IWorldAccessor world, BlockPos pos, int maxSteps)
        {
            if (world == null || pos == null) return 0;

            IBlockAccessor ba = world.BlockAccessor;
            if (ba == null) return 0;

            BlockPos cur = pos.Copy();
            Block curBlock = ba.GetBlock(cur, BlockLayersAccess.Fluid);

            // topY 记录“目前能追溯到的最上游方块的 y”，最终用它减 pos.y。
            int topY = cur.Y;

            for (int step = 0; step < maxSteps; step++)
            {
                // ---- 规则 1：优先向上（垂直上游）----
                var upPos = new BlockPos(cur.X, cur.Y + 1, cur.Z);
                Block up = ba.GetBlock(upPos, BlockLayersAccess.Fluid);

                if (IsWaterFamily(up))
                {
                    // 到源头/水面就停：still-7（湖泊、水池、水源方块）
                    // 或 d-7（悬空水源被 updateOwnFlowDir 改写成的下落源）。
                    // 这一步防止“水池深度”被算成“落差”。
                    if (up.LiquidLevel >= 7)
                    {
                        topY = upPos.Y;
                        break;
                    }

                    cur = upPos;
                    curBlock = up;
                    topY = upPos.Y;
                    continue;
                }

                // ---- 规则 2：水平上游 ----
                // 只在垂直方向断掉时才尝试。液体每水平流一格 level 减 1，
                // 因此“level 比我高”的邻居就是我的上游。
                int curLevel = curBlock?.LiquidLevel ?? 0;
                BlockFacing bestFacing = null;
                Block bestBlock = null;

                foreach (BlockFacing f in BlockFacing.HORIZONTALS)
                {
                    var nPos = new BlockPos(cur.X + f.Normali.X, cur.Y, cur.Z + f.Normali.Z);
                    Block n = ba.GetBlock(nPos, BlockLayersAccess.Fluid);

                    if (!IsWaterFamily(n)) continue;
                    if (n.LiquidLevel > curLevel)
                    {
                        bestFacing = f;
                        bestBlock = n;
                        break;
                    }
                }

                if (bestBlock == null)
                {
                    // 既没有垂直上游也没有水平上游：水源断开（例如被方块截断），停止。
                    break;
                }

                cur = new BlockPos(cur.X + bestFacing.Normali.X, cur.Y, cur.Z + bestFacing.Normali.Z);
                curBlock = bestBlock;
                topY = cur.Y; // 水平移动不改变高度，这行只是保持一致
            }

            return topY - pos.Y;
        }
    }
}
