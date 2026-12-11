using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using UnityEngine;

namespace TLDDejank
{
    /// <summary>
    /// Block D — Targeted CPU & GC optimizations for TLD-RevaMP multiplayer netcode.
    /// Soft-dependency safe: only patches when TLDRevamp.Net types are present at runtime.
    /// </summary>
    public static class RevaMpNetcodeFixes
    {
        private sealed class RbCacheEntry
        {
            public Rigidbody Rb;
            public float NextCheckAt;
        }

        private static readonly ConditionalWeakTable<Component, RbCacheEntry> RbCache =
            new ConditionalWeakTable<Component, RbCacheEntry>();

        private static Component _lastBodyPlayer;
        private static Component _lastBodyRelay;

        public static int Apply(Harmony harmony)
        {
            int count = 0;

            var entityRepairType = AccessTools.TypeByName("TLDRevamp.Net.EntityRepair");
            var entitiesType = AccessTools.TypeByName("TLDRevamp.Net.Entities");
            var proxyPresType = AccessTools.TypeByName("TLDRevamp.Net.EntityProxyPresentation");
            var cargoInterType = AccessTools.TypeByName("TLDRevamp.Net.EntityCargoInteraction");

            // D1: Disable background debug-only PoiCensusTick (5s O(N^2) building scan for log output).
            // NOTE: Do NOT disable Entities.AnomalyWatch / AnomalyTick — it runs RepairTick() which auto-repairs missing car parts!
            if (DejankConfig.RevaMpDisableDebugTelemetry.Value)
            {
                if (entityRepairType != null)
                {
                    var poiCensus = AccessTools.Method(entityRepairType, "PoiCensusTick");
                    if (poiCensus != null)
                    {
                        harmony.Patch(poiCensus, prefix: new HarmonyMethod(typeof(RevaMpNetcodeFixes), nameof(SkipFalsePrefix)));
                        count++;
                    }
                }
            }

            // D2: Cache GetComponent<Rigidbody>() in 20Hz TickOwnedState and GetComponent<BodyContactRelay>() in BodyNearTick
            if (DejankConfig.RevaMpCacheHotGetComponents.Value)
            {
                if (entitiesType != null)
                {
                    var tickOwned = AccessTools.Method(entitiesType, "TickOwnedState");
                    if (tickOwned != null)
                    {
                        harmony.Patch(tickOwned, transpiler: new HarmonyMethod(typeof(RevaMpNetcodeFixes), nameof(TickOwnedStateTranspiler)));
                        count++;
                    }
                }

                if (cargoInterType != null)
                {
                    var bodyNear = AccessTools.Method(cargoInterType, "BodyNearTick");
                    if (bodyNear != null)
                    {
                        harmony.Patch(bodyNear, transpiler: new HarmonyMethod(typeof(RevaMpNetcodeFixes), nameof(BodyNearTickTranspiler)));
                        count++;
                    }
                }
            }

            // D3: Enable remote car shadow LOD beyond configured distance (default 45m)
            if (DejankConfig.RevaMpCopyFarShadowsDist.Value > 0f && proxyPresType != null)
            {
                var farField = AccessTools.Field(proxyPresType, "CopyFarShadowsM");
                if (farField != null && farField.FieldType == typeof(float))
                {
                    float cur = (float)farField.GetValue(null);
                    if (cur <= 0f)
                        farField.SetValue(null, DejankConfig.RevaMpCopyFarShadowsDist.Value);
                    count++;
                }
            }

            return count;
        }

        private static bool SkipFalsePrefix() => false;

        /// Zero-alloc cached Rigidbody lookup for Entities.TickOwnedState (20Hz per shared item).
        /// Never negative-caches null so newly detached car parts (wheel/engine) pick up their new Rigidbody immediately.
        public static Rigidbody GetCachedRigidbody(Component comp)
        {
            if (comp == null) return null;

            if (RbCache.TryGetValue(comp, out var entry))
            {
                if (entry.Rb != null)
                    return entry.Rb;
            }
            else
            {
                entry = new RbCacheEntry();
                RbCache.Add(comp, entry);
            }

            entry.Rb = comp.GetComponent<Rigidbody>();
            return entry.Rb;
        }

        /// Zero-alloc cached BodyContactRelay lookup for EntityCargoInteraction.BodyNearTick (every FixedUpdate while walking).
        public static Component GetCachedBodyRelay(Component pl, Type relayType)
        {
            if (pl == null) return null;
            if (ReferenceEquals(pl, _lastBodyPlayer) && _lastBodyRelay != null)
                return _lastBodyRelay;

            _lastBodyPlayer = pl;
            _lastBodyRelay = pl.GetComponent(relayType);
            return _lastBodyRelay;
        }

        public static IEnumerable<CodeInstruction> TickOwnedStateTranspiler(IEnumerable<CodeInstruction> instructions)
        {
            var cachedMethod = AccessTools.Method(typeof(RevaMpNetcodeFixes), nameof(GetCachedRigidbody));
            foreach (var ins in instructions)
            {
                if ((ins.opcode == OpCodes.Callvirt || ins.opcode == OpCodes.Call) &&
                    ins.operand is MethodInfo mi &&
                    mi.Name == "GetComponent" &&
                    mi.IsGenericMethod &&
                    mi.GetParameters().Length == 0 &&
                    mi.DeclaringType == typeof(Component))
                {
                    var genArgs = mi.GetGenericArguments();
                    if (genArgs.Length == 1 && genArgs[0] == typeof(Rigidbody))
                    {
                        yield return new CodeInstruction(OpCodes.Call, cachedMethod) { labels = ins.labels, blocks = ins.blocks };
                        continue;
                    }
                }
                yield return ins;
            }
        }

        public static IEnumerable<CodeInstruction> BodyNearTickTranspiler(IEnumerable<CodeInstruction> instructions)
        {
            var relayType = AccessTools.TypeByName("TLDRevamp.Net.BodyContactRelay");
            if (relayType == null)
            {
                foreach (var ins in instructions) yield return ins;
                yield break;
            }

            var helper = AccessTools.Method(typeof(RevaMpNetcodeFixes), nameof(GetCachedBodyRelay));
            var getTypeFromHandle = AccessTools.Method(typeof(Type), nameof(Type.GetTypeFromHandle), new[] { typeof(RuntimeTypeHandle) });

            foreach (var ins in instructions)
            {
                if ((ins.opcode == OpCodes.Callvirt || ins.opcode == OpCodes.Call) &&
                    ins.operand is MethodInfo mi &&
                    mi.Name == "GetComponent" &&
                    mi.IsGenericMethod &&
                    mi.GetParameters().Length == 0 &&
                    mi.DeclaringType == typeof(Component))
                {
                    var genArgs = mi.GetGenericArguments();
                    if (genArgs.Length == 1 && genArgs[0] == relayType)
                    {
                        // Stack has Component `pl`; push `typeof(BodyContactRelay)` and call GetCachedBodyRelay(pl, relayType)
                        yield return new CodeInstruction(OpCodes.Ldtoken, relayType) { labels = ins.labels, blocks = ins.blocks };
                        yield return new CodeInstruction(OpCodes.Call, getTypeFromHandle);
                        yield return new CodeInstruction(OpCodes.Call, helper);
                        yield return new CodeInstruction(OpCodes.Castclass, relayType);
                        continue;
                    }
                }
                yield return ins;
            }
        }
    }
}
