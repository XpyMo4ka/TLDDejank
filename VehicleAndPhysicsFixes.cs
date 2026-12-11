using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;

namespace TLDDejank
{
    /// <summary>
    /// Block C1–C6 — Vehicle physics, fluid mixture math, NRE guards, and engine/cooling fixes.
    /// Zero overlap with TLD-RevaMP patches.
    /// </summary>
    public static class VehicleAndPhysicsFixes
    {
        // C1: carscript.Throttle() — calls SetWheel(item) once per driven wheel,
        // even though SetWheel(WheelCollider W) ignores W and loops over all 5 wheel lists twice!
        // On 4WD, this ran 40 foreach loops and 4x redundant PhysX writes every frame.
        [HarmonyPatch(typeof(carscript), nameof(carscript.Throttle))]
        public static class CarThrottleRedundantLoopPatch
        {
            public static bool Prefix(carscript __instance)
            {
                if (!DejankConfig.FixCarThrottleRedundantLoops.Value)
                    return true;

                if (__instance.WHDriven != null && __instance.WHDriven.Count > 0)
                {
                    ApplyWheelsOnce(__instance);
                }
                return false;
            }

            private static void ApplyWheelsOnce(carscript c)
            {
                float minTorque = mainscript.minWheelMotorTorque;
                bool resetMotor = c.bikepedal == null || c.bikepedal.disabled;

                var whDriven = c.WHDriven;
                var whSteer = c.WHSteer;
                var whInvSteer = c.WHInvSteer;
                var whBrakeOnly = c.WHBrakeOnly;
                var whHandBrake = c.WHHandBrake;

                for (int i = 0; i < whDriven.Count; i++)
                {
                    var w = whDriven[i];
                    if (resetMotor) w.motorTorque = minTorque;
                    w.brakeTorque = 0f;
                }
                for (int i = 0; i < whSteer.Count; i++) whSteer[i].brakeTorque = 0f;
                for (int i = 0; i < whInvSteer.Count; i++) whInvSteer[i].brakeTorque = 0f;
                for (int i = 0; i < whBrakeOnly.Count; i++) whBrakeOnly[i].brakeTorque = 0f;
                for (int i = 0; i < whHandBrake.Count; i++) whHandBrake[i].brakeTorque = 0f;

                int drivenCount = c.DrivenWheelsNum();
                float invDriven = drivenCount > 0 ? 1f / drivenCount : 1f;

                for (int i = 0; i < whDriven.Count; i++)
                {
                    var w = whDriven[i];
                    float brakeTorque = 0f;
                    if (c.Engine != null && c.selectedgr != 0f)
                    {
                        float ftorque = c.Engine.actualOutput * c.selectedgr * c.differentialRatio * invDriven;
                        if (Mathf.Abs(ftorque) > minTorque)
                            w.motorTorque = ftorque;
                        brakeTorque = Mathf.Abs(c.Engine.brakeOutput * c.selectedgr * c.differentialRatio) * invDriven;
                    }
                    w.brakeTorque = brakeTorque;
                    c.lastNM = w.motorTorque;
                    c.lastBrakeNM = w.brakeTorque;
                    if (Mathf.Abs(w.motorTorque) < minTorque)
                        w.motorTorque = minTorque;
                }

                for (int i = 0; i < whSteer.Count; i++)
                {
                    if (Mathf.Abs(whSteer[i].motorTorque) < minTorque)
                        whSteer[i].motorTorque = minTorque;
                }
                for (int i = 0; i < whInvSteer.Count; i++)
                {
                    if (Mathf.Abs(whInvSteer[i].motorTorque) < minTorque)
                        whInvSteer[i].motorTorque = minTorque;
                }
                float brakeAdd = c.brakePower * c.brake;
                for (int i = 0; i < whBrakeOnly.Count; i++)
                {
                    var w = whBrakeOnly[i];
                    w.brakeTorque += brakeAdd;
                    if (Mathf.Abs(w.motorTorque) < minTorque)
                        w.motorTorque = minTorque;
                }
                float handbrakeAdd = c.maxHandBrake * c.handbrake;
                for (int i = 0; i < whHandBrake.Count; i++)
                {
                    var w = whHandBrake[i];
                    w.brakeTorque += handbrakeAdd;
                    if (Mathf.Abs(w.motorTorque) < minTorque)
                        w.motorTorque = minTorque;
                }
            }
        }

