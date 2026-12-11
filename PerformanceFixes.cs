using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using HarmonyLib;
using UnityEngine;

namespace TLDDejank
{
    /// <summary>
    /// Block C10–C12, C14 — Zero-allocation hotpath fixes (pickupable, interior audio, sens2,
    /// mirrors & reflections sorting + farClipPlane order, and attachable slot scanning).
    /// Zero overlap with TLD-RevaMP patches.
    /// </summary>
    public static class PerformanceFixes
    {
        // C10: pickupable.FixedUpdate() — world-wide 10s thundering herd calling allocating Physics.OverlapSphere().Length != 0
        [HarmonyPatch(typeof(pickupable), "FixedUpdate")]
        public static class PickupableInteriorCheckPatch
        {
            public static bool Prefix(pickupable __instance)
            {
                if (!DejankConfig.FixPickupableInteriorCheck.Value)
                    return true;

                if (__instance.pickedUp)
                    return false;

                float interval = DejankMath.StaggerInterval(__instance.GetInstanceID(), 10f);
                if (Time.time - __instance.lastInteriorSensed > interval)
                {
                    __instance.lastInteriorSensed = Time.time;
                    __instance.inInterior = Physics.CheckSphere(__instance.transform.position, 0.1f, mainscript.s.interiorLayer);
                }
                return false;
            }
        }

        // C11a: sens2.FixedUpdate() — 50 Hz allocating Physics.OverlapSphere
        [HarmonyPatch(typeof(sens2), "FixedUpdate")]
        public static class Sens2NonAllocPatch
        {
            private sealed class Sens2Buf
            {
                public readonly Collider[] Buffer = new Collider[16];
                public int LastCount;
            }

            private static readonly ConditionalWeakTable<sens2, Sens2Buf> Buffers = new ConditionalWeakTable<sens2, Sens2Buf>();

            internal static int GetCachedCount(sens2 s)
            {
                return Buffers.TryGetValue(s, out var b) ? b.LastCount : (s.T2 != null ? s.T2.Length : 0);
            }

            public static bool Prefix(sens2 __instance)
            {
                if (!DejankConfig.FixInteriorAudioAndSens2.Value)
                    return true;

                if (__instance.v > 0)
                {
                    __instance.v--;
                }
                else
                {
                    __instance.sensed = false;
                    __instance.T = null;
                    __instance.T2 = null;
                }

                var buf = Buffers.GetOrCreateValue(__instance);
                int hitCount = Physics.OverlapSphereNonAlloc(__instance.transform.position, __instance.radius, buf.Buffer, __instance.LM);
                // Clear stale references beyond hitCount so callers reading T2.Length don't see stale colliders
                for (int i = hitCount; i < buf.LastCount; i++)
                    buf.Buffer[i] = null;
                buf.LastCount = hitCount;

                if (hitCount > 0)
                {
                    __instance.sensed = true;
                    __instance.v = 3;
                    __instance.T = buf.Buffer[0];
                    __instance.cols = buf.Buffer;
                    __instance.T2 = buf.Buffer;
                }
                return false;
            }
        }

        // C11b: fpscontroller.SetOutSideAudio() — per-frame `new float[]` + `GetComponent<interiorscript>()` loop
        [HarmonyPatch(typeof(fpscontroller), nameof(fpscontroller.SetOutSideAudio))]
        public static class InteriorAudioNoAllocPatch
        {
            private sealed class InteriorHolder { public interiorscript Script; }
            private sealed class RootRbHolder { public Rigidbody Rb; }

            private static readonly ConditionalWeakTable<Collider, InteriorHolder> InteriorCache = new ConditionalWeakTable<Collider, InteriorHolder>();
            private static readonly ConditionalWeakTable<Transform, RootRbHolder> RootRbCache = new ConditionalWeakTable<Transform, RootRbHolder>();

            private static interiorscript GetInteriorCached(Collider col)
            {
                if (col == null) return null;
                if (!InteriorCache.TryGetValue(col, out var holder))
                {
                    holder = new InteriorHolder { Script = col.GetComponent<interiorscript>() };
                    InteriorCache.Add(col, holder);
                }
                return holder.Script;
            }

