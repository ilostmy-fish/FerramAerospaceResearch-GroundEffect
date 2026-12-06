using System;
using System.Collections.Generic;
using ferram4;
using UnityEngine;

namespace FerramAerospaceResearch
{
    /// <summary>
    /// The same six native KSP control/deploy fields for FAR and stock-derived movable surfaces.
    /// FAR wings also retain their original editor-only mass settings.
    /// Degrees are persistent: reducing authority permanently clamps the individual axes.
    /// The aerodynamic backend remains the one supplied by the part's configuration.
    /// </summary>
    public sealed class FARControlSurfacePAW : PartModule
    {
        [KSPField(isPersistant = true, guiActiveEditor = true, guiActive = true, guiName = "Pitch", guiUnits = "°", guiFormat = "0.#"),
         UI_FloatRange(scene = UI_Scene.All, affectSymCounterparts = UI_Scene.All, minValue = -40, maxValue = 40, stepIncrement = 0.5f)]
        public float pitch;

        [KSPField(isPersistant = true, guiActiveEditor = true, guiActive = true, guiName = "Yaw", guiUnits = "°", guiFormat = "0.#"),
         UI_FloatRange(scene = UI_Scene.All, affectSymCounterparts = UI_Scene.All, minValue = -40, maxValue = 40, stepIncrement = 0.5f)]
        public float yaw;

        [KSPField(isPersistant = true, guiActiveEditor = true, guiActive = true, guiName = "Roll", guiUnits = "°", guiFormat = "0.#"),
         UI_FloatRange(scene = UI_Scene.All, affectSymCounterparts = UI_Scene.All, minValue = -40, maxValue = 40, stepIncrement = 0.5f)]
        public float roll;

        [KSPField(isPersistant = true, guiActiveEditor = true, guiActive = true, guiName = "Authority Limiter", guiUnits = "°", guiFormat = "0.#"),
         UI_FloatRange(scene = UI_Scene.All, affectSymCounterparts = UI_Scene.All, minValue = 0, maxValue = 40, stepIncrement = 0.5f)]
        public float authorityLimiter;

        [KSPField(isPersistant = true, guiActiveEditor = true, guiActive = true, guiName = "Deploy Angle", guiUnits = "°", guiFormat = "0.#"),
         UI_FloatRange(scene = UI_Scene.All, affectSymCounterparts = UI_Scene.All, minValue = -85, maxValue = 85, stepIncrement = 0.5f)]
        public float deployAngle;

        [KSPField(isPersistant = true, guiActiveEditor = true, guiActive = true, guiName = "Deploy"),
         UI_Toggle(scene = UI_Scene.All, affectSymCounterparts = UI_Scene.All, enabledText = "Extended", disabledText = "Retracted")]
        public bool deploy;

        // Only false on newly placed parts and older craft without this module.
        [KSPField(isPersistant = true)]
        public bool initialized;

        private List<FARControllableSurface> farSurfaces;
        private List<ModuleControlSurface> stockSurfaces;
        private float maximumAuthority = 40;
        private float maximumDeploy = 85;
        private bool oneWayDeployment;
        internal float MaximumAuthority => maximumAuthority;
        internal float MaximumDeployment => maximumDeploy;
        private bool applying;
        private bool ready;
        internal bool IsReady => ready;
        private bool appliedDeploy;
        private float appliedDeployAngle;

        private static readonly string[] fieldNames =
        {
            nameof(pitch), nameof(yaw), nameof(roll), nameof(authorityLimiter), nameof(deployAngle), nameof(deploy)
        };

        private static readonly string[] stockFields =
        {
            "ignorePitch", "ignoreYaw", "ignoreRoll", "authorityLimiter", "authorityLimiterUI",
            "aeroAuthorityLimiter", "aeroAuthorityLimiterUI", "deployAngle", "aeroDeployAngle",
            "deploy", "deployInvert", "partDeployInvert",
            "PitchCtrlState", "YawCtrlState", "RollCtrlState"
        };

        private static readonly string[] legacyFarFields =
        {
            "pitchaxis", "yawaxis", "rollaxis", "maxdeflect", "maxdeflectFlap", "isFlap", "isSpoiler",
            "flapDeflectionLevel", "pitchaxisDueToAoA", "brakeRudder", "isDynamicDeflection",
            "dynamicControlStartSpeed", "exponent", "minControl", "isShielded", "stall"
        };