        // C2a: mainscript.fluidcontainer.GetPercent — guard 0/0 = NaN
        [HarmonyPatch(typeof(mainscript.fluidcontainer), nameof(mainscript.fluidcontainer.GetPercent))]
        public static class FluidGetPercentNanGuardPatch
        {
            public static bool Prefix(mainscript.fluidcontainer __instance, mainscript.fluidenum type, ref float __result)
            {
                if (!DejankConfig.FixFluidMixtureMath.Value)
                    return true;

                float total = __instance.GetAmount();
                if (total <= DejankMath.FluidEpsilon || float.IsNaN(total))
                {
                    __result = 0f;
                    return false;
                }

                var list = __instance.fluids;
                for (int i = 0; i < list.Count; i++)
                {
                    if (list[i].type == type)
                    {
                        __result = DejankMath.SafeFluidPercent(list[i].amount, total);
                        return false;
                    }
                }
                __result = 0f;
                return false;
            }
        }

        // C2b: mainscript.fluidcontainer.ChangeWithoutMix(float) — snapshot total before mutating
        [HarmonyPatch(typeof(mainscript.fluidcontainer), nameof(mainscript.fluidcontainer.ChangeWithoutMix), new[] { typeof(float) })]
        public static class FluidChangeWithoutMixPatch
        {
            public static bool Prefix(mainscript.fluidcontainer __instance, float amount)
            {
                if (!DejankConfig.FixFluidMixtureMath.Value)
                    return true;

                ApplyChange(__instance, amount, useSleep: true);
                return false;
            }

            internal static void ApplyChange(mainscript.fluidcontainer fc, float amount, bool useSleep)
            {
                fc.ChangeSync(amount);
                var list = fc.fluids;
                int count = list.Count;
                if (count == 0)
                    return;

                float total = fc.GetAmount();
                if (total <= DejankMath.FluidEpsilon || float.IsNaN(total))
                    return;

                float scaled = useSleep ? amount * mainscript.s.sleepModifier : amount;
                float invTotal = 1f / total;
                for (int i = 0; i < count; i++)
                {
                    var fl = list[i];
                    float a = fl.amount;
                    if (float.IsNaN(a) || a <= 0f)
                    {
                        fl.amount = 0f;
                        continue;
                    }
                    float next = a + scaled * (a * invTotal);
                    fl.amount = next < 0f ? 0f : next;
                }
            }
        }

        // C2c: mainscript.fluidcontainer.ChangeWithoutMix(float, bool)
        [HarmonyPatch(typeof(mainscript.fluidcontainer), nameof(mainscript.fluidcontainer.ChangeWithoutMix), new[] { typeof(float), typeof(bool) })]
        public static class FluidChangeWithoutMixBoolPatch
        {
            public static bool Prefix(mainscript.fluidcontainer __instance, float amount, bool useSleep)
            {
                if (!DejankConfig.FixFluidMixtureMath.Value)
                    return true;

                FluidChangeWithoutMixPatch.ApplyChange(__instance, amount, useSleep);
                return false;
            }
        }

        // C2d: mainscript.fluidcontainer.pour(5 args) — snapshot C2 total before mutating C2 mid-loop
        [HarmonyPatch(typeof(mainscript.fluidcontainer), nameof(mainscript.fluidcontainer.pour),
            new[] { typeof(mainscript.fluidcontainer), typeof(float), typeof(bool), typeof(bool), typeof(List<mainscript.fluidenum>) })]
        public static class FluidPourConservationPatch
        {
            public static bool Prefix(mainscript.fluidcontainer __instance, mainscript.fluidcontainer C2,
                float value, bool directPour, bool filter, List<mainscript.fluidenum> toFilter)
            {
                if (!DejankConfig.FixFluidMixtureMath.Value)
                    return true;

                if (C2 == null || C2.fluids.Count == 0)
                    return false;

                float total = C2.GetAmount();
                if (total <= DejankMath.FluidEpsilon || float.IsNaN(total))
                    return false;

                value *= mainscript.s.sleepModifier;
                float invTotal = 1f / total;
                int count = C2.fluids.Count;

                for (int i = 0; i < count; i++)
                {
                    var fl = C2.fluids[i];
                    float pct = fl.amount > 0f && !float.IsNaN(fl.amount) ? fl.amount * invTotal : 0f;
                    __instance.f = pct;
                    if (pct <= 0f)
                        continue;

                    if (directPour)
                    {
                        C2.ChangeOne(0f - __instance.ChangeOne(value * pct, fl.type), fl.type);
                    }
                    else
                    {
                        __instance.ChangeOne(value * pct, fl.type);
                    }

                    if (filter && toFilter != null && toFilter.Contains(fl.type))
                    {
                        __instance.ChangeOne((0f - value) * pct, fl.type);
                    }
                }
                return false;
            }
        }