            private static Rigidbody GetRootRbCached(Transform root)
            {
                if (root == null) return null;
                if (!RootRbCache.TryGetValue(root, out var holder))
                {
                    holder = new RootRbHolder { Rb = root.GetComponent<Rigidbody>() };
                    RootRbCache.Add(root, holder);
                }
                return holder.Rb;
            }

            public static bool Prefix(fpscontroller __instance)
            {
                if (!DejankConfig.FixInteriorAudioAndSens2.Value)
                    return true;

                float num = 1f;
                __instance.currentInterior = null;
                var sens = __instance.interiorsens;

                if (sens != null && sens.sensed && sens.T != null)
                {
                    var temp = GetInteriorCached(sens.T);
                    if (temp != null)
                        __instance.currentInterior = temp;

                    if (__instance.carInterior != null)
                    {
                        __instance.currentInterior = __instance.carInterior;
                        __instance.carInterior = null;
                    }
                }
                else
                {
                    __instance.interiorRB = null;
                }

                if (__instance.currentInterior != null)
                {
                    __instance.interiorRB = GetRootRbCached(__instance.currentInterior.transform.root);
                    num *= __instance.defInteriorM;

                    float minDoor = float.MaxValue;
                    bool any = false;
                    var arr = sens != null ? sens.T2 : null;
                    int limit = arr != null ? Math.Min(arr.Length, Sens2NonAllocPatch.GetCachedCount(sens)) : 0;

                    for (int i = 0; i < limit; i++)
                    {
                        var col = arr[i];
                        if (col == null) continue;
                        var sc = GetInteriorCached(col);
                        float val = 0f;
                        if (sc != null)
                        {
                            val = sc.invert ? (1f - sc.GetValue()) : sc.GetValue();
                        }
                        if (val < minDoor) minDoor = val;
                        any = true;
                    }

                    __instance.interiorDoorsValue = any ? minDoor : 0f;
                    num += (1f - (__instance.currentInterior.useValue ? __instance.currentInterior.value : __instance.defInteriorM)) * __instance.interiorDoorsValue;
                }
                else
                {
                    __instance.interiorRB = null;
                    __instance.currentInterior = null;
                    __instance.interiorDoorsValue = 1f;
                }

                __instance.outsideVolume = Mathf.Lerp(__instance.outsideVolume, num, __instance.interiorLerpM * __instance.dt);
                __instance.mixer.SetFloat("Outside", mainscript.SetVolume(__instance.outsideVolume));
                __instance.mixer.SetFloat("CarSounds", mainscript.SetVolume(__instance.outsideVolume * __instance.FCarSoundM));
                return false;
            }
        }

        // C12a: mainscript.MirrorsUpdate(Vector3, Camera, bool) — eliminates per-frame LINQ `.OrderBy().ToList()`
        // and sets `C.farClipPlane` BEFORE `Turn(true, _render: true)` so the mirror renders with the current farClipPlane!
        [HarmonyPatch(typeof(mainscript), nameof(mainscript.MirrorsUpdate), new[] { typeof(Vector3), typeof(Camera), typeof(bool) })]
        public static class MirrorsUpdateSortAndFarClipPatch
        {
            private static readonly Comparison<mainscript.mirror> MirrorDistanceCmp = (a, b) => a.distance.CompareTo(b.distance);

