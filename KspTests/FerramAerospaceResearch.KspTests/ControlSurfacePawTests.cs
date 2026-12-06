using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using ferram4;
using KspTest;
using UnityEngine;

namespace FerramAerospaceResearch.KspTests
{
    public static class ControlSurfacePawTests
    {
        private static readonly string[] Expected = { "pitch", "yaw", "roll", "authorityLimiter", "deployAngle", "deploy" };

        private static IEnumerator SetDegrees(Part part, string field, float value)
        {
            var item = Paw.FindFieldItem<UIPartActionFloatRange>(part, field);
            Assert.NotNull(item, "native float slider: " + field);
            var range = (UI_FloatRange)item.Field.uiControlEditor;
            float normalized = Mathf.InverseLerp(range.minValue, range.maxValue, value);
            item.slider.value = normalized;
            yield return Wait.Frames(2);
            Assert.Near(value, item.Field.GetValue<float>(item.Field.host), 0.51, field + " after native slider change");
        }

        private static readonly FieldInfo NativeDeflection = typeof(ModuleControlSurface).GetField("deflection",
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

        private static float Extension(ModuleAeroSurface brake) =>
            (float)NativeDeflection.GetValue(brake) * (brake.brakeDeployInvert ? -1 : 1);

        private static IEnumerator WaitForExtension(ModuleAeroSurface brake, float expected)
        {
            yield return Wait.Until(() => Math.Abs(Extension(brake) - expected) < 0.6f, 10,
                $"airbrake model reaches {expected} degrees", shot: false,
                detail: () => $"actual {Extension(brake):F2} degrees");
        }

        internal static void CheckAirbrakeRanges(FARControlSurfacePAW paw, ModuleAeroSurface brake)
        {
            float travel = Math.Abs(brake.ctrlSurfaceRange);
            float deployment = FARControlSurfacePAW.AirbrakeDeploymentLimit(travel, brake.aeroDeployAngleLimits.y);
            foreach (UI_Scene scene in new[] { UI_Scene.Editor, UI_Scene.Flight })
            {
                UI_FloatRange Range(string name)
                {
                    BaseField field = paw.Fields[name];
                    return (UI_FloatRange)(scene == UI_Scene.Editor ? field.uiControlEditor : field.uiControlFlight);
                }
                Assert.Near(0, Range("authorityLimiter").minValue, 1e-5, "authority minimum");
                Assert.Near(travel, Range("authorityLimiter").maxValue, 1e-5, "authority maximum in " + scene);
                Assert.Near(0, Range("deployAngle").minValue, 1e-5, "one-way deploy minimum in " + scene);
                Assert.Near(deployment, Range("deployAngle").maxValue, 1e-5, "deploy maximum in " + scene);
                foreach (string axis in new[] { "pitch", "yaw", "roll" })
                {
                    Assert.Near(0, Range(axis).minValue, 1e-5, axis + " minimum in " + scene);
                    Assert.Near(paw.authorityLimiter > 0 ? paw.authorityLimiter : 0.5, Range(axis).maxValue, 1e-5, axis + " maximum in " + scene);
                    Assert.Equal(paw.authorityLimiter > 0, Range(axis).controlEnabled, axis + " enabled state in " + scene);
                }
            }
        }

        [UITest(Kind = "Check", StartsAt = StartState.Sph, Craft = "Mallard", TimeoutSec = 600)]
        public static IEnumerator Editor_UnifiedControlSurfacePAW(TestContext ctx)
        {
            yield return Far.WaitForEditorVoxels();
            yield return Far.Settled("Mallard");
            Assert.True(StockSurfaceControlMixer.IsInstalled, "stock control surface mixer installed");
            Part farPart = Paw.CurrentParts().First(p => p.FindModuleImplementing<FARControllableSurface>() != null &&
                                                        p.symmetryCounterparts.Count > 0);
            Part airbrake = Paw.CurrentParts().First(p => p.FindModuleImplementing<ModuleAeroSurface>() != null);
            foreach (Part p in new[] { farPart, airbrake })
            {
                var paw = p.FindModuleImplementing<FARControlSurfacePAW>();
                Assert.NotNull(paw, p.partInfo.title + " has the unified PAW");
                Assert.True((paw.Actions[nameof(FARControlSurfacePAW.ToggleDeploy)].actionGroup & KSPActionGroup.Brakes) != 0,
                            "default Brakes binding");
                Assert.Near(0, paw.deployAngle, 1e-5, "unconfigured deployment angle defaults to zero");
                yield return Paw.Open(p);
                UIPartActionWindow window = Paw.Window(p);
                string[] visible = window.ListItems.OfType<UIPartActionFieldItem>()
                    .Where(f => ReferenceEquals(f.PartModule, paw) || f.PartModule is FARControllableSurface)
                    .Select(f => f.Field.name).ToArray();
                ctx.Record(p.partInfo.name + "-paw", Paw.Dump(p));
                bool isFar = p == farPart;
                string[] expected = isFar ? new[] { "massMultiplier", "curWingMass" }.Concat(Expected).ToArray() : Expected;
                Assert.Equal(string.Join(",", expected), string.Join(",", visible), "exact field order");
                Assert.True(!window.ListItems.OfType<UIPartActionFieldItem>().Any(f =>
                    f.PartModule is ModuleControlSurface && Expected.Contains(f.Field.name)),
                    "no duplicate legacy control surface fields");
                if (isFar)
                {
                    var wing = p.FindModuleImplementing<FARControllableSurface>();
                    Assert.Equal("Mass-Strength Multiplier", wing.Fields["massMultiplier"].guiName, "unitless multiplier label");
                    Assert.Equal("Current Wing Mass", wing.Fields["curWingMass"].guiName, "expanded mass label");
                    float initialMass = wing.curWingMass, initialMultiplier = wing.massMultiplier;
                    float changedMultiplier = Math.Min(4, initialMultiplier * 1.5f);
                    yield return SetDegrees(p, "massMultiplier", changedMultiplier);
                    yield return Wait.Until(() => Math.Abs(wing.curWingMass - initialMass * changedMultiplier / initialMultiplier) <
                        Math.Max(1e-5, initialMass * 0.01), 10, "wing mass follows native slider", shot: false);
                    yield return SetDegrees(p, "massMultiplier", initialMultiplier);
                }
                else
                    CheckAirbrakeRanges(paw, p.FindModuleImplementing<ModuleAeroSurface>());
                yield return Snap.Shot(ctx, p == farPart ? "far-paw-initial" : "airbrake-paw-initial");

                float authority = Math.Min(20, ((UI_FloatRange)paw.Fields[nameof(paw.authorityLimiter)].uiControlEditor).maxValue);
                Assert.True(authority >= 10, "surface has meaningful control authority");
                yield return SetDegrees(p, "authorityLimiter", authority);
                yield return SetDegrees(p, "pitch", authority);
                yield return SetDegrees(p, "yaw", isFar ? -authority : authority);
                yield return SetDegrees(p, "roll", authority / 2);
                yield return SetDegrees(p, "authorityLimiter", authority / 2);
                Assert.Near(authority / 2, paw.pitch, 0.51, "positive pitch clamped");
                Assert.Near((isFar ? -1 : 1) * authority / 2, paw.yaw, 0.51, "yaw clamped");
                if (!isFar)
                    CheckAirbrakeRanges(paw, p.FindModuleImplementing<ModuleAeroSurface>());
                yield return SetDegrees(p, "authorityLimiter", authority);
                Assert.Near(authority / 2, paw.pitch, 0.51, "pitch is not rescaled upward");
                Assert.Near((isFar ? -1 : 1) * authority / 2, paw.yaw, 0.51, "yaw is not rescaled upward");
                Assert.Near(authority / 2, paw.roll, 0.51, "roll is not rescaled upward");
                foreach (Part twin in p.symmetryCounterparts)
                {
                    var other = twin.FindModuleImplementing<FARControlSurfacePAW>();
                    Assert.NotNull(other, "symmetry counterpart has PAW");
                    Assert.Near(paw.pitch, other.pitch, 0.51, "symmetry counterpart pitch");
                    Assert.Near(paw.yaw, other.yaw, 0.51, "symmetry counterpart yaw");
                    Assert.Near(paw.roll, other.roll, 0.51, "symmetry counterpart roll");
                }
                yield return SetDegrees(p, "deployAngle", isFar ? -10 : 30);
                yield return Paw.SetToggle(p, "deploy", true);
                if (p.FindModuleImplementing<FARControllableSurface>() is FARControllableSurface far)
                {
                    Assert.Near(100 * paw.pitch / paw.authorityLimiter, far.pitchaxis, 0.01, "FAR backend percent");
                    Assert.Near(10, Math.Abs(far.ControlDeflection), 0.51, "signed deployed editor deflection");
                }
                if (p.FindModuleImplementing<ModuleAeroSurface>() is ModuleAeroSurface brake)
                {
                    CheckAirbrakeRanges(paw, brake);
                    foreach (string axis in new[] { "pitch", "yaw", "roll" })
                    {
                        BaseField field = paw.Fields[axis];
                        field.SetValue(-10f, paw);
                        field.uiControlEditor.onFieldChanged(field, 0f);
                        Assert.Near(0, field.GetValue<float>(paw), 1e-5, "negative " + axis + " rejected");
                    }
                    Assert.True(brake.ignorePitch && brake.ignoreYaw && brake.ignoreRoll, "zero axes disabled in backend");
                    Assert.True(brake.deploy, "stock backend deploys");
                    Assert.Near(30, brake.aeroDeployAngle, 0.51, "stock backend uses positive deploy angle");
                    yield return WaitForExtension(brake, 30);
                    yield return SetDegrees(p, "authorityLimiter", 5);
                    yield return WaitForExtension(brake, 30);
                    yield return SetDegrees(p, "authorityLimiter", 0);
                    CheckAirbrakeRanges(paw, brake);
                    yield return SetDegrees(p, "deployAngle", paw.MaximumDeployment);
                    yield return WaitForExtension(brake, paw.MaximumDeployment);
                    yield return SetDegrees(p, "deployAngle", 0);
                    yield return WaitForExtension(brake, 0);
                    // A negative value from an older save or external setter is also rejected.
                    paw.deployAngle = -10;
                    BaseField deployField = paw.Fields["deployAngle"];
                    deployField.uiControlEditor.onFieldChanged(deployField, 0f);
                    Assert.Near(0, paw.deployAngle, 1e-5, "negative legacy deployment clamped to zero");
                    yield return SetDegrees(p, "authorityLimiter", authority);
                    yield return SetDegrees(p, "deployAngle", 30);
                    yield return WaitForExtension(brake, 30);
                }
                yield return Snap.Shot(ctx, p == farPart ? "far-paw-final" : "airbrake-paw-final");
                paw.ToggleDeploy(new KSPActionParam(KSPActionGroup.Brakes, KSPActionType.Deactivate));
                Assert.True(!paw.deploy, "Brakes release retracts the surface");
                paw.ToggleDeploy(new KSPActionParam(KSPActionGroup.Brakes, KSPActionType.Activate));
                Assert.True(paw.deploy, "Brakes activation deploys the surface");
                Paw.Close(p);
            }
        }
    }
}