        // C3: carscript.Balance() — framerate-independent torque scaling + integral windup clamp/reset
        [HarmonyPatch(typeof(carscript), nameof(carscript.Balance))]
        public static class BikeBalancePidPatch
        {
            public static bool Prefix(carscript __instance)
            {
                if (!DejankConfig.FixBikeBalancePid.Value)
                    return true;

                if (Time.deltaTime <= 0f || __instance.RB == null)
                    return false;

                __instance.balanceOutput = 0f;
                __instance.balanceTargetSetAngle = __instance.balanceSetAngle +
                    Mathf.Lerp(__instance.balanceSteerAngleMin, __instance.balanceSteerAngleMax,
                        Mathf.InverseLerp(__instance.balanceSteerAngleSpeedMin, __instance.balanceSteerAngleSpeedMax, __instance.speed)) *
                    __instance.isteer;
                __instance.balanceActualSetAngle = Mathf.Lerp(__instance.balanceActualSetAngle,
                    __instance.balanceTargetSetAngle, Time.deltaTime * __instance.balanceSteerAngleLerp);
                __instance.balanceCurrentAngle = Vector3.SignedAngle(__instance.transform.up, Vector3.up, __instance.transform.forward);

                if (__instance.balanceLean)
                {
                    __instance.balanceLeanCurrentAngle = Mathf.Lerp(
                        __instance.balanceLeanCurrentAngle,
                        Mathf.Lerp(__instance.balanceLeanMinAngle, __instance.balanceLeanMaxAngle,
                            Mathf.InverseLerp(__instance.balanceLeanMinSpeed, __instance.balanceLeanMaxSpeed, __instance.speed)) *
                        Mathf.Sign(__instance.isteer) * __instance.balanceLeanCurve.Evaluate(Mathf.Abs(__instance.isteer)),
                        __instance.balanceLeanAngleLerp * Time.deltaTime);
                    __instance.balanceCurrentAngle += __instance.balanceLeanCurrentAngle;
                }

                bool withinLimit = (__instance.balanceCurrentAngle > __instance.balanceMinAngle &&
                                    __instance.balanceCurrentAngle < __instance.balanceMaxAngle) || !__instance.balanceUseAngleLimit;

                if (withinLimit)
                {
                    __instance.balanceE = __instance.balanceActualSetAngle - __instance.balanceCurrentAngle;
                    __instance.BalanceIntegral = DejankMath.ClampIntegral(__instance.BalanceIntegral + __instance.balanceE * Time.deltaTime);
                    float deriv = (__instance.balanceE - __instance.BalanceLastE) / Time.deltaTime;
                    __instance.BalanceLastE = __instance.balanceE;
                    __instance.balanceOutput = __instance.balanceE * __instance.balanceP +
                                               __instance.BalanceIntegral * __instance.balanceI +
                                               deriv * __instance.balanceD;
                }
                else
                {
                    // Bleed off integral when tipped past limit so remounting doesn't launch the bike
                    __instance.BalanceIntegral = 0f;
                    __instance.BalanceLastE = 0f;
                }

                float torqueScale = DejankMath.ComputeUpdateTorqueScale(Time.deltaTime, Time.fixedDeltaTime);
                __instance.balanceForce.x = 0f;
                __instance.balanceForce.y = 0f;
                __instance.balanceForce.z = Mathf.Clamp(__instance.balanceOutput, -__instance.balanceMaxForce, __instance.balanceMaxForce) * torqueScale;
                __instance.RB.AddRelativeTorque(-__instance.balanceForce);
                return false;
            }
        }