            public static bool Prefix(mainscript __instance, Vector3 _mirrorHeadPos, Camera _cam, bool _depth)
            {
                if (!DejankConfig.FixMirrorsSortAndFarClip.Value)
                    return true;

                if (!settingsscript.s.S.BMirrors || __instance.pauseMenuOpen)
                    return false;

                var mirrors = __instance.Mirrors;
                Vector3 playerPos = __instance.player.transform.position;
                int count = mirrors.Count;
                for (int i = 0; i < count; i++)
                {
                    mirrors[i].distance = Vector3.Distance(playerPos, mirrors[i].T.position);
                }

                if (count > 1)
                    mirrors.Sort(MirrorDistanceCmp);

                float mirrorDrawDist = settingsscript.s.S.FMirrorDrawDistance;
                for (int j = 0; j < count; j++)
                {
                    var m = mirrors[j];
                    if (j >= 5)
                    {
                        m.Turn(turnOn: false, _render: false);
                        continue;
                    }

                    m.C.fieldOfView = Mathf.Lerp(__instance.minFov, __instance.maxFov,
                        Mathf.InverseLerp(__instance.maxDist, __instance.minDist, Vector3.Distance(m.CT.position, _mirrorHeadPos)));
                    Vector3 refl = Vector3.Reflect(m.T.position - _mirrorHeadPos, m.T.up);
                    m.CT.LookAt(m.T.position + refl, m.T.forward);

                    float distFactor = Mathf.InverseLerp(__instance.maxDist, __instance.minDist, m.distance);
                    if (distFactor > 0f && Vector3.Angle(m.T.up, refl) < 90f && m.R.isVisible)
                    {
                        // Set farClipPlane BEFORE Turn(true, _render: true)!
                        m.C.farClipPlane = mirrorDrawDist * distFactor;
                        m.Turn(turnOn: true, _render: true);
                    }
                    else
                    {
                        m.Turn(turnOn: false, _render: false);
                    }
                }

                reflectionMainScript.SeeUpd(_cam, _mirrorHeadPos);
                return false;
            }
        }

        // C12b: reflectionMainScript.MoveReflectionCam() — eliminates per-frame LINQ `.OrderBy().ToList()` & closure
        [HarmonyPatch(typeof(reflectionMainScript), nameof(reflectionMainScript.MoveReflectionCam))]
        public static class ReflectionSortNoAllocPatch
        {
            private static Vector3 _sortRefPos;
            private static readonly Comparison<reflectionPlaneScript> PlaneDistCmp = (a, b) =>
            {
                float da = (a.t.position - _sortRefPos).sqrMagnitude;
                float db = (b.t.position - _sortRefPos).sqrMagnitude;
                return da.CompareTo(db);
            };

            public static bool Prefix(reflectionMainScript __instance, Camera _cam, Vector3 _mirrorHeadPos)
            {
                if (!DejankConfig.FixMirrorsSortAndFarClip.Value)
                    return true;

                var planes = __instance.reflectionPlanes;
                for (int i = planes.Count - 1; i >= 0; i--)
                {
                    if (planes[i] == null)
                        planes.RemoveAt(i);
                }

                if (planes.Count > 1)
                {
                    _sortRefPos = _mirrorHeadPos;
                    planes.Sort(PlaneDistCmp);
                }

                __instance.Turn(_onOff: false, _upd: false);
                for (int i = 0; i < planes.Count; i++)
                {
                    planes[i].Upd(_cam, _mirrorHeadPos);
                }
                __instance.Turn(settingsscript.s.S.BMirrors, _upd: false);
                return false;
            }
        }

        // C14: attachablescript.Scan() — replaces allocating OverlapSphere + LINQ `.OrderBy().ToArray()`
        // with zero-alloc OverlapSphereNonAlloc + O(N) nearest-valid-slot scan.
        [HarmonyPatch(typeof(attachablescript), nameof(attachablescript.Scan))]
        public static class AttachableScanNoAllocPatch
        {
            private static readonly Collider[] ScanBuf = new Collider[64];

            public static bool Prefix(attachablescript __instance, ref partslotscript __result)
            {
                if (!DejankConfig.FixAttachableScanAlloc.Value)
                    return true;

                if (!__instance.isPart)
                {
                    __result = null;
                    return false;
                }

                Vector3 pos = __instance.transform.position;
                float radius = __instance.scanRadius == 0f
                    ? mainscript.s.defScanRadius
                    : mainscript.s.defScanRadius * __instance.scanRadius;

                int hitCount = Physics.OverlapSphereNonAlloc(pos, radius, ScanBuf, mainscript.s.scanLayer);
                partslotscript bestSlot = null;
                float bestSqrDist = float.MaxValue;

                for (int i = 0; i < hitCount; i++)
                {
                    Collider col = ScanBuf[i];
                    if (col == null) continue;

                    float sqrDist = (col.transform.position - pos).sqrMagnitude;
                    if (sqrDist >= bestSqrDist)
                        continue;

                    partslotscript slot = col.GetComponent<partslotscript>();
                    if (slot != null && slot.CanCraft(__instance))
                    {
                        bestSqrDist = sqrDist;
                        bestSlot = slot;
                    }
                }

                __result = bestSlot;
                return false;
            }
        }
    }
}
