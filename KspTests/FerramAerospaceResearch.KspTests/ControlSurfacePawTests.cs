using System;
using System.Collections;
using System.Linq;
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
                    .Where(f => ReferenceEquals(f.PartModule, paw)).Select(f => f.Field.name).ToArray();
                ctx.Record(p.partInfo.name + "-paw", Paw.Dump(p));
                Assert.Equal(string.Join(",", Expected), string.Join(",", visible), "exact field order");
                Assert.True(!window.ListItems.OfType<UIPartActionFieldItem>().Any(f =>
                    f.PartModule is FARControllableSurface ||
                    f.PartModule is ModuleControlSurface && Expected.Contains(f.Field.name)),
                    "no duplicate legacy control surface fields");
                yield return Snap.Shot(ctx, p == farPart ? "far-paw-initial" : "airbrake-paw-initial");

                float authority = Math.Min(20, ((UI_FloatRange)paw.Fields[nameof(paw.authorityLimiter)].uiControlEditor).maxValue);
                Assert.True(authority >= 10, "surface has meaningful control authority");
                yield return SetDegrees(p, "authorityLimiter", authority);
                yield return SetDegrees(p, "pitch", authority);
                yield return SetDegrees(p, "yaw", -authority);
                yield return SetDegrees(p, "roll", authority / 2);
                yield return SetDegrees(p, "authorityLimiter", authority / 2);
                Assert.Near(authority / 2, paw.pitch, 0.51, "positive pitch clamped");
                Assert.Near(-authority / 2, paw.yaw, 0.51, "negative yaw clamped");
                yield return SetDegrees(p, "authorityLimiter", authority);
                Assert.Near(authority / 2, paw.pitch, 0.51, "pitch is not rescaled upward");
                Assert.Near(-authority / 2, paw.yaw, 0.51, "yaw is not rescaled upward");
                foreach (Part twin in p.symmetryCounterparts)
                {
                    var other = twin.FindModuleImplementing<FARControlSurfacePAW>();
                    Assert.NotNull(other, "symmetry counterpart has PAW");
                    Assert.Near(paw.pitch, other.pitch, 0.51, "symmetry counterpart pitch");
                    Assert.Near(paw.yaw, other.yaw, 0.51, "symmetry counterpart yaw");
                }
                yield return SetDegrees(p, "deployAngle", -10);
                yield return Paw.SetToggle(p, "deploy", true);
                if (p.FindModuleImplementing<FARControllableSurface>() is FARControllableSurface far)
                {
                    Assert.Near(100 * paw.pitch / paw.authorityLimiter, far.pitchaxis, 0.01, "FAR backend percent");
                    Assert.Near(10, Math.Abs(far.ControlDeflection), 0.51, "signed deployed editor deflection");
                }
                if (p.FindModuleImplementing<ModuleAeroSurface>() is ModuleAeroSurface brake)
                {
                    Assert.True(brake.deploy, "stock backend deploys");
                    Assert.Near(-10, brake.aeroDeployAngle, 0.51, "stock backend uses signed deploy angle");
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