        // C4: carscript.DamageStuff(float) — `if (blood.ON)` dereferenced 9 lines before `blood != null` check
        [HarmonyPatch(typeof(carscript), nameof(carscript.DamageStuff))]
        public static class CarDamageBloodNrePatch
        {
            private static readonly FieldInfo BloodField = AccessTools.Field(typeof(carscript), nameof(carscript.blood));
            private static readonly FieldInfo BloodOnField = AccessTools.Field(typeof(washtriggerscript), nameof(washtriggerscript.ON));
            private static readonly MethodInfo SafeIsBloodOnMethod = AccessTools.Method(typeof(CarDamageBloodNrePatch), nameof(SafeIsBloodOn));

            public static bool SafeIsBloodOn(washtriggerscript blood)
            {
                return blood != null && blood.ON;
            }

            public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
            {
                if (!DejankConfig.FixCarDamageBloodNre.Value)
                    return instructions;

                var list = new List<CodeInstruction>(instructions);
                for (int i = 0; i < list.Count - 1; i++)
                {
                    // Match: ldfld carscript::blood  followed by  ldfld carbloodscript::ON
                    if (list[i].LoadsField(BloodField) && list[i + 1].LoadsField(BloodOnField))
                    {
                        list[i + 1] = new CodeInstruction(OpCodes.Call, SafeIsBloodOnMethod);
                    }
                }
                return list;
            }
        }

        // C5: carscript.AutoShift() — `Vector3.Dot(RB.velocity, transform.forward * RB.velocity.magnitude)`
        // computes signed speed SQUARED instead of signed forward speed.
        [HarmonyPatch(typeof(carscript), nameof(carscript.AutoShift))]
        public static class CarAutoShiftSpeedSquaredPatch
        {
            private static readonly MethodInfo Vec3MulFloat = AccessTools.Method(typeof(Vector3), "op_Multiply", new[] { typeof(Vector3), typeof(float) });
            private static readonly MethodInfo Vec3GetMag = AccessTools.PropertyGetter(typeof(Vector3), nameof(Vector3.magnitude));
            private static readonly MethodInfo RbGetVel = AccessTools.PropertyGetter(typeof(Rigidbody), nameof(Rigidbody.velocity));
            private static readonly FieldInfo RbField = AccessTools.Field(typeof(carscript), nameof(carscript.RB));
            private static readonly MethodInfo Vec3Dot = AccessTools.Method(typeof(Vector3), nameof(Vector3.Dot), new[] { typeof(Vector3), typeof(Vector3) });

            public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
            {
                if (!DejankConfig.FixCarAutoShiftSpeedSquared.Value)
                    return instructions;

                var list = new List<CodeInstruction>(instructions);
                // Look for pattern:
                //   ldarg.0; ldfld RB; callvirt get_velocity; stloc/ldloca -> get_magnitude; call Vector3.op_Multiply; call Vector3.Dot
                // Simpler and exact: find `call Vector3.op_Multiply` immediately followed by `call Vector3.Dot`
                for (int i = 4; i < list.Count - 1; i++)
                {
                    if (list[i].Calls(Vec3MulFloat) && list[i + 1].Calls(Vec3Dot))
                    {
                        // Walk backwards to find `ldarg.0` loading `RB` for `RB.velocity.magnitude`
                        int start = -1;
                        for (int k = i - 1; k >= Math.Max(0, i - 8); k--)
                        {
                            if (list[k].opcode == OpCodes.Ldarg_0 && k + 1 < i && list[k + 1].LoadsField(RbField))
                            {
                                // Verify get_velocity and get_magnitude appear between k and i
                                bool hasVel = false, hasMag = false;
                                for (int m = k + 1; m < i; m++)
                                {
                                    if (list[m].Calls(RbGetVel)) hasVel = true;
                                    if (list[m].Calls(Vec3GetMag)) hasMag = true;
                                }
                                if (hasVel && hasMag)
                                {
                                    start = k;
                                    break;
                                }
                            }
                        }

                        if (start >= 0)
                        {
                            // NOP out `RB.velocity.magnitude` and `op_Multiply`, leaving `transform.forward` on stack for `Vector3.Dot`
                            for (int m = start; m <= i; m++)
                            {
                                list[m].opcode = OpCodes.Nop;
                                list[m].operand = null;
                            }
                            break;
                        }
                    }
                }
                return list;
            }
        }

