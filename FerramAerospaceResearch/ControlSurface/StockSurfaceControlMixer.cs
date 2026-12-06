using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using UnityEngine;

namespace FerramAerospaceResearch
{
    /// <summary>
    /// Extend stock-only surfaces without replacing their lift model, actuation speed,
    /// drag cube behavior, robotics support, or configured transforms. The native mixers
    /// read scaled input for this surface only; the vessel's shared FlightCtrlState is never modified.
    /// </summary>
    [KSPAddon(KSPAddon.Startup.MainMenu, true)]
    public sealed class StockSurfaceControlMixer : MonoBehaviour
    {
        private const string HarmonyId = "FerramAerospaceResearch.GroundEffect.ControlSurfacePAW";
        private static readonly ConditionalWeakTable<ModuleControlSurface, FARControlSurfacePAW> owners =
            new ConditionalWeakTable<ModuleControlSurface, FARControlSurfacePAW>();

        internal static bool IsInstalled { get; private set; }

        private void Awake()
        {
            var harmony = new Harmony(HarmonyId);
            try
            {
                Patch(harmony, typeof(ModuleControlSurface), "FixedCtrlSurfaceUpdate", nameof(ScaleInputs));
                Patch(harmony, typeof(ModuleControlSurface), "RotatingCtrlSurfaceUpdate", nameof(ScaleInputs));
                Patch(harmony, typeof(ModuleAeroSurface), "CtrlSurfaceUpdate", nameof(ScaleInputs));
                IsInstalled = true;
                FARLogger.Info("Unified PAW: stock control surface mixers installed");
            }
            catch (Exception e)
            {
                harmony.UnpatchAll(HarmonyId);
                FARLogger.Exception(e, "installing unified stock control surface mixers; stock PAWs retained");
            }
            Destroy(this);
        }

        private static void Patch(Harmony harmony, Type type, string method, string transpiler)
        {
            MethodInfo target = AccessTools.DeclaredMethod(type, method, new[] { typeof(Vector3) });
            if (target == null)
                throw new MissingMethodException(type.FullName, method);
            harmony.Patch(target, transpiler: new HarmonyMethod(typeof(StockSurfaceControlMixer), transpiler));
        }

        internal static void Register(ModuleControlSurface surface, FARControlSurfacePAW owner)
        {
            owners.Remove(surface);
            owners.Add(surface, owner);
        }

        internal static void Unregister(ModuleControlSurface surface) => owners.Remove(surface);

        private static float ScalePitch(float input, ModuleControlSurface surface) =>
            owners.TryGetValue(surface, out FARControlSurfacePAW owner)
                ? input * FARControlSurfacePAW.AxisFactor(owner.pitch, owner.authorityLimiter) * Mathf.Sign(surface.ctrlSurfaceRange)
                : input;

        private static float ScaleYaw(float input, ModuleControlSurface surface) =>
            owners.TryGetValue(surface, out FARControlSurfacePAW owner)
                ? input * FARControlSurfacePAW.AxisFactor(owner.yaw, owner.authorityLimiter) * Mathf.Sign(surface.ctrlSurfaceRange)
                : input;

        private static float ScaleRoll(float input, ModuleControlSurface surface) =>
            owners.TryGetValue(surface, out FARControlSurfacePAW owner)
                ? input * FARControlSurfacePAW.AxisFactor(owner.roll, owner.authorityLimiter) * Mathf.Sign(surface.ctrlSurfaceRange)
                : input;

        private static float AirbrakeRoll(ModuleAeroSurface surface) =>
            owners.TryGetValue(surface, out FARControlSurfacePAW owner) && !surface.ignoreRoll
                ? surface.vessel.ctrlState.roll * FARControlSurfacePAW.AxisFactor(owner.roll, owner.authorityLimiter) *
                  Mathf.Sign(surface.ctrlSurfaceRange)
                : 0;