        public override void OnStartFinished(StartState state)
        {
            base.OnStartFinished(state);
            if (!HighLogic.LoadedSceneIsEditor && !HighLogic.LoadedSceneIsFlight)
                return;

            farSurfaces = part.FindModulesImplementing<FARControllableSurface>();
            stockSurfaces = farSurfaces.Count == 0
                ? part.FindModulesImplementing<ModuleControlSurface>()
                : new List<ModuleControlSurface>();

            if (farSurfaces.Count == 0 && stockSurfaces.Count == 0)
            {
                foreach (string fieldName in fieldNames)
                    HideField(this, fieldName);
                DisableActions();
                return;
            }

            if (stockSurfaces.Count != 0)
            {
                // Do not expose non-functional controls if the stock mixer patch could not be installed.
                if (!StockSurfaceControlMixer.IsInstalled)
                {
                    foreach (string fieldName in fieldNames)
                        HideField(this, fieldName);
                    DisableActions();
                    return;
                }

                maximumAuthority = float.MaxValue;
                maximumDeploy = float.MaxValue;
                foreach (ModuleControlSurface surface in stockSurfaces)
                {
                    float travel = Math.Abs(surface.ctrlSurfaceRange);
                    if (surface is ModuleAeroSurface airbrake)
                    {
                        // Stock initializes the active scene's authority slider only:
                        // its uninitialized editor counterpart may still advertise 100.
                        // Use the part's nominal physical travel in BOTH scenes.
                        oneWayDeployment = true;
                        maximumAuthority = Math.Min(maximumAuthority, travel);
                        maximumDeploy = Math.Min(maximumDeploy,
                            AirbrakeDeploymentLimit(travel, airbrake.aeroDeployAngleLimits.y));
                        continue;
                    }

                    BaseField authority = surface.Fields["authorityLimiterUI"];
                    float nativeLimit = authority.uiControlEditor is UI_FloatRange range && range.maxValue > 0
                        ? range.maxValue : travel;
                    Vector2 limits = surface.deployAngleLimits;
                    float nativeDeploy = Math.Max(Math.Abs(limits.x), Math.Abs(limits.y));
                    maximumAuthority = Math.Min(maximumAuthority, Math.Min(nativeLimit, travel * 1.5f));
                    maximumDeploy = Math.Min(maximumDeploy,
                        nativeDeploy > 0 ? Math.Min(nativeDeploy, travel * 1.5f) : travel);
                }
            }

            if (!initialized)
            {
                if (farSurfaces.Count != 0)
                    MigrateFar(farSurfaces[0]);
                else
                    MigrateStock(stockSurfaces[0]);
                initialized = true;
            }

            foreach (FARControllableSurface surface in farSurfaces)
            {
                foreach (string fieldName in legacyFarFields)
                    HideField(surface, fieldName);
                TransferAction(surface, "ActivateSpoiler", nameof(ToggleDeploy));
                HideAction(surface, "IncreaseDeflect");
                HideAction(surface, "DecreaseDeflect");
                // Old flags are consumed once on migration. New deployment is a single signed angle.
                surface.isFlap = false;
                surface.isSpoiler = false;
                surface.flapDeflectionLevel = 0;
                surface.brake = false;
                surface.UnifiedDeployEnabled = true;
            }

            foreach (ModuleControlSurface surface in stockSurfaces)
            {
                foreach (string fieldName in stockFields)
                    HideField(surface, fieldName);
                TransferAction(surface, "ActionToggle", nameof(ToggleDeploy));
                TransferAction(surface, "ActionToggleBrakes", nameof(ToggleDeploy));
                TransferAction(surface, "ActionExtend", nameof(ExtendDeploy));
                TransferAction(surface, "ActionRetract", nameof(RetractDeploy));
                StockSurfaceControlMixer.Register(surface, this);
            }

            Actions[nameof(ToggleDeploy)].actionGroup |= KSPActionGroup.Brakes;
            if (HighLogic.LoadedSceneIsFlight && vessel != null && vessel.ActionGroups[KSPActionGroup.Brakes])
                deploy = true;

            SetRange(nameof(authorityLimiter), 0, maximumAuthority, maximumAuthority > 0);
            SetRange(nameof(deployAngle), oneWayDeployment ? 0 : -maximumDeploy, maximumDeploy, maximumDeploy > 0);
            foreach (string fieldName in fieldNames)
            {
                BaseField field = Fields[fieldName];
                Bind(field.uiControlEditor);
                Bind(field.uiControlFlight);
            }

            ready = true;
            ApplySettings(true);
        }