        // C6a: enginescript.Upd(carscript, bool) — pulley rotation missing Time.deltaTime + late `T != null` check
        [HarmonyPatch(typeof(enginescript), nameof(enginescript.Upd), new[] { typeof(carscript), typeof(bool) })]
        public static class EngineUpdFixPatch
        {
            private static readonly MethodInfo Rotate4 = AccessTools.Method(typeof(Transform), nameof(Transform.Rotate),
                new[] { typeof(float), typeof(float), typeof(float), typeof(Space) });
            private static readonly MethodInfo Rotate3 = AccessTools.Method(typeof(Transform), nameof(Transform.Rotate),
                new[] { typeof(float), typeof(float), typeof(float) });
            private static readonly MethodInfo ScaledRotate4Method = AccessTools.Method(typeof(EngineUpdFixPatch), nameof(RotateDeltaScaled4));
            private static readonly MethodInfo ScaledRotate3Method = AccessTools.Method(typeof(EngineUpdFixPatch), nameof(RotateDeltaScaled3));

            public static void RotateDeltaScaled4(Transform t, float x, float y, float z, Space relativeTo)
            {
                if (t != null)
                    t.Rotate(x, y, z * (Time.deltaTime * 60f), relativeTo);
            }

            public static void RotateDeltaScaled3(Transform t, float x, float y, float z)
            {
                if (t != null)
                    t.Rotate(x, y, z * (Time.deltaTime * 60f));
            }

            public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
            {
                if (!DejankConfig.FixEngineAndRadiatorFan.Value)
                    return instructions;

                var list = new List<CodeInstruction>(instructions);
                for (int i = 0; i < list.Count; i++)
                {
                    if (Rotate4 != null && list[i].Calls(Rotate4))
                    {
                        list[i] = new CodeInstruction(OpCodes.Call, ScaledRotate4Method);
                    }
                    else if (Rotate3 != null && list[i].Calls(Rotate3))
                    {
                        list[i] = new CodeInstruction(OpCodes.Call, ScaledRotate3Method);
                    }
                }
                return list;
            }

            // Guard the late `T != null` dereference when `!twostroke && T == null`
            public static Exception Finalizer(Exception __exception, enginescript __instance)
            {
                if (DejankConfig.FixEngineAndRadiatorFan.Value && __exception is NullReferenceException &&
                    __instance != null && !__instance.twostroke && __instance.T == null)
                {
                    __instance.OilWeak = 1f;
                    return null;
                }
                return __exception;
            }
        }

        // C6b: coolantTankscript.Cool() — fan airflow only applied when engine.temp > fanOnTemp,
        // NOT when fanOn == true inside the hysteresis band [fanOffTemp, fanOnTemp]!
        [HarmonyPatch(typeof(coolantTankscript), nameof(coolantTankscript.Cool))]
        public static class RadiatorFanHysteresisPatch
        {
            public static bool Prefix(coolantTankscript __instance, float speed, enginescript engine)
            {
                if (!DejankConfig.FixEngineAndRadiatorFan.Value)
                    return true;

                __instance.ConditionRefresh();
                __instance.fanOn = DejankMath.UpdateRadiatorFanState(
                    __instance.fanOn, engine.temp, __instance.fanOnTemp, __instance.fanOffTemp, __instance.fanOnWhenEngineRuns);

                if (__instance.fanOn)
                {
                    speed = Mathf.Clamp(speed + __instance.selectedFanValue, __instance.selectedFanValue, mainscript.s.maxCarVelocity);
                }

                __instance.ThermostatValue = Mathf.InverseLerp(__instance.minThermostatTemp, __instance.maxThermostatTemp, engine.temp);
                float num = Mathf.Max(
                    __instance.coolant.F.GetPercent(mainscript.fluidenum.water),
                    __instance.coolant.F.GetPercent(mainscript.fluidenum.milk) * 0.75f,
                    __instance.coolant.F.GetPercent(mainscript.fluidenum.blood));

                __instance.value = __instance.selectedValue * __instance.ThermostatValue *
                    Mathf.InverseLerp(0f, __instance.coolant.F.maxC * 0.5f, __instance.coolant.F.GetAmount()) *
                    Mathf.Clamp(num, 0.5f, 1f);

                engine.temp += mainscript.s.calcTempChange(engine.temp, speed, __instance.value);

                if (__instance.fanOn && __instance.Fan != null)
                {
                    __instance.Fan.Rotate(0f, 0f, __instance.selectedFanSpeed * Time.deltaTime);
                }

                if (syncScript.IsHostOrSingle())
                {
                    __instance.coolant.F.ChangeWithoutMix((0f - __instance.selectedFluidLoss / 60f * Time.deltaTime) * __instance.ThermostatValue);
                }
                return false;
            }
        }

