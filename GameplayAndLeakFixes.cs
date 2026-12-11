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
    /// Block C7–C9, C13, C15 — Metal detector sorting, weather temperature typo,
    /// Texture2D/RenderTexture/Material leak cleanup, radio fixes, and misc blunders.
    /// Zero overlap with TLD-RevaMP patches.
    /// </summary>
    public static class GameplayAndLeakFixes
    {
        // C7: metalDetectorScript.Scan() — discarded `hits.OrderBy(x => x.distance)` return value!
        // Transpiler replaces the dead LINQ call with zero-alloc in-place insertion sort over hits[0..scannedCount-1].
        [HarmonyPatch(typeof(metalDetectorScript), "Scan")]
        public static class MetalDetectorSortPatch
        {
            private static readonly Func<RaycastHit, float> DistanceKey = h => h.distance;
            private static readonly FieldInfo HitsField = AccessTools.Field(typeof(metalDetectorScript), "hits");
            private static readonly FieldInfo ScannedCountField = AccessTools.Field(typeof(metalDetectorScript), "scannedCount");
            private static readonly MethodInfo SortHitsMethod = AccessTools.Method(typeof(MetalDetectorSortPatch), nameof(SortHitsInPlace));

            public static void SortHitsInPlace(RaycastHit[] hits, int count)
            {
                if (hits != null && count > 1)
                    DejankMath.InsertionSortByKey(hits, count, DistanceKey);
            }

            public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
            {
                if (!DejankConfig.FixMetalDetectorSort.Value)
                    return instructions;

                var list = new List<CodeInstruction>(instructions);
                for (int i = 0; i < list.Count - 1; i++)
                {
                    if ((list[i].opcode == OpCodes.Call || list[i].opcode == OpCodes.Callvirt) &&
                        list[i].operand is MethodInfo mi && mi.Name == "OrderBy" &&
                        list[i + 1].opcode == OpCodes.Pop)
                    {
                        // Walk back to `ldarg.0; ldfld hits` that starts `hits.OrderBy(...)`
                        int start = -1;
                        for (int k = i - 1; k >= Math.Max(0, i - 12); k--)
                        {
                            if (list[k].opcode == OpCodes.Ldarg_0 && k + 1 < i && list[k + 1].LoadsField(HitsField))
                            {
                                start = k;
                                break;
                            }
                        }

                        if (start >= 0)
                        {
                            // Keep labels on start instruction
                            var labels = new List<Label>(list[start].labels);
                            var replacement = new List<CodeInstruction>
                            {
                                new CodeInstruction(OpCodes.Ldarg_0) { labels = labels },
                                new CodeInstruction(OpCodes.Ldfld, HitsField),
                                new CodeInstruction(OpCodes.Ldarg_0),
                                new CodeInstruction(OpCodes.Ldfld, ScannedCountField),
                                new CodeInstruction(OpCodes.Call, SortHitsMethod)
                            };
                            list.RemoveRange(start, (i + 1) - start + 1);
                            list.InsertRange(start, replacement);
                            break;
                        }
                    }
                }
                return list;
            }
        }

        // C8: napszakvaltakozas.FixedUpdate() — typo `InverseLerp(0.7f, 9f, lerp)` instead of `0.9f`
        // (Only changes the `ldc.r4 9.0` constant right after `ldc.r4 0.7`, so TLD-RevaMP's CloudClock patch is untouched.)
        [HarmonyPatch(typeof(napszakvaltakozas), "FixedUpdate")]
        public static class WeatherTempTypoPatch
        {
            public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
            {
                if (!DejankConfig.FixWeatherTempAndClouds.Value)
                    return instructions;

                var list = new List<CodeInstruction>(instructions);
                for (int i = 1; i < list.Count; i++)
                {
                    if (list[i - 1].opcode == OpCodes.Ldc_R4 && list[i - 1].operand is float fPrev && Math.Abs(fPrev - 0.7f) < 0.0001f &&
                        list[i].opcode == OpCodes.Ldc_R4 && list[i].operand is float fCurr && Math.Abs(fCurr - 9f) < 0.0001f)
                    {
                        list[i].operand = 0.9f;
                        break;
                    }
                }
                return list;
            }
        }

        // C9a: mainscript.ActuallyTakeScreenShot() — leaks RGBAHalf Texture2D + Sprite + dangling RenderTexture.active every Esc
        [HarmonyPatch(typeof(mainscript), nameof(mainscript.ActuallyTakeScreenShot))]
        public static class ScreenshotLeakPatch
        {
            public static bool Prefix(mainscript __instance)
            {
                if (!DejankConfig.FixScreenshotAndMaterialLeaks.Value)
                    return true;

                var cam = __instance.player.saveScreenshotCam;
                cam.transform.position = __instance.player.Cam.transform.position;
                cam.transform.rotation = __instance.player.Cam.transform.rotation;

                if (__instance.menuBackGroundSaveSprite == null ||
                    __instance.menuBackGroundSaveSprite.width != 320 ||
                    __instance.menuBackGroundSaveSprite.height != 180)
                {
                    if (__instance.menuBackGroundSaveSprite != null)
                        UnityEngine.Object.Destroy(__instance.menuBackGroundSaveSprite);
                    __instance.menuBackGroundSaveSprite = new Texture2D(320, 180, TextureFormat.RGBAHalf, mipChain: false);
                }

                RenderTexture prevActive = RenderTexture.active;
                RenderTexture rt = RenderTexture.GetTemporary(320, 180, 0);
                try
                {
                    cam.targetTexture = rt;
                    cam.Render();
                    __instance.player.ppc.MotionBlurOn();
                    RenderTexture.active = rt;
                    __instance.menuBackGroundSaveSprite.ReadPixels(new Rect(0f, 0f, rt.width, rt.height), 0, 0);
                    __instance.menuBackGroundSaveSprite.Apply();
                }
                finally
                {
                    cam.targetTexture = null;
                    RenderTexture.active = prevActive;
                    RenderTexture.ReleaseTemporary(rt);
                }

                if (__instance.menu != null && __instance.menu.menuBackGroundImage != null)
                {
                    var oldSprite = __instance.menu.menuBackGroundImage.sprite;
                    if (oldSprite == null || oldSprite.texture != __instance.menuBackGroundSaveSprite)
                    {
                        if (oldSprite != null)
                            UnityEngine.Object.Destroy(oldSprite);
                        __instance.menu.menuBackGroundImage.sprite = Sprite.Create(
                            __instance.menuBackGroundSaveSprite,
                            new Rect(0f, 0f, 320f, 180f),
                            new Vector2(0.5f, 0.5f));
                    }
                }
                return false;
            }
        }

        // C9b: mirrorscript.OnDestroy() — calls M.rt.Release() but never destroys M.rt or M.mat
        [HarmonyPatch(typeof(mirrorscript), "OnDestroy")]
        public static class MirrorDestroyLeakPatch
        {
            public static void Postfix(mirrorscript __instance)
            {
                if (!DejankConfig.FixScreenshotAndMaterialLeaks.Value || __instance.M == null)
                    return;

                if (__instance.M.C != null)
                    __instance.M.C.targetTexture = null;

                if (__instance.M.rt != null)
                {
                    UnityEngine.Object.Destroy(__instance.M.rt);
                    __instance.M.rt = null;
                }
                if (__instance.M.mat != null)
                {
                    UnityEngine.Object.Destroy(__instance.M.mat);
                    __instance.M.mat = null;
                }
            }
        }

        // Helper component that destroys cloned Materials when its GameObject is destroyed
        public sealed class ClonedMaterialDisposer : MonoBehaviour
        {
            private readonly List<Material> _materials = new List<Material>(4);

            public void Track(Material m)
            {
                if (m != null && !_materials.Contains(m))
                    _materials.Add(m);
            }

            private void OnDestroy()
            {
                for (int i = 0; i < _materials.Count; i++)
                {
                    if (_materials[i] != null)
                        UnityEngine.Object.Destroy(_materials[i]);
                }
                _materials.Clear();
            }
        }

        // C9c: headlightscript.FStart() — clones MOFF and state materials without ever destroying them
        [HarmonyPatch(typeof(headlightscript), nameof(headlightscript.FStart))]
        public static class HeadlightMaterialLeakPatch
        {
            public static void Postfix(headlightscript __instance)
            {
                if (!DejankConfig.FixScreenshotAndMaterialLeaks.Value || __instance.paint == null)
                    return;

                var disposer = __instance.gameObject.GetComponent<ClonedMaterialDisposer>()
                               ?? __instance.gameObject.AddComponent<ClonedMaterialDisposer>();

                disposer.Track(__instance.MOFF);
                if (__instance.states != null)
                {
                    for (int n = 0; n < __instance.states.Count; n++)
                    {
                        var renderers = __instance.states[n].renderers;
                        if (renderers == null) continue;
                        for (int r = 0; r < renderers.Count; r++)
                        {
                            disposer.Track(renderers[r].M);
                        }
                    }
                }
            }
        }

        // C9d: fluidGraphicScript.FStart() — clones `mat = new Material(mat)` on every bottle/tank without OnDestroy
        [HarmonyPatch(typeof(fluidGraphicScript), nameof(fluidGraphicScript.FStart))]
        public static class FluidGraphicMaterialLeakPatch
        {
            public static void Postfix(fluidGraphicScript __instance)
            {
                if (!DejankConfig.FixScreenshotAndMaterialLeaks.Value || __instance.mat == null || __instance.R == null)
                    return;

                var disposer = __instance.gameObject.GetComponent<ClonedMaterialDisposer>()
                               ?? __instance.gameObject.AddComponent<ClonedMaterialDisposer>();
                disposer.Track(__instance.mat);
            }
        }

        // C13a: radioscript.Update() — writes `.material` every frame even when radio is OFF
        [HarmonyPatch(typeof(radioscript), "Update")]
        public static class RadioMaterialChurnPatch
        {
            private sealed class RadioState { public int LastLit = -1; }
            private static readonly ConditionalWeakTable<radioscript, RadioState> States = new ConditionalWeakTable<radioscript, RadioState>();

            private static readonly MethodInfo SetMatMethod = AccessTools.PropertySetter(typeof(Renderer), nameof(Renderer.material));
            private static readonly MethodInfo SafeSetMatMethod = AccessTools.Method(typeof(RadioMaterialChurnPatch), nameof(SetSharedMaterialIfChanged));

            public static void SetSharedMaterialIfChanged(Renderer r, Material mat)
            {
                if (r != null && r.sharedMaterial != mat)
                    r.sharedMaterial = mat;
            }

            public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
            {
                if (!DejankConfig.FixRadioMaterialAndStations.Value)
                    return instructions;

                var list = new List<CodeInstruction>(instructions);
                for (int i = 0; i < list.Count; i++)
                {
                    if (list[i].Calls(SetMatMethod))
                    {
                        list[i] = new CodeInstruction(OpCodes.Call, SafeSetMatMethod);
                    }
                }
                return list;
            }
        }

        // C13b: radioscript.SetRadio() — missing `else if (num4 < value)` for 2nd-closest station + empty list crash
        [HarmonyPatch(typeof(radioscript), nameof(radioscript.SetRadio))]
        public static class RadioSecondStationPatch
        {
            private static float[] _freqScratch = new float[32];

            public static bool Prefix(radioscript __instance)
            {
                if (!DejankConfig.FixRadioMaterialAndStations.Value)
                    return true;

                var list = __instance.amfm ? mainscript.s.radioChsAM : mainscript.s.radioChs;
                if (list == null || list.Count == 0)
                {
                    if (__instance.SC != null) __instance.SC.volume = 0f;
                    if (__instance.SC2 != null) __instance.SC2.volume = 0f;
                    if (__instance.SS != null) __instance.SS.volume = Mathf.Lerp(0f, 1f, __instance.Bvolume.tunedLerp);
                    return false;
                }

                if (_freqScratch.Length < list.Count)
                    _freqScratch = new float[list.Count];
                for (int i = 0; i < list.Count; i++)
                    _freqScratch[i] = list[i].FR;

                DejankMath.FindTwoClosestStations(_freqScratch, list.Count, __instance.FR,
                    out int bestIdx, out float bestDist, out int secondIdx, out float secondDist);

                if (bestIdx < 0)
                    return false;

                var bestCh = list[bestIdx];
                if (__instance.SC.clip != bestCh.currentClip)
                {
                    if (bestCh.custom)
                    {
                        if (bestCh.radio == null || bestCh.radio == __instance || __instance.DistFromPlayer() < bestCh.radio.DistFromPlayer())
                        {
                            if (bestCh.radio != null)
                                bestCh.radio.NotCustomAnymore();
                            bestCh.radio = __instance;
                            __instance.SC.clip = bestCh.currentClip;
                        }
                        else
                        {
                            __instance.NotCustomAnymore();
                        }
                    }
                    else
                    {
                        __instance.SC.clip = bestCh.currentClip;
                    }
                    __instance.SC.time = 0f;
                }

                if (__instance.SC.clip != null && Mathf.Abs(__instance.SC.time - bestCh.cTime) > 0.5f)
                {
                    __instance.SC.time = bestCh.cTime < __instance.SC.clip.length
                        ? bestCh.cTime
                        : Mathf.Max(0f, __instance.SC.clip.length - 0.1f);
                }

                float bandwidth = __instance.amfm ? mainscript.s.FRTAM : mainscript.s.FRTFM;
                __instance.channelVolume = Mathf.InverseLerp(bandwidth, 0f, bestDist) * __instance.electronics.output;
                __instance.staticVolume = 1f - __instance.channelVolume;
                __instance.channelVolume2 = secondIdx != -1
                    ? Mathf.InverseLerp(bandwidth, 0f, secondDist) * __instance.electronics.output
                    : 0f;

                __instance.SS.volume = Mathf.Lerp(0f, __instance.staticVolume, __instance.Bvolume.tunedLerp);
                __instance.SC.volume = bestCh.custom
                    ? Mathf.Lerp(0f, __instance.channelVolume, __instance.Bvolume.tunedLerp)
                    : Mathf.Lerp(0f, __instance.channelVolume, __instance.Bvolume.tunedLerp) * bestCh.currentVolume;

                if (secondIdx != -1)
                {
                    var secondCh = list[secondIdx];
                    if (__instance.SC2.clip != secondCh.currentClip)
                    {
                        if (secondCh.custom)
                        {
                            if (secondCh.radio == null || secondCh.radio == __instance || __instance.DistFromPlayer() < secondCh.radio.DistFromPlayer())
                            {
                                if (secondCh.radio != null)
                                    secondCh.radio.NotCustomAnymore();
                                secondCh.radio = __instance;
                                __instance.SC2.clip = secondCh.currentClip;
                            }
                            else
                            {
                                __instance.NotCustomAnymore();
                            }
                        }
                        else
                        {
                            __instance.SC2.clip = secondCh.currentClip;
                        }
                        __instance.SC2.time = 0f;
                    }

                    if (__instance.SC2.clip != null)
                    {
                        if (Mathf.Abs(__instance.SC2.time - secondCh.cTime) > 0.5f)
                        {
                            __instance.SC2.time = secondCh.cTime < __instance.SC2.clip.length
                                ? secondCh.cTime
                                : Mathf.Max(0f, __instance.SC2.clip.length - 0.1f);
                        }
                        __instance.SC2.volume = secondCh.custom
                            ? Mathf.Lerp(0f, __instance.channelVolume2 * 0.5f, __instance.Bvolume.tunedLerp)
                            : Mathf.Lerp(0f, __instance.channelVolume2, __instance.Bvolume.tunedLerp);
                    }
                    if (!__instance.SC2.isPlaying && __instance.SC2.clip != null)
                        __instance.SC2.Play();
                }
                else
                {
                    __instance.SC2.volume = 0f;
                }

                if (!__instance.SC.isPlaying && __instance.SC.clip != null)
                    __instance.SC.Play();
                if (!__instance.SS.isPlaying && __instance.SS.clip != null)
                    __instance.SS.Play();

                return false;
            }
        }

        // C15a: explosionscript.Explode() — computes `power *= 2f` for cars, then passes `explosionForce + explosionForce` instead of `power`!
        [HarmonyPatch(typeof(explosionscript), nameof(explosionscript.Explode), new Type[0])]
        public static class ExplosionPowerFixPatch
        {
            private static readonly FieldInfo ExplosionForceField = AccessTools.Field(typeof(explosionscript), nameof(explosionscript.explosionForce));
            private static readonly FieldInfo PowerField = AccessTools.Field(typeof(explosionscript), "power");

            public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
            {
                if (!DejankConfig.FixMiscBlunders.Value)
                    return instructions;

                var list = new List<CodeInstruction>(instructions);
                // Match: ldarg.0; ldfld explosionForce; ldarg.0; ldfld explosionForce; add
                for (int i = 0; i < list.Count - 4; i++)
                {
                    if (list[i].opcode == OpCodes.Ldarg_0 &&
                        list[i + 1].LoadsField(ExplosionForceField) &&
                        list[i + 2].opcode == OpCodes.Ldarg_0 &&
                        list[i + 3].LoadsField(ExplosionForceField) &&
                        list[i + 4].opcode == OpCodes.Add)
                    {
                        list[i + 1].operand = PowerField;
                        list[i + 2].opcode = OpCodes.Nop; list[i + 2].operand = null;
                        list[i + 3].opcode = OpCodes.Nop; list[i + 3].operand = null;
                        list[i + 4].opcode = OpCodes.Nop; list[i + 4].operand = null;
                        break;
                    }
                }
                return list;
            }
        }

        // C15b: tankscript.OnDestroy() — checked `TC != null` INSIDE `foreach (var item in TC)` and leaked `this` in `mass.tanks`
        [HarmonyPatch(typeof(tankscript), "OnDestroy")]
        public static class TankDestroySafePatch
        {
            public static bool Prefix(tankscript __instance)
            {
                if (!DejankConfig.FixMiscBlunders.Value)
                    return true;

                if (__instance.mass != null && __instance.mass.tanks != null)
                {
                    __instance.mass.tanks.Remove(__instance);
                }

                if (__instance.TC != null)
                {
                    for (int i = 0; i < __instance.TC.Count; i++)
                    {
                        var cap = __instance.TC[i];
                        if (cap != null)
                            UnityEngine.Object.Destroy(cap.gameObject);
                    }
                }
                return false;
            }
        }

        // C15c: AirPlaneSpawnScript.Upd() — spawns planes around world origin (0, y, 0) instead of PlaneCustomSpace.position!
        [HarmonyPatch(typeof(AirPlaneSpawnScript), nameof(AirPlaneSpawnScript.Upd))]
        public static class AirPlaneSpawnOriginPatch
        {
            public static void Postfix(AirPlaneSpawnScript __instance, int __state)
            {
                if (!DejankConfig.FixMiscBlunders.Value || __instance.Planes == null || __instance.PlaneCustomSpace == null)
                    return;

                if (__instance.Planes.Count > __state)
                {
                    Transform spawned = __instance.Planes[__instance.Planes.Count - 1];
                    if (spawned != null)
                    {
                        Vector3 center = __instance.PlaneCustomSpace.position;
                        Vector3 p = spawned.position;
                        spawned.position = new Vector3(center.x + p.x, center.y, center.z + p.z);
                    }
                }
            }

            public static void Prefix(AirPlaneSpawnScript __instance, out int __state)
            {
                __state = __instance.Planes != null ? __instance.Planes.Count : 0;
            }
        }
    }
}