        private void MigrateFar(FARControllableSurface surface)
        {
            authorityLimiter = Math.Abs(surface.maxdeflect);
            pitch = surface.maxdeflect * surface.pitchaxis / 100;
            yaw = surface.maxdeflect * surface.yawaxis / 100;
            roll = surface.maxdeflect * surface.rollaxis / 100;
            deployAngle = 0;
            deploy = false;
            if (surface.isFlap)
            {
                deployAngle = surface.maxdeflectFlap;
                deploy = surface.flapDeflectionLevel > 0;
                if (deploy)
                    deployAngle *= surface.flapDeflectionLevel / 3f;
            }
            else if (surface.isSpoiler)
            {
                // FAR's mirrored spoiler convention is opposite to its flap convention.
                bool mirrored = part.symMethod == SymmetryMethod.Mirror || part.symmetryCounterparts.Count < 1;
                deployAngle = surface.maxdeflectFlap * (mirrored ? -1 : 1);
                deploy = surface.brake;
            }
        }

        private void MigrateStock(ModuleControlSurface surface)
        {
            float nativeAuthority = surface is ModuleAeroSurface aero ? aero.aeroAuthorityLimiter : surface.authorityLimiter;
            float signedAuthority = surface.ctrlSurfaceRange * nativeAuthority / 100;
            authorityLimiter = Math.Abs(signedAuthority);
            pitch = surface.ignorePitch ? 0 : signedAuthority;
            yaw = surface.ignoreYaw ? 0 : signedAuthority;
            roll = surface.ignoreRoll ? 0 : signedAuthority;
            deploy = surface.deploy;
            // New surfaces start inert on Brakes. Preserve an explicitly extended legacy surface.
            deployAngle = !deploy ? 0 : surface is ModuleAeroSurface airbrake
                ? airbrake.aeroDeployAngle : surface.deployAngle * (surface.deployInvert ? -1 : 1);
        }

        private void Bind(UI_Control control)
        {
            if (control == null)
                return;
            control.onFieldChanged = OnFieldChanged;
            control.onSymmetryFieldChanged = OnFieldChanged;
        }

        private void OnFieldChanged(BaseField field, object oldValue) => ApplySettings(false);

        // A native float-range slider maps the field to [0,1] by dividing by its range.
        // At zero authority keep a harmless nonzero span and disable the control.
        private void SetRange(string name, float min, float max, bool enabled)
        {
            BaseField field = Fields[name];
            SetRange(field.uiControlEditor, min, max, enabled);
            SetRange(field.uiControlFlight, min, max, enabled);
        }

        private static void SetRange(UI_Control control, float min, float max, bool enabled)
        {
            if (!(control is UI_FloatRange range))
                return;
            range.minValue = min;
            range.maxValue = min == max ? 0.5f : max;
            range.stepIncrement = 0.5f;
            range.controlEnabled = enabled;
        }

        internal static float ClampAxis(float angle, float authority, bool oneWay = false) =>
            Math.Max(oneWay ? 0 : -authority, Math.Min(authority, angle));

        // A missing/zero stock deploy bound means the part's nominal travel.
        // A positive authored bound may restrict that travel further, never extend it.
        internal static float AirbrakeDeploymentLimit(float travel, float configuredUpper) =>
            configuredUpper > 0 && !float.IsInfinity(configuredUpper) ? Math.Min(travel, configuredUpper) : travel;

        internal static float ClampDeployment(float angle, float maximum, bool oneWay) =>
            ClampAxis(angle, maximum, oneWay);

        // Local rotation direction is part-authored, not a user-selectable negative deployment.
        internal static float ClampAirbrakeTravel(float angle, float travel, bool inverted) =>
            inverted ? Math.Max(-travel, Math.Min(0, angle)) : Math.Max(0, Math.Min(travel, angle));

        internal static float ToPercent(float angle, float authority) =>
            authority > 0 ? 100 * ClampAxis(angle, authority) / authority : 0;

        internal static float AxisFactor(float angle, float authority) =>
            authority > 0 ? ClampAxis(angle, authority) / authority : 0;