        private static float AirbrakeClamp(float input, ModuleAeroSurface surface) =>
            owners.TryGetValue(surface, out _) ? Mathf.Clamp(input, -1, 1) : Mathf.Clamp01(input);

        // KSP 1.12.5 reads pitch/yaw/roll directly from the vessel in both fixed and
        // rotating mixers. Insert the per-part gain after those reads, preserving the
        // original geometry/sign logic, saturation and actuator dynamics. ModuleAeroSurface
        // has a separate mixer whose middle (roll) component is normally zero and whose
        // normal control mix is one-sided. Only registered surfaces opt into signed mixing.
        private static IEnumerable<CodeInstruction> ScaleInputs(IEnumerable<CodeInstruction> instructions, MethodBase __originalMethod)
        {
            var source = instructions.ToList();
            var result = new List<CodeInstruction>(source.Count + 12);
            bool airbrake = __originalMethod.DeclaringType == typeof(ModuleAeroSurface);
            FieldInfo pitchField = AccessTools.Field(typeof(FlightCtrlState), nameof(FlightCtrlState.pitch));
            FieldInfo yawField = AccessTools.Field(typeof(FlightCtrlState), nameof(FlightCtrlState.yaw));
            FieldInfo rollField = AccessTools.Field(typeof(FlightCtrlState), nameof(FlightCtrlState.roll));
            MethodInfo clamp01 = AccessTools.Method(typeof(Mathf), nameof(Mathf.Clamp01), new[] { typeof(float) });
            int pitchCount = 0, yawCount = 0, rollCount = 0, airbrakeRollCount = 0, airbrakeClampCount = 0;
            for (int i = 0; i < source.Count; i++)
            {
                CodeInstruction instruction = source[i];
                string helper = null;
                if (instruction.opcode == OpCodes.Ldfld && Equals(instruction.operand, pitchField))
                {
                    helper = nameof(ScalePitch);
                    pitchCount++;
                }
                else if (instruction.opcode == OpCodes.Ldfld && Equals(instruction.operand, yawField))
                {
                    helper = nameof(ScaleYaw);
                    yawCount++;
                }
                else if (instruction.opcode == OpCodes.Ldfld && Equals(instruction.operand, rollField))
                {
                    helper = nameof(ScaleRoll);
                    rollCount++;
                }

                // The stock airbrake constructs Vector3(pitch, 0, yaw). Its pitch-ignore
                // branch pushes the first zero; both paths merge at the second zero.
                if (airbrake && pitchCount == 1 && yawCount == 0 && i > 0 &&
                    IsZero(source[i - 1]) && IsZero(instruction))
                {
                    instruction.opcode = OpCodes.Ldarg_0;
                    instruction.operand = null;
                    result.Add(instruction);
                    result.Add(new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(StockSurfaceControlMixer), nameof(AirbrakeRoll))));
                    airbrakeRollCount++;
                    continue;
                }

                if (airbrake && instruction.opcode == OpCodes.Call && Equals(instruction.operand, clamp01))
                {
                    instruction.opcode = OpCodes.Ldarg_0;
                    instruction.operand = null;
                    result.Add(instruction);
                    result.Add(new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(StockSurfaceControlMixer), nameof(AirbrakeClamp))));
                    airbrakeClampCount++;
                    continue;
                }

                result.Add(instruction);
                if (helper != null)
                {
                    result.Add(new CodeInstruction(OpCodes.Ldarg_0));
                    result.Add(new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(StockSurfaceControlMixer), helper)));
                }
            }

            if (pitchCount != 1 || yawCount != 1 || (airbrake
                    ? rollCount != 0 || airbrakeRollCount != 1 || airbrakeClampCount != 1
                    : rollCount != 1))
                throw new InvalidOperationException("Unexpected stock mixer IL: " + __originalMethod);
            return result;
        }

        private static bool IsZero(CodeInstruction instruction) =>
            instruction.opcode == OpCodes.Ldc_R4 && Equals(instruction.operand, 0f);
    }
}
