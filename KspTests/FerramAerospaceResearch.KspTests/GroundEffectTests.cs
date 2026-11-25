using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ferram4;
using KspTest;
using UnityEngine;

namespace FerramAerospaceResearch.KspTests
{
    public static class GroundEffectTests
    {
        private const double Speed = 80;
        private const double AoA = 4;

        private sealed class Sample
        {
            public double Time, Speed, AoA, Clearance, VerticalSpeed, Pitch, Bank, Lift, Drag, PitchMoment, RollMoment;
            public double Cl, CdInduced, CdProfile;
        }

        // Explicit so normal builds and routine in-game runs do not collect flight telemetry.
        [UITest(Kind = "Measure", Explicit = true, StartsAt = StartState.Flight, Craft = Far.Plane,
                CraftDir = "SPH", LaunchSite = "Runway", TimeoutSec = 900)]
        public static IEnumerator GroundEffect_OnOffFlight(TestContext ctx)
        {
            bool saved = WingGroundEffect.Enabled;
            Assert.True(saved, "ground effect starts enabled");
            var flight = new List<string>
            {
                "case,enabled,seconds,speed_mps,aoa_deg,radar_m,root_alt_m,wing_h_over_b,vs_mps,pitch_deg,bank_deg,q_kpa,lift_kn,drag_kn,pitch_knm,roll_knm"
            };
            var wingsLog = new List<string>
            {
                "case,enabled,seconds,wing_id,part,side,clearance_m,span_m,h_over_b,cl_local,cl_vessel,cd_induced,cd_profile,stall"
            };
            var failures = new List<string>();
            try
            {
                WingGroundEffect.Enabled = false;
                yield return Wait.Seconds(5);
                yield return FlightTests.Airborne(Far.At(0, 650, AoA, speedMs: Speed));
                Vessel v = FlightGlobals.ActiveVessel;
                Assert.True(v.mainBody.ocean && v.terrainAltitude <= 0, "test craft is over the sea");
                FARWingAerodynamicModel[] wings = v.parts.SelectMany(p => p.Modules.OfType<FARWingAerodynamicModel>()).ToArray();
                FARWingAerodynamicModel[] main = wings.Where(w => !(w is FARControllableSurface))
                                                       .OrderByDescending(w => w.S).Take(2).ToArray();
                Assert.Equal(2, main.Length, "two main wing panels");
                Assert.True(main.All(w => w.GroundEffectSpan > 0), "resolved main wing spans");
                ctx.Record("mainSpanM", main.Select(w => w.GroundEffectSpan).ToArray());

                foreach (var point in new[]
                {
                    (name: "far", height: 2.6, bank: 0.0, hold: true),
                    (name: "medium", height: 0.55, bank: 0.0, hold: true),
                    (name: "near", height: 0.24, bank: 0.0, hold: true),
                    (name: "bankLeft", height: 0.43, bank: -12.0, hold: false),
                    (name: "bankRight", height: 0.43, bank: 12.0, hold: false),
                    (name: "freeGlide", height: 0.60, bank: 0.0, hold: false)
                })
                {
                    var off = new List<Sample>();
                    var on = new List<Sample>();
                    int frames = point.hold ? 20 : point.bank != 0 ? 12 : 100;
                    foreach (bool enabled in new[] { false, true })
                    {
                        ctx.Step($"{point.name}, ground effect {(enabled ? "on" : "off")}");
                        yield return Fly(v, point.name, point.height, point.bank, point.hold, enabled, frames,
                                         main, wings, flight, wingsLog, enabled ? on : off);
                    }

                    // For force comparisons use only paired ticks with closely matched measured conditions.
                    var pairs = off.Zip(on, (a, b) => (off: a, on: b))
                                   .Where(p => Math.Abs(p.on.Speed - p.off.Speed) < 0.6 &&
                                               Math.Abs(p.on.AoA - p.off.AoA) < 0.2 &&
                                               Math.Abs(p.on.Clearance - p.off.Clearance) < 0.035 &&
                                               Math.Abs(p.on.Bank - p.off.Bank) < 1).ToArray();
                    if (pairs.Length < (point.hold ? 10 : 3))
                    {
                        failures.Add($"{point.name}: matched measurements ({pairs.Length}); off/on samples {off.Count}/{on.Count}");
                        continue;
                    }
                    double deltaCl = pairs.Average(p => p.on.Cl - p.off.Cl);
                    double deltaCdInduced = pairs.Average(p => p.on.CdInduced - p.off.CdInduced);
                    double deltaCdProfile = pairs.Average(p => p.on.CdProfile - p.off.CdProfile);
                    ctx.Record(point.name, new Dictionary<string, object>
                    {
                        ["matched"] = pairs.Length,
                        ["hOverB"] = pairs.Average(p => p.off.Clearance),
                        ["speed"] = pairs.Average(p => p.off.Speed),
                        ["aoa"] = pairs.Average(p => p.off.AoA),
                        ["maxSpeedDifference"] = pairs.Max(p => Math.Abs(p.on.Speed - p.off.Speed)),
                        ["maxAoADifference"] = pairs.Max(p => Math.Abs(p.on.AoA - p.off.AoA)),
                        ["clOff"] = pairs.Average(p => p.off.Cl),
                        ["cdInducedOff"] = pairs.Average(p => p.off.CdInduced),
                        ["deltaCl"] = deltaCl,
                        ["deltaCdInduced"] = deltaCdInduced,
                        ["deltaCdProfile"] = deltaCdProfile,
                        ["deltaLiftKn"] = pairs.Average(p => p.on.Lift - p.off.Lift),
                        ["deltaDragKn"] = pairs.Average(p => p.on.Drag - p.off.Drag),
                        ["deltaPitchKnm"] = pairs.Average(p => p.on.PitchMoment - p.off.PitchMoment),
                        ["deltaRollKnm"] = pairs.Average(p => p.on.RollMoment - p.off.RollMoment),
                        ["commonSeconds"] = Math.Min(off.Last().Time, on.Last().Time)
                    });
                    if (point.name == "near" &&
                        !(deltaCl > 0.005 && deltaCdInduced < -0.0001 && Math.Abs(deltaCdProfile) < 0.00005))
                        failures.Add("near: expected more lift, less induced drag and stable profile drag");
                    if (point.name == "far" && (Math.Abs(deltaCl) > 0.002 || Math.Abs(deltaCdInduced) > 0.0001))
                        failures.Add("far: expected baseline lift and induced drag");
                }
                Assert.True(failures.Count == 0, string.Join(" | ", failures));
            }
            finally
            {
                WingGroundEffect.Enabled = saved;
                File.WriteAllLines(Path.Combine(ctx.ResultsDir, "ground-effect-flight.csv"), flight);
                File.WriteAllLines(Path.Combine(ctx.ResultsDir, "ground-effect-wings.csv"), wingsLog);
            }
        }

