using System.Collections.Generic;
using ferram4;
using FerramAerospaceResearch.FARAeroComponents;
using FerramAerospaceResearch.Threading;
using KSPCommunityFixes;
using UnityEngine;

namespace FerramAerospaceResearch
{
    /// <summary>Flight inputs for reconstructing an approximate pressure field outside FAR.</summary>
    public static class FARCondensation
    {
        public readonly struct Atmosphere
        {
            public readonly double PressurePa, TemperatureK, Mach;
            public readonly long GeometryVersion;
            public readonly float PhysicsTime;

            internal Atmosphere(Vessel vessel, long geometryVersion, float physicsTime)
            {
                PressurePa = vessel.staticPressurekPa * 1000;
                TemperatureK = vessel.atmosphericTemperature;
                Mach = vessel.mach;
                GeometryVersion = geometryVersion;
                PhysicsTime = physicsTime;
            }
        }

        /// <summary>One aerodynamic contribution, with velocity and lift in the owning part's frame.</summary>
        public readonly struct Load
        {
            public readonly Part Part;
            public readonly Vector3 VelocityMps, LiftKN;
            public readonly float DynamicPressureKPa, ReferenceAreaM2, AoARadians, Stall;
            public readonly bool IsWing;

            internal Load(Part part, Vector3 velocity, Vector3 force, float density, float area,
                          bool isWing, float aoa = 0, float stall = 0)
            {
                Part = part;
                VelocityMps = velocity;
                LiftKN = force - Vector3.Project(force, velocity);
                DynamicPressureKPa = 0.0005f * density * velocity.sqrMagnitude;
                ReferenceAreaM2 = area;
                IsWing = isWing;
                AoARadians = aoa;
                Stall = stall;
            }

            internal bool IsValid => DynamicPressureKPa > 0 && DynamicPressureKPa < float.PositiveInfinity &&
                                     ReferenceAreaM2 > 0 && ReferenceAreaM2 < float.PositiveInfinity &&
                                     LiftKN.sqrMagnitude < float.PositiveInfinity &&
                                     Mathf.Abs(AoARadians) <= Mathf.PI && Mathf.Abs(Stall) < float.PositiveInfinity;
        }

        /// <summary>
        /// Copies dry-air loads from completed live physics work into a caller-owned list. Call on the
        /// Unity main thread after FixedUpdate. A missing contribution is distinct from valid zero lift.
        /// </summary>
        public static bool TryRead(Vessel vessel, List<Load> loads, out Atmosphere air)
        {
            air = default;
            loads.Clear();
            if (!MainThread.IsMainThread || !HighLogic.LoadedSceneIsFlight || !FlightGlobals.ready ||
                !vessel || !vessel.loaded || vessel.packed || vessel.atmDensity <= 0 || !vessel.mainBody)
                return false;

            FARVesselAero aero = vessel.GetComponent<FARVesselAero>();
            if (!aero || !aero.isActiveAndEnabled || !aero.HasEverValidVoxelization())
                return false;

            float tick = Time.fixedTime;
            air = new Atmosphere(vessel, aero.SnapshotVersion, tick);
            if (!(air.PressurePa > 0 && air.PressurePa < double.PositiveInfinity &&
                  air.TemperatureK > 0 && air.TemperatureK < double.PositiveInfinity &&
                  air.Mach >= 0 && air.Mach < double.PositiveInfinity))
                return false;
            aero.ReadCondensationLoads(tick, loads);
            return loads.Count != 0;
        }

        /// <summary>
        /// Gets a wing's analytical root LE, root TE, tip TE and tip LE in the owning part's frame.
        /// Call on the Unity main thread with an array of at least four entries.
        /// </summary>
        public static bool TryGetPlanform(Part part, Vector3[] corners)
        {
            if (!MainThread.IsMainThread || !part || !part.partTransform || corners == null || corners.Length < 4)
                return false;
            FARWingAerodynamicModel wing = part.FindModuleImplementingFast<FARWingAerodynamicModel>();
            if (wing == null || !(wing.S > 0))
                return false;

            wing.PlanformCorners(corners);
            Transform transform = part.partTransform;
            for (int i = 0; i < 4; i++)
                corners[i] = transform.InverseTransformPoint(corners[i]);
            return true;
        }

        /// <summary>
        /// Identifies the connected wing for condensation geometry. A hinged surface can
        /// share its host's outline. Resolve again after a geometry change.
        /// </summary>
        public static Part GetWingRoot(Part part)
        {
            if (!MainThread.IsMainThread || !part)
                return null;
            return part.FindModuleImplementingFast<FARWingAerodynamicModel>()?.WingInteraction?.CondensationWingRoot();
        }
    }
}
