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
                Patch(harmony, typeof(ModuleAeroSurface), "CtrlSurfaceEditorUpdate", nameof(FixAirbrakeEditor));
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

        private static float InputDirection(ModuleControlSurface surface) =>
            surface is ModuleAeroSurface ? 1 : Mathf.Sign(surface.ctrlSurfaceRange);

        private static float ScalePitch(float input, ModuleControlSurface surface) =>
            owners.TryGetValue(surface, out FARControlSurfacePAW owner)
                ? input * FARControlSurfacePAW.AxisFactor(owner.pitch, owner.authorityLimiter) * InputDirection(surface)
                : input;

        private static float ScaleYaw(float input, ModuleControlSurface surface) =>
            owners.TryGetValue(surface, out FARControlSurfacePAW owner)
                ? input * FARControlSurfacePAW.AxisFactor(owner.yaw, owner.authorityLimiter) * InputDirection(surface)
                : input;

        private static float ScaleRoll(float input, ModuleControlSurface surface) =>
            owners.TryGetValue(surface, out FARControlSurfacePAW owner)
                ? input * FARControlSurfacePAW.AxisFactor(owner.roll, owner.authorityLimiter) * InputDirection(surface)
                : input;

        private static float AirbrakeRoll(ModuleAeroSurface surface) =>
            owners.TryGetValue(surface, out FARControlSurfacePAW owner) && !surface.ignoreRoll
                ? surface.vessel.ctrlState.roll * FARControlSurfacePAW.AxisFactor(owner.roll, owner.authorityLimiter)
                : 0;

        private static float AirbrakeClamp(float input, ModuleAeroSurface surface)
        {
            // Nonnegative airbrake axis gains scale the stock control input.
            // The physical flap only opens in its authored direction.
            float extension = Mathf.Clamp01(input);
            return owners.TryGetValue(surface, out _)
                ? extension * (surface.brakeDeployInvert ? -1 : 1) * Mathf.Sign(surface.ctrlSurfaceRange)
                : extension;
        }

        private static float AirbrakeTarget(float input, float min, float max, ModuleAeroSurface surface) =>
            owners.TryGetValue(surface, out FARControlSurfacePAW owner)
                ? FARControlSurfacePAW.ClampAirbrakeTravel(input, owner.MaximumAuthority, surface.brakeDeployInvert)
                : Mathf.Clamp(input, min, max);

        private static float AirbrakeEditorAngle(float nativeAuthority, ModuleAeroSurface surface) =>
            owners.TryGetValue(surface, out _) ? surface.aeroDeployAngle : nativeAuthority;

        // KSP 1.12.5's editor mixer adds aeroAuthorityLimiter (a percentage)
        // to its target instead of aeroDeployAngle (degrees). Replace just
        // this read for registered airbrakes and retain the native actuator.
        private static IEnumerable<CodeInstruction> FixAirbrakeEditor(IEnumerable<CodeInstruction> instructions,
                                                                       MethodBase __originalMethod)
        {
            var result = new List<CodeInstruction>();
            FieldInfo authority = AccessTools.Field(typeof(ModuleAeroSurface), nameof(ModuleAeroSurface.aeroAuthorityLimiter));
            MethodInfo clamp = AccessTools.Method(typeof(Mathf), nameof(Mathf.Clamp),
                                                  new[] { typeof(float), typeof(float), typeof(float) });
            int angleCount = 0, clampCount = 0;
            foreach (CodeInstruction instruction in instructions)
            {
                if (instruction.opcode == OpCodes.Call && Equals(instruction.operand, clamp))
                {
                    ReplaceCallWithSurfaceArgument(result, instruction, nameof(AirbrakeTarget));
                    clampCount++;
                    continue;
                }

                result.Add(instruction);
                if (instruction.opcode == OpCodes.Ldfld && Equals(instruction.operand, authority))
                {
                    AppendSurfaceCall(result, nameof(AirbrakeEditorAngle));
                    angleCount++;
                }
            }
            if (angleCount != 1 || clampCount != 1)
                throw new InvalidOperationException("Unexpected airbrake editor mixer IL: " + __originalMethod);
            return result;
        }

        private static void AppendSurfaceCall(List<CodeInstruction> result, string helper)
        {
            result.Add(new CodeInstruction(OpCodes.Ldarg_0));
            result.Add(new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(StockSurfaceControlMixer), helper)));
        }

        private static void ReplaceCallWithSurfaceArgument(List<CodeInstruction> result, CodeInstruction instruction, string helper)
        {
            // Keep the original instruction's labels/exception boundaries at the
            // start of the replacement, so branches still reach the whole call.
            instruction.opcode = OpCodes.Ldarg_0;
            instruction.operand = null;
            result.Add(instruction);
            result.Add(new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(StockSurfaceControlMixer), helper)));
        }

        // KSP 1.12.5 reads pitch/yaw/roll directly from the vessel in both fixed and
        // rotating mixers. Insert the per-part gain after those reads, preserving the
        // original geometry/sign logic, saturation and actuator dynamics. ModuleAeroSurface
        // has a separate mixer whose middle (roll) component is normally zero and whose
        // normal control mix is one-sided. Registered airbrakes cannot travel
        // through their retracted position; their PAW gains are nonnegative.
        private static IEnumerable<CodeInstruction> ScaleInputs(IEnumerable<CodeInstruction> instructions, MethodBase __originalMethod)
        {
            var source = instructions.ToList();
            var result = new List<CodeInstruction>(source.Count + 12);
            bool airbrake = __originalMethod.DeclaringType == typeof(ModuleAeroSurface);
            FieldInfo pitchField = AccessTools.Field(typeof(FlightCtrlState), nameof(FlightCtrlState.pitch));
            FieldInfo yawField = AccessTools.Field(typeof(FlightCtrlState), nameof(FlightCtrlState.yaw));
            FieldInfo rollField = AccessTools.Field(typeof(FlightCtrlState), nameof(FlightCtrlState.roll));
            MethodInfo clamp01 = AccessTools.Method(typeof(Mathf), nameof(Mathf.Clamp01), new[] { typeof(float) });
            MethodInfo clamp = AccessTools.Method(typeof(Mathf), nameof(Mathf.Clamp),
                                                  new[] { typeof(float), typeof(float), typeof(float) });
            int pitchCount = 0, yawCount = 0, rollCount = 0, airbrakeRollCount = 0, airbrakeClampCount = 0;
            int airbrakeTargetCount = 0;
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
                    ReplaceCallWithSurfaceArgument(result, instruction, nameof(AirbrakeClamp));
                    airbrakeClampCount++;
                    continue;
                }

                if (airbrake && instruction.opcode == OpCodes.Call && Equals(instruction.operand, clamp))
                {
                    ReplaceCallWithSurfaceArgument(result, instruction, nameof(AirbrakeTarget));
                    airbrakeTargetCount++;
                    continue;
                }

                result.Add(instruction);
                if (helper != null)
                {
                    AppendSurfaceCall(result, helper);
                }
            }

            if (pitchCount != 1 || yawCount != 1 || (airbrake
                    ? rollCount != 0 || airbrakeRollCount != 1 || airbrakeClampCount != 1 || airbrakeTargetCount != 1
                    : rollCount != 1))
                throw new InvalidOperationException("Unexpected stock mixer IL: " + __originalMethod);
            return result;
        }

        private static bool IsZero(CodeInstruction instruction) =>
            instruction.opcode == OpCodes.Ldc_R4 && Equals(instruction.operand, 0f);
    }
}