        // C16: pickupable.Drop() divides `throwForce * Time.fixedDeltaTime / RB.mass` with no mass floor or speed cap.
        // Light items (0.05-0.2 kg) get launched at 250+ m/s (900+ km/h), killing players on contact and triggering RevaMP Plausibility warnings.
        [HarmonyPatch(typeof(pickupable), nameof(pickupable.Drop), new Type[0])]
        public static class SmallObjectThrowVelocityPatch
        {
            public static void Prefix(pickupable __instance, out Vector3 __state)
            {
                __state = __instance != null ? __instance.throwForce : Vector3.zero;
            }

            public static void Postfix(pickupable __instance, Vector3 __state)
            {
                if (!DejankConfig.FixSmallObjectThrowVelocity.Value)
                    return;
                if (__instance == null || __instance.RB == null)
                    return;

                float forceMag = __state.magnitude;
                if (forceMag > 0.0001f)
                {
                    float safeDelta = DejankMath.ComputeSafeThrowDeltaSpeed(forceMag, Time.fixedDeltaTime, __instance.RB.mass);
                    Vector3 baseVel = __instance.v1;
                    // Guard against absurd PhysX depenetration spikes in v1 right at release
                    if (mainscript.s != null && mainscript.s.player != null && mainscript.s.player.RB != null)
                    {
                        Vector3 plVel = mainscript.s.player.RB.velocity;
                        Vector3 rel = baseVel - plVel;
                        if (rel.magnitude > 20f)
                            baseVel = plVel + rel.normalized * 20f;
                    }
                    __instance.RB.velocity = baseVel + (__state / forceMag) * safeDelta;
                }
                else if (mainscript.s != null && mainscript.s.player != null && mainscript.s.player.RB != null)
                {
                    // Even on a gentle drop (no throwForce), prevent PhysX hand-release depenetration from launching tiny objects
                    Vector3 plVel = mainscript.s.player.RB.velocity;
                    Vector3 rel = __instance.RB.velocity - plVel;
                    if (rel.magnitude > 25f)
                        __instance.RB.velocity = plVel + rel.normalized * 25f;
                }
            }
        }

        // C17: jointHelpScript.FreezeStart() dereferences joint.connectedBody.transform without null check,
        // throwing NullReferenceException inside mountStuff.Store -> Entities.EnsurePoseLock and aborting Mp.Tick entities mid-frame.
        [HarmonyPatch(typeof(jointHelpScript), nameof(jointHelpScript.FreezeStart))]
        public static class JointHelpFreezeStartNrePatch
        {
            public static bool Prefix(jointHelpScript __instance)
            {
                if (__instance == null) return false;
                var j1 = __instance.GetComponent<CharacterJoint>();
                if (j1 != null && j1.connectedBody == null)
                {
                    UnityEngine.Object.Destroy(j1);
                    return false;
                }
                var j2 = __instance.GetComponent<ConfigurableJoint>();
                if (j2 != null && j2.connectedBody == null)
                {
                    UnityEngine.Object.Destroy(j2);
                    return false;
                }
                return true;
            }
        }
    }
}
