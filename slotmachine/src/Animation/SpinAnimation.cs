using Vintagestory.API.Common;

namespace SlotMachine.Animation
{
    /// <summary>
    /// Client-side control of the four reel animations.
    ///
    /// The shape animations use <c>onAnimationEnd: Hold</c>: when a spin finishes, the
    /// running animation stays active on its last frame so the reels keep showing the
    /// result. Before the next spin starts, the whole animation state must be reset, not
    /// just removed from <see cref="AnimationUtil.activeAnimationsByAnimCode"/>.
    ///
    /// Why: <see cref="AnimatorBase"/> owns one <see cref="RunningAnimation"/> per animation
    /// code. When the old animation is removed from the active dictionary and a new one is
    /// added within the same client tick, the animator never observes the intermediate
    /// "stopped" state. Starting the same animation again then sees an already active
    /// running animation with the same code CRC and keeps it on its held last frame, so the
    /// second spin shows no motion. Stopping the <see cref="RunningAnimation"/> explicitly
    /// forces the next <see cref="AnimatorBase.OnFrame"/> call to start it from frame 0.
    /// </summary>
    public static class SpinAnimation
    {
        public const string ThreeGears = "spin-gears";
        public const string ThreeTurnips = "spin-turnips";
        public const string ThreeLocusts = "spin-locusts";
        public const string Mixed = "spin-mixed";

        public static readonly string[] Codes =
        {
            ThreeGears, ThreeTurnips, ThreeLocusts, Mixed
        };

        public static string CodeFor(SlotOutcome outcome)
        {
            switch (outcome)
            {
                case SlotOutcome.ThreeGears: return ThreeGears;
                case SlotOutcome.ThreeTurnips: return ThreeTurnips;
                case SlotOutcome.ThreeLocusts: return ThreeLocusts;
                default: return Mixed;
            }
        }

        /// <summary>
        /// Stops all spin animations in the active dictionary and resets the matching
        /// animator states, including any animation that is currently held on its last frame.
        /// </summary>
        public static void Reset(AnimationUtil util)
        {
            if (util == null) return;

            foreach (string code in Codes)
            {
                util.StopAnimation(code);
                util.animator?.GetAnimationState(code)?.Stop();
            }
        }

        /// <summary>
        /// Resets any held or running spin and starts the animation for <paramref name="outcome"/>.
        /// Returns false when the renderer for this block entity is not ready yet; callers must
        /// not add an animation in that case because the Animatable behavior would hide the
        /// normal static chunk mesh while no animation renderer exists.
        /// </summary>
        public static bool Start(AnimationUtil util, SlotOutcome outcome)
        {
            if (util?.animator == null) return false;

            Reset(util);

            string code = CodeFor(outcome);
            AnimationMetaData meta = new AnimationMetaData
            {
                Animation = code,
                Code = code,
                Weight = 1f,
                AnimationSpeed = 1f
            }.Init();
            return util.StartAnimation(meta);
        }
    }
}
