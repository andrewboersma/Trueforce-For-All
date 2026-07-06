// Center stability (sixth wheel test: buzz at center + hands-off ring).
// CenterSoftDir must have zero slope at dead center — that's the whole
// fix — while preserving saturation and symmetry. UtilizationFloor must
// zero the noise fuzz and keep u = 1 meaning the limit.

using System;
using TrueforceForAll.Core;
using Xunit;

namespace TrueforceForAll.Core.Tests
{
    public class CenterStabilityTests
    {
        [Fact]
        public void CenterSoftDir_ZeroSlopeAtCenter()
        {
            // The linear ramp gave slope 1 here (0.05 → 0.05). The S-curve
            // must be nearly flat: slip noise lands on a dead spot.
            double nearCenter = ModeBComposer.CenterSoftDir(0.05);
            Assert.True(Math.Abs(nearCenter) < 0.01,
                $"expected near-zero at raw=0.05, got {nearCenter}");
        }

        [Fact]
        public void CenterSoftDir_SaturatesAndIsOdd()
        {
            Assert.Equal(1.0, ModeBComposer.CenterSoftDir(1.0), 12);
            Assert.Equal(-1.0, ModeBComposer.CenterSoftDir(-1.0), 12);
            Assert.Equal(1.0, ModeBComposer.CenterSoftDir(3.0), 12);    // clamped
            Assert.Equal(
                -ModeBComposer.CenterSoftDir(0.4),
                ModeBComposer.CenterSoftDir(-0.4), 12);
            Assert.Equal(0.0, ModeBComposer.CenterSoftDir(0.0), 12);
        }

        [Fact]
        public void CenterSoftDir_MonotoneThroughTheBlendBand()
        {
            double prev = -1.0;
            for (double r = -1.0; r <= 1.0001; r += 0.05)
            {
                double v = ModeBComposer.CenterSoftDir(r);
                Assert.True(v >= prev - 1e-12, $"non-monotone at raw={r}");
                prev = v;
            }
        }

        [Fact]
        public void UtilizationFloor_ZeroesNoiseAndKeepsTheLimit()
        {
            Assert.Equal(0.0, ModeBComposer.UtilizationFloor(0.0), 12);
            Assert.Equal(0.0, ModeBComposer.UtilizationFloor(0.04), 12);  // below floor
            Assert.Equal(1.0, ModeBComposer.UtilizationFloor(1.0), 12);   // limit preserved
            // Above the floor the curve is continuous from zero.
            double justOver = ModeBComposer.UtilizationFloor(0.06);
            Assert.InRange(justOver, 0.0, 0.02);
        }
    }
}
