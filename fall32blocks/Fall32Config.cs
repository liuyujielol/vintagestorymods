namespace Fall32Blocks
{
    /// <summary>
    /// 模组配置。
    ///
    /// 首次启动时由 <see cref="Fall32ModSystem"/> 写入
    /// <c>&lt;dataPath&gt;/ModConfig/fall32blocks.json</c>，
    /// 修改后需要重启服务器/游戏才会生效（补丁在 Start 阶段一次性安装）。
    ///
    /// 所有属性都带默认值，因此配置文件缺字段、旧版本配置、手工删掉某一行时
    /// 反序列化仍会得到安全值，不会因为配置残缺导致模组失效或崩溃。
    /// </summary>
    public class Fall32Config
    {
        /// <summary>
        /// 总开关。设为 false 时完全不安装 Harmony 补丁，
        /// 游戏行为与未安装本模组完全一致（用于临时排查兼容性问题）。
        /// </summary>
        public bool Enabled { get; set; } = true;

        /// <summary>
        /// 累计垂直落差阈值（单位：格，即方块）。
        ///
        /// 语义：从最上游水面算起，水向下累计下降达到该值后，**再往下生成的下落水**
        /// 会被写成急流。默认 32，与模组名一致。
        ///
        /// 调参建议：
        ///  - 16 左右：容易触发，适合想让急流“白送一点”的服务器；
        ///  - 32 默认：需要真正垒出/挖出 32 格落差，有工程量但不算苛刻；
        ///  - 64 以上：只有大型工程或天然高瀑布才会触发。
        /// 小于 1 的非法值会在加载时被夹到 1。
        /// </summary>
        public int FallDistance { get; set; } = 32;

        /// <summary>
        /// 上游追溯的最大步数，防止病态水流（超长河道、环形结构）让追溯长期占用主线程。
        ///
        /// 实际生效值会被强制为 <c>max(FallDistance + 8, MaxTraceSteps)</c>：
        /// 保证阈值调大以后追溯步数仍然够用，不会出现“阈值 64 但只追 32 步”的矛盾。
        /// </summary>
        public int MaxTraceSteps { get; set; } = 256;

        /// <summary>
        /// 是否输出每一次成功转换的调试日志。
        ///
        /// 默认关闭：大型服务器上瀑布可能每秒触发很多次转换，
        /// 打开后会把日志刷满。仅在排查“为什么这里没变急流”时临时开启。
        /// </summary>
        public bool LogConversions { get; set; } = false;
    }
}