        private static IEnumerator Fly(Vessel v, string name, double height, double bank, bool hold, bool enabled, int frames,
                                       FARWingAerodynamicModel[] main, FARWingAerodynamicModel[] wings,
                                       List<string> flight, List<string> wingsLog, List<Sample> into)
        {
            var tick = new WaitForFixedUpdate();
            WingGroundEffect.Enabled = false;
            Vector3d up = v.upAxis;
            Vector3d heading = Vector3d.Exclude(up, v.srf_velocity).normalized;
            Vector3d velocity = Speed * heading - (name == "freeGlide" ? 2 : 0) * up;
            Vector3 bankUp = Quaternion.AngleAxis((float)bank, (Vector3)velocity.normalized) * (Vector3)up;
            double span = main.Average(w => w.GroundEffectSpan);
            // KSP refreshes its floating reference frame and cached velocity after a move.
            // Set up high enough to settle that state before moving the last few meters.
            MoveToAltitude(v, span * height + 5, up);
            for (int i = 0; i < 6; ++i)
                yield return tick;

            for (int i = 0; i < 8; ++i)
            {
                v.ChangeWorldVelocity(velocity - v.srf_velocity);
                SetAttitude(v, velocity, bankUp);
                yield return tick;
            }
            double offset = main.Average(w => Vector3d.Dot(w.AerodynamicCenter - (Vector3d)v.vesselTransform.position, up));
            MoveToAltitude(v, Math.Max(2, span * height - offset), up);

            // Give KSP and FAR a few steps to refresh cached altitude and forces after moving the craft.
            for (int i = 0; i < 3; ++i)
            {
                SetAttitude(v, velocity, bankUp);
                yield return tick;
            }

            WingGroundEffect.Enabled = enabled;
            SetAttitude(v, velocity, bankUp);
            double start = Planetarium.GetUniversalTime();
            for (int i = 0; i < frames; ++i)
            {
                if (hold)
                    Flight.TorqueHoldAoA(AoA);
                yield return tick;
                if (v.radarAltitude < 1.3 || v.Splashed || v.parts.Any(p => p.submergedPortion > 0))
                    break;
                Assert.True(FarApi.FlightForceAndTorque(v, out Vector3 force, out Vector3 moment), "FAR flight forces");

                Vector3 flow = (Vector3)v.srf_velocity.normalized;
                Vector3 nose = v.ReferenceTransform.up;
                Vector3 roof = -v.ReferenceTransform.forward;
                Vector3 liftDir = Vector3.ProjectOnPlane(roof, flow).normalized;
                var sample = new Sample
                {
                    Time = Planetarium.GetUniversalTime() - start,
                    Speed = v.srfSpeed, AoA = Flight.AoA, VerticalSpeed = v.verticalSpeed,
                    Pitch = Math.Asin(Mathf.Clamp(Vector3.Dot(nose, (Vector3)v.upAxis), -1, 1)) * Mathf.Rad2Deg,
                    Bank = Vector3.SignedAngle(Vector3.ProjectOnPlane((Vector3)v.upAxis, nose), roof, nose),
                    Clearance = main.Average(w => v.mainBody.GetAltitude(w.AerodynamicCenter) / w.GroundEffectSpan),
                    Lift = Vector3.Dot(force, liftDir), Drag = -Vector3.Dot(force, flow),
                    PitchMoment = Vector3.Dot(moment, FarApi.PitchUpAxis(v)), RollMoment = Vector3.Dot(moment, nose),
                    Cl = main.Average(w => VesselLiftCoefficient(w, liftDir)),
                    CdInduced = main.Average(w => w.CdInduced), CdProfile = main.Average(w => w.CdProfile)
                };
                into.Add(sample);
                flight.Add(FormattableString.Invariant(
                    $"{name},{enabled},{sample.Time:R},{sample.Speed:R},{sample.AoA:R},{v.radarAltitude:R},{v.altitude:R},{sample.Clearance:R},{sample.VerticalSpeed:R},{sample.Pitch:R},{sample.Bank:R},{v.dynamicPressurekPa:R},{sample.Lift:R},{sample.Drag:R},{sample.PitchMoment:R},{sample.RollMoment:R}"));
                foreach (FARWingAerodynamicModel w in wings)
                {
                    if (w.isShielded || !(w.GroundEffectSpan > 0))
                        continue;
                    double wingAltitude = v.mainBody.GetAltitude(w.AerodynamicCenter);
                    double side = Vector3d.Dot(w.AerodynamicCenter - (Vector3d)v.vesselTransform.position, v.ReferenceTransform.right);
                    wingsLog.Add(FormattableString.Invariant(
                        $"{name},{enabled},{sample.Time:R},{w.part.persistentId},{w.part.name},{side:R},{wingAltitude:R},{w.GroundEffectSpan:R},{wingAltitude / w.GroundEffectSpan:R},{w.Cl:R},{VesselLiftCoefficient(w, liftDir):R},{w.CdInduced:R},{w.CdProfile:R},{w.GetStall():R}"));
                }
            }
        }

        // Mirrored panels can use opposite signs in their local lift coefficients.
        private static double VesselLiftCoefficient(FARWingAerodynamicModel wing, Vector3 liftDirection) =>
            wing.Cl * Vector3d.Dot(wing.GetLiftDirection(), liftDirection);

        private static void MoveToAltitude(Vessel v, double altitude, Vector3d up)
        {
            Vector3d position = v.vesselTransform.position;
            v.SetPosition(position + (altitude - v.mainBody.GetAltitude(position)) * up);
        }

        private static void SetAttitude(Vessel v, Vector3d velocity, Vector3 up)
        {
            Flight.PointAtAoA(AoA, velocity, up);
            foreach (Part p in v.parts)
                if (p.Rigidbody != null)
                    p.Rigidbody.angularVelocity = Vector3.zero;
        }
    }
}
