using System;
using TrueforceForAll.Core;
using Xunit;

namespace TrueforceForAll.Core.Tests
{
    // Phase 4 Mode B per-axle composition: cornering-weight multiplier and
    // rear-breakaway counter torque on top of the pure SatForceModel term.
    public class ModeBComposerTests
    {
        [Fact]
        public void ZeroGains_PassesSatThrough()
        {
            double f = ModeBComposer.Compose(
                satSigned: 0.4, dir: 1.0, uFront: 0.5, uRear: 1.4,
                latG: 1.0, latGain: 0.0, counterGain: 0.0, trail01: 1.0);
            Assert.Equal(0.4, f, 10);
        }

        [Fact]
        public void CorneringWeight_ScalesWithLatG_AndCaps()
        {
            double flat = ModeBComposer.Compose(0.3, 1, 0.6, 0.6, 0.0, 0.8, 0, 1);
            double oneG = ModeBComposer.Compose(0.3, 1, 0.6, 0.6, 1.0, 0.8, 0, 1);
            Assert.Equal(0.3, flat, 10);                 // no lat accel: unchanged
            Assert.Equal(0.3 * (1 + 0.8), oneG, 10);     // 1 g: full gain applied

            // Beyond the cap the multiplier stops growing (kerb-spike guard).
            double capped = ModeBComposer.Compose(0.3, 1, 0.6, 0.6, ModeBComposer.LatGCap, 0.8, 0, 1);
            double insane = ModeBComposer.Compose(0.3, 1, 0.6, 0.6, 5.0, 0.8, 0, 1);
            Assert.Equal(capped, insane, 10);
        }

        [Fact]
        public void CorneringWeight_PreservesSign()
        {
            double left  = ModeBComposer.Compose(-0.3, -1, 0.6, 0.6, 1.0, 0.8, 0, 1);
            double right = ModeBComposer.Compose( 0.3,  1, 0.6, 0.6, 1.0, 0.8, 0, 1);
            Assert.Equal(-right, left, 10);
        }

        [Fact]
        public void Counter_SilentWhenRearWithinFront()
        {
            // Understeer or neutral: rear utilization at or below front adds nothing.
            double f = ModeBComposer.Compose(0.2, 1, 1.2, 0.8, 0, 0, counterGain: 0.6, trail01: 1);
            Assert.Equal(0.2, f, 10);
        }

        [Fact]
        public void Counter_AddsInDirDirection_OnRearBreakaway()
        {
            // Oversteer: rear well past front, front still gripping.
            double baseF = ModeBComposer.Compose(0.15, 1, 0.5, 1.3, 0, 0, 0.0, 1);
            double catchF = ModeBComposer.Compose(0.15, 1, 0.5, 1.3, 0, 0, 0.6, 1);
            Assert.Equal(0.15, baseF, 10);
            Assert.Equal(0.15 + 0.6 * 0.8, catchF, 10);  // over = 1.3-0.5 = 0.8

            // Excess beyond OverCap saturates.
            double deep = ModeBComposer.Compose(0.15, 1, 0.5, 3.0, 0, 0, 0.6, 1);
            Assert.Equal(0.15 + 0.6 * ModeBComposer.OverCap, deep, 10);
        }

        [Fact]
        public void Counter_GatedByTrailRamp_QuietAtStandstill()
        {
            // Launch wheelspin at a stop: huge rear excess, but trail 0 → no torque.
            double f = ModeBComposer.Compose(0.0, 0.5, 0.1, 2.0, 0, 0, 0.8, trail01: 0);
            Assert.Equal(0.0, f, 10);
        }

        [Fact]
        public void Counter_FollowsDirSign()
        {
            double pos = ModeBComposer.Compose(0, 1.0, 0.4, 1.2, 0, 0, 0.5, 1);
            double neg = ModeBComposer.Compose(0, -1.0, 0.4, 1.2, 0, 0, 0.5, 1);
            Assert.Equal(-pos, neg, 10);
        }

        [Fact]
        public void Output_ClampedToUnitRange()
        {
            double hi = ModeBComposer.Compose(0.9, 1, 0.5, 2.0, 1.5, 2.0, 1.5, 1);
            double lo = ModeBComposer.Compose(-0.9, -1, 0.5, 2.0, 1.5, 2.0, 1.5, 1);
            Assert.Equal(1.0, hi, 10);
            Assert.Equal(-1.0, lo, 10);
        }

        [Fact]
        public void NegativeInputs_TreatedAsZeroGains()
        {
            // Defensive: negative gains/latG never invert or explode the force.
            double f = ModeBComposer.Compose(0.3, 1, 0.6, 1.2, -1.0, -0.8, -0.5, 1);
            Assert.Equal(0.3, f, 10);
        }
    }
}
