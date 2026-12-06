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

        [Theory]
        [InlineData(-15f, 10f, 0f)]
        [InlineData(-5f, 10f, 0f)]
        [InlineData(5f, 10f, 5f)]
        [InlineData(15f, 10f, 10f)]
        [InlineData(10f, 0f, 0f)]
        public void AirbrakeAxisLimitsAreNonnegativeAndClamped(float angle, float limit, float expected)
        {
            Assert.Equal(expected, FARControlSurfacePAW.ClampAxis(angle, limit, oneWay: true));
        }

        [Fact]
        public void RaisingAirbrakeAuthorityDoesNotRestoreClampedAngle()
        {
            float positive = FARControlSurfacePAW.ClampAxis(15, 10, oneWay: true);
            float negative = FARControlSurfacePAW.ClampAxis(-15, 10, oneWay: true);
            Assert.Equal(10f, FARControlSurfacePAW.ClampAxis(positive, 20, oneWay: true));
            Assert.Equal(0f, FARControlSurfacePAW.ClampAxis(negative, 20, oneWay: true));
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

        [Theory]
        [InlineData(70f, 0f, 70f)]
        [InlineData(70f, 100f, 70f)]
        [InlineData(70f, 45f, 45f)]
        [InlineData(70f, float.NaN, 70f)]
        public void AirbrakeDeployLimitsUseNominalTravel(float travel, float configuredUpper, float expected)
        {
            Assert.Equal(expected, FARControlSurfacePAW.AirbrakeDeploymentLimit(travel, configuredUpper));
        }

        [Theory]
        [InlineData(-10f, 70f, true, 0f)]
        [InlineData(-10f, 70f, false, -10f)]
        [InlineData(100f, 70f, true, 70f)]
        [InlineData(30f, 70f, true, 30f)]
        public void DeploymentIsSignedOnlyForTwoWaySurfaces(float requested, float travel, bool oneWay, float expected)
        {
            Assert.Equal(expected, FARControlSurfacePAW.ClampDeployment(requested, travel, oneWay));
        }

        [Theory]
        [InlineData(-10f, false, 0f)]
        [InlineData(90f, false, 70f)]
        [InlineData(10f, true, 0f)]
        [InlineData(-90f, true, -70f)]
        [InlineData(30f, false, 30f)]
        [InlineData(-30f, true, -30f)]
        public void AirbrakeActuatorIsBoundedInItsAuthoredDirection(float angle, bool inverted, float expected)
        {
            Assert.Equal(expected, FARControlSurfacePAW.ClampAirbrakeTravel(angle, 70, inverted));
        }
    }
}
