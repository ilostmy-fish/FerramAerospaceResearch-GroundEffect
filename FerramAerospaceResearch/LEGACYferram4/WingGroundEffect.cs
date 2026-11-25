using System;
using UnityEngine;

namespace ferram4
{
    /// <summary>A locally flat surface from KSP's cached radar altitude. Slopes and terrain changes across the wing are approximated.</summary>
    internal readonly struct WingGroundEffect
    {
        private const double MinHeightOverSpan = 0.075;
        private const double FadeHeightOverSpan = 1.5;
        private const double MaxHeightOverSpan = 2;
        private const int TableIntervals = 256;
        private const double TableScale = TableIntervals / (MaxHeightOverSpan - MinHeightOverSpan);
        private static readonly double[] DownwashRelief = MakeDownwashTable();

        // The in-game flight probe can compare both modes in the same build.
        internal static bool Enabled { get; set; } = true;

        private readonly Vector3d referencePosition;
        private readonly Vector3d up;
        private readonly double clearance;
        internal readonly bool Valid;

        internal WingGroundEffect(Vessel vessel)
        {
            clearance = vessel.radarAltitude;
            referencePosition = vessel.vesselTransform.position;
            up = vessel.upAxis;
            Valid = clearance >= 0 && !double.IsInfinity(clearance) && up.sqrMagnitude > 0;
        }

        internal bool TryGetCorrection(Vector3d wingCenter, Vector3 wingNormal, double span, double liftSlope,
                                       double aspectRatio, double mach, double stall,
                                       out double liftRatio, out double downwashRatio)
        {
            liftRatio = downwashRatio = 1;
            if (!(span > 0) || !(liftSlope > 0) || stall >= 1)
                return false;

            double height = (clearance + Vector3d.Dot(wingCenter - referencePosition, up)) / span;
            if (!(height < MaxHeightOverSpan))
                return false;

            double alignment = Math.Abs(Vector3d.Dot(wingNormal, up));
            // Near-vertical surfaces, separated flow and transonic flow fall outside this model.
            double weight = SmoothStep((alignment - 0.5) / (0.866 - 0.5)) *
                            (1 - SmoothStep((mach - 0.7) / 0.1)) *
                            (1 - SmoothStep(stall)) *
                            (1 - SmoothStep((height - FadeHeightOverSpan) / (MaxHeightOverSpan - FadeHeightOverSpan)));
            if (!(weight > 0))
                return false;

            double index = (Math.Max(height, MinHeightOverSpan) - MinHeightOverSpan) * TableScale;
            int lower = Math.Min((int)index, TableIntervals - 1);
            double relief = weight * (DownwashRelief[lower] +
                                      (index - lower) * (DownwashRelief[lower + 1] - DownwashRelief[lower]));
            // Recover the equivalent section slope from FAR's attached-flow slope. The bound covers
            // unusual effective aspect ratios or interference and keeps fixed-AoA induced drag from rising.
            double coupling = Math.Min(0.5, liftSlope / (Math.PI * aspectRatio));
            liftRatio = 1 / (1 - coupling * relief);
            downwashRatio = 1 - relief;
            return true;
        }

        private static double SmoothStep(double value)
        {
            double t = Math.Min(1, Math.Max(0, value));
            return t * t * (3 - 2 * t);
        }

        private static double[] MakeDownwashTable()
        {
            // One minus the untwisted elliptic-wing induced drag influence ratio at fixed lift,
            // Phillips and Hunsaker (2013), Eq. 10, doi:10.2514/1.C032152.
            var table = new double[TableIntervals + 1];
            for (int i = 0; i < table.Length; ++i)
            {
                double h = MinHeightOverSpan + i / TableScale;
                table[i] = Math.Exp(-4.74 * Math.Pow(h, 0.814)) + h * h * Math.Exp(-3.88 * Math.Pow(h, 0.758));
            }
            return table;
        }
    }
}
