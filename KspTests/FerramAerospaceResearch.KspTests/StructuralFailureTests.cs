using System.Collections;
using System.Linq;
using ferram4;
using FerramAerospaceResearch.FARAeroComponents;
using KspTest;
using UnityEngine;

namespace FerramAerospaceResearch.KspTests
{
    /// <summary>Structural failure guards must bypass even initialized, exceeded limits without suppressing aero forces.</summary>
    public static class StructuralFailureTests
    {
        [UITest(Kind = "Check", StartsAt = StartState.Flight, Craft = Far.Plane, CraftDir = "SPH", LaunchSite = "Runway", TimeoutSec = 900)]
        public static IEnumerator Behaviour_DisabledBodyStressFailure(TestContext ctx) => OverloadWithFailuresDisabled(ctx, legacyWing: false);

        [UITest(Kind = "Check", StartsAt = StartState.Flight, Craft = Far.Plane, CraftDir = "SPH", LaunchSite = "Runway", TimeoutSec = 900)]
        public static IEnumerator Behaviour_DisabledLegacyWingStressFailure(TestContext ctx) => OverloadWithFailuresDisabled(ctx, legacyWing: true);

        private static IEnumerator OverloadWithFailuresDisabled(TestContext ctx, bool legacyWing)
        {
            yield return Wait.Seconds(5);
            yield return FlightTests.Airborne(Far.At(0.5, 3000, 4));
            Vessel v = FlightGlobals.ActiveVessel;
            bool previousAllowFailures = FARDebugValues.allowStructuralFailures;
            Assert.True(previousAllowFailures, "structural failures initialized on (FAR's default)");

            Part wing = v.parts.Where(p => p.parent != null && p.children.Count == 0 && p.Modules.Contains<FARWingAerodynamicModel>())
                           .OrderByDescending(p => p.Modules.GetModule<FARWingAerodynamicModel>().S).FirstOrDefault();
            Assert.NotNull(wing, "an outboard wing panel");
            FARAeroPartModule aero = wing.Modules.GetModule<FARAeroPartModule>();
            FARWingAerodynamicModel model = wing.Modules.GetModule<FARWingAerodynamicModel>();
            double bodyStressXZ = Refl.Get<double>(aero, "partStressMaxXZ");
            double bodyForceY = Refl.Get<double>(aero, "partForceMaxY");
            double bodyForceXZ = Refl.Get<double>(aero, "partForceMaxXZ");
            double wingForceY = model.YmaxForce, wingForceXZ = model.XZmaxForce;
            int partsBefore = v.parts.Count, logBefore = FlightLogger.eventLog.Count;

            try
            {
                ctx.Step("Disable failures and overload only the selected stress path");
                FARDebugValues.allowStructuralFailures = false;
                // Isolate the two failure paths: the other path has effectively unlimited thresholds.
                Refl.Set(aero, "partForceMaxY", double.MaxValue);
                Refl.Set(aero, "partForceMaxXZ", legacyWing ? double.MaxValue : 0.0);
                if (!legacyWing)
                    Refl.Set(aero, "partStressMaxXZ", 0.0);
                model.YmaxForce = model.XZmaxForce = legacyWing ? 0.0 : double.MaxValue;

                for (int i = 0; i < 25; ++i)
                {
                    yield return new WaitForFixedUpdate();
                    Assert.True(wing && wing.vessel == v, "the overloaded panel stays attached with failures disabled");
                }

                Assert.Equal(partsBefore, v.parts.Count, "no parts lost while failures are disabled");
                Assert.True(!FlightLogger.eventLog.Skip(logBefore).Any(m => m.Contains(wing.partInfo.title)),
                            "no failure logged for the overloaded panel while disabled");
                if (legacyWing)
                {
                    Assert.Equal(0.0, model.YmaxForce, "the wing axial force limit is still zero");
                    Assert.Equal(0.0, model.XZmaxForce, "the wing lateral force limit is still zero");
                    Assert.True(model.worldSpaceForce.sqrMagnitude > 0, "wing aero force is still applied");
                }
                else
                {
                    Assert.Equal(0.0, Refl.Get<double>(aero, "partForceMaxXZ"), "the body lateral force limit is still zero");
                    Assert.True(aero.worldSpaceAeroForce.sqrMagnitude > 0, "body aero force is still applied");
                }

                // Positive control: these same limits must actually cause failure when the guard is enabled.
                ctx.Step("Re-enable failures without reinitializing the limits");
                FARDebugValues.allowStructuralFailures = true;
                yield return Wait.Until(() => wing.vessel != v, 10, "the overstressed panel to come off", shot: false);
                Assert.Equal(partsBefore - 1, v.parts.Count, "only the overloaded panel came off");
                Assert.True(FlightLogger.eventLog.Skip(logBefore).Any(m => m.Contains(wing.partInfo.title)),
                            "the flight log records the failure after re-enabling failures");
            }
            finally
            {
                FARDebugValues.allowStructuralFailures = previousAllowFailures;
                if (aero)
                {
                    Refl.Set(aero, "partStressMaxXZ", bodyStressXZ);
                    Refl.Set(aero, "partForceMaxY", bodyForceY);
                    Refl.Set(aero, "partForceMaxXZ", bodyForceXZ);
                }
                if (model)
                {
                    model.YmaxForce = wingForceY;
                    model.XZmaxForce = wingForceXZ;
                }
            }
        }
    }
}