        private void ApplySettings(bool force)
        {
            if (!ready || applying)
                return;
            applying = true;
            try
            {
                authorityLimiter = Math.Max(0, Math.Min(maximumAuthority, authorityLimiter));
                // Airbrakes have only one usable direction; saved negative
                // axis settings from earlier PAW versions become zero.
                pitch = ClampAxis(pitch, authorityLimiter, oneWayDeployment);
                yaw = ClampAxis(yaw, authorityLimiter, oneWayDeployment);
                roll = ClampAxis(roll, authorityLimiter, oneWayDeployment);
                deployAngle = ClampDeployment(deployAngle, maximumDeploy, oneWayDeployment);

                float minimumAxis = oneWayDeployment ? 0 : -authorityLimiter;
                SetRange(nameof(pitch), minimumAxis, authorityLimiter, authorityLimiter > 0);
                SetRange(nameof(yaw), minimumAxis, authorityLimiter, authorityLimiter > 0);
                SetRange(nameof(roll), minimumAxis, authorityLimiter, authorityLimiter > 0);

                bool deploymentChanged = force || appliedDeploy != deploy || appliedDeployAngle != deployAngle;
                foreach (FARControllableSurface surface in farSurfaces)
                {
                    surface.maxdeflect = authorityLimiter;
                    surface.pitchaxis = ToPercent(pitch, authorityLimiter);
                    surface.yawaxis = ToPercent(yaw, authorityLimiter);
                    surface.rollaxis = ToPercent(roll, authorityLimiter);
                    surface.UnifiedDeployAngle = deployAngle;
                    surface.UnifiedDeployed = deploy;
                    if (deploymentChanged)
                        surface.RefreshUnifiedEditorDeployment();
                }

                foreach (ModuleControlSurface surface in stockSurfaces)
                {
                    float travel = Math.Abs(surface.ctrlSurfaceRange);
                    float percent = travel > 0 ? 100 * authorityLimiter / travel : 0;
                    // The stock mixer uses ctrlSurfaceRange with its original sign.
                    surface.authorityLimiter = percent;
                    surface.authorityLimiterUI = authorityLimiter;
                    surface.ignorePitch = pitch == 0;
                    surface.ignoreYaw = yaw == 0;
                    surface.ignoreRoll = roll == 0;
                    surface.deploy = deploy;
                    surface.deployAngle = deployAngle;
                    surface.deployInvert = false;
                    if (surface is ModuleAeroSurface aero)
                    {
                        aero.aeroAuthorityLimiter = percent;
                        aero.aeroAuthorityLimiterUI = authorityLimiter;
                        aero.aeroDeployAngle = deployAngle;
                        surface.deployInvert = aero.brakeDeployInvert;
                    }
                }
                appliedDeploy = deploy;
                appliedDeployAngle = deployAngle;
            }
            finally
            {
                applying = false;
            }
        }

        internal void SetDeployment(bool extended)
        {
            deploy = extended;
            ApplySettings(false);
        }

        [KSPAction("Toggle Deploy", KSPActionGroup.Brakes)]
        public void ToggleDeploy(KSPActionParam param)
        {
            if (param.group == KSPActionGroup.Brakes)
                SetDeployment(param.type == KSPActionType.Toggle
                    ? (HighLogic.LoadedSceneIsFlight && vessel != null ? vessel.ActionGroups[KSPActionGroup.Brakes] : !deploy)
                    : param.type == KSPActionType.Activate);
            else
                SetDeployment(!deploy);
        }

        [KSPAction("Extend")]
        public void ExtendDeploy(KSPActionParam param) => SetDeployment(true);

        [KSPAction("Retract")]
        public void RetractDeploy(KSPActionParam param) => SetDeployment(false);

        private static void HideField(PartModule module, string name)
        {
            // Some stock modules lack fields found on other surface variants.
            foreach (BaseField field in module.Fields)
            {
                if (field.name != name)
                    continue;
                field.guiActiveEditor = false;
                field.guiActive = false;
                field.guiActiveUnfocused = false;
                return;
            }
        }

        private void TransferAction(PartModule source, string oldName, string newName)
        {
            foreach (BaseAction action in source.Actions)
            {
                if (action.name != oldName)
                    continue;
                Actions[newName].actionGroup |= action.actionGroup;
                DeactivateAction(action);
                return;
            }
        }

        private static void HideAction(PartModule module, string name)
        {
            foreach (BaseAction action in module.Actions)
            {
                if (action.name != name)
                    continue;
                DeactivateAction(action);
                return;
            }
        }

        private static void DeactivateAction(BaseAction action)
        {
            action.actionGroup = KSPActionGroup.None;
            action.active = false;
            action.activeEditor = false;
        }

        private void DisableActions()
        {
            HideAction(this, nameof(ToggleDeploy));
            HideAction(this, nameof(ExtendDeploy));
            HideAction(this, nameof(RetractDeploy));
        }

        private void OnDestroy()
        {
            if (stockSurfaces == null)
                return;
            foreach (ModuleControlSurface surface in stockSurfaces)
                StockSurfaceControlMixer.Unregister(surface);
        }
    }
}
