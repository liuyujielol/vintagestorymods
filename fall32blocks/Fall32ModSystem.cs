using Vintagestory.API.Common;

namespace Fall32Blocks
{
    /// <summary>
    /// 模组入口。
    ///
    /// 职责边界：
    ///  - 只在服务端加载（<see cref="ShouldLoad"/>）。液体模拟本来就在服务端跑，
    ///    客户端只负责渲染，因此客户端没有安装本模组也能正常进入服务器；
    ///    单机模式下游戏内嵌的服务端同样满足 EnumAppSide.Server，会自动生效。
    ///  - 负责读配置、写默认配置、安装 Harmony 补丁。
    ///  - 不做任何逐帧逻辑，所有实际工作都在 <see cref="Fall32Patch"/> 的前缀里，
    ///    由游戏自身的液体更新回调驱动，天然是事件驱动、无空转开销。
    /// </summary>
    public class Fall32ModSystem : ModSystem
    {
        /// <summary>配置文件名（不包含路径）。</summary>
        private const string ConfigFile = "fall32blocks.json";

        /// <summary>
        /// 只在服务端加载。
        ///
        /// 防止：客户端也去安装 Harmony 补丁。客户端虽然也会跑一部分方块行为代码，
        /// 但液体扩散的权威计算在服务端；在客户端打补丁既无意义，
        /// 又可能与其它模组的补丁顺序产生不可预期的交互。
        /// </summary>
        public override bool ShouldLoad(EnumAppSide side)
        {
            return side == EnumAppSide.Server;
        }

        /// <summary>
        /// 模组启动入口，在游戏进入 LoadAssets 阶段时调用。
        ///
        /// 选择 Start 而不是 StartServerSide 的原因：
        /// 补丁必须在任何液体开始流动之前安装完毕，而 Start 早于世界加载，
        /// 这样即使是“刚进服就已有的瀑布”也不会漏掉补丁。
        /// </summary>
        public override void Start(ICoreAPI api)
        {
            // ---- 读取配置 ----
            Fall32Config config = api.LoadModConfig<Fall32Config>(ConfigFile);

            if (config == null)
            {
                // 首次运行：写一份默认配置文件，方便管理员之后编辑。
                // 注意这里先写文件再用内存里的默认对象，避免因文件写入失败而中断启动。
                api.StoreModConfig(new Fall32Config(), ConfigFile);
                config = new Fall32Config();
                api.Logger.Notification("[fall32blocks] 已生成默认配置 {0}", ConfigFile);
            }

            if (!config.Enabled)
            {
                api.Logger.Notification("[fall32blocks] 配置中已禁用（Enabled=false），不安装补丁");
                return;
            }

            // ---- 安装补丁 ----
            Fall32Patch.Apply(api, config);
        }
    }
}
