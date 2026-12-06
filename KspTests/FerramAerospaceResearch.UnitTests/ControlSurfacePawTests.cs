using Xunit;

namespace FerramAerospaceResearch.UnitTests
{
    public class ControlSurfacePawTests
    {
        [Theory]
        [InlineData(15f, 10f, 10f)]
        [InlineData(-15f, 10f, -10f)]
        [InlineData(5f, 10f, 5f)]
        [InlineData(-5f, 10f, -5f)]
        [InlineData(10f, 0f, 0f)]
        public void AxisLimitsAreSignedAndClamped(float angle, float limit, float expected)
        {
            Assert.Equal(expected, FARControlSurfacePAW.ClampAxis(angle, limit));
        }

        [Fact]
        public void RaisingAuthorityDoesNotRestorePreviouslyClampedAngle()
        {
            float pitch = FARControlSurfacePAW.ClampAxis(15, 10);
            float yaw = FARControlSurfacePAW.ClampAxis(-15, 10);
            Assert.Equal(10f, FARControlSurfacePAW.ClampAxis(pitch, 20));
            Assert.Equal(-10f, FARControlSurfacePAW.ClampAxis(yaw, 20));
            Assert.Equal(50f, FARControlSurfacePAW.ToPercent(pitch, 20));
            Assert.Equal(-50f, FARControlSurfacePAW.ToPercent(yaw, 20));
        }

        [Theory]
        [InlineData(10f, 20f, 0.5f)]
        [InlineData(-10f, 20f, -0.5f)]
        [InlineData(20f, 20f, 1f)]
        [InlineData(-30f, 20f, -1f)]
        [InlineData(10f, 0f, 0f)]
        public void StockAndFarMixersUseTheSameAbsoluteGain(float angle, float authority, float expected)
        {
            Assert.Equal(expected, FARControlSurfacePAW.AxisFactor(angle, authority));
            Assert.Equal(expected * 100, FARControlSurfacePAW.ToPercent(angle, authority));
        }
    }
}
