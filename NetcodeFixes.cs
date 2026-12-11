using System.Collections;
using System.Collections.Generic;
using GeneszSteamP2PBase;
using HarmonyLib;
using UnityEngine;

namespace TLDDejank
{
    /// <summary>
    /// Block A — Vanilla netcode bugs that STILL RUN in Single Player and alongside TLD-RevaMP.
    /// Zero overlap with TLD-RevaMP patches.
    /// </summary>
    public static class NetcodeFixes
    {
        // A1: syncScript.SyncStuff() — missing 'continue;' after `if (!IsConnected()) { yield return wf; }`
        // causes an infinite O(N^2) loop over savedatascript.s.items even when disconnected.
        [HarmonyPatch(typeof(syncScript), nameof(syncScript.SyncStuff))]
        public static class SyncStuffLoopPatch
        {
            private static readonly List<uint> KeyBuffer = new List<uint>(256);

            public static bool Prefix(syncScript __instance, ref IEnumerator __result)
            {
                if (!DejankConfig.FixSyncStuffLoop.Value)
                    return true;

                __result = FixedSyncStuff(__instance);
                return false;
            }

            private static IEnumerator FixedSyncStuff(syncScript inst)
            {
                WaitForSeconds wf = new WaitForSeconds(inst.syncItemInterwall);
                while (true)
                {
                    if (!syncScript.IsConnected())
                    {
                        yield return wf;
                        continue;
                    }

                    var dict = savedatascript.s != null ? savedatascript.s.items : null;
                    if (dict == null || dict.Count == 0)
                    {
                        yield return wf;
                        continue;
                    }

                    KeyBuffer.Clear();
                    foreach (uint key in dict.Keys)
                        KeyBuffer.Add(key);

                    int batchLimit = inst.syncItemCount > 0f ? (int)inst.syncItemCount : 1;
                    int processed = 0;

                    for (int i = 0; i < KeyBuffer.Count; i++)
                    {
                        if (!syncScript.IsConnected())
                            break;

                        if (dict.TryGetValue(KeyBuffer[i], out tosaveitemscript item) && item != null)
                        {
                            item.MultiUpd();
                        }

                        processed++;
                        if (processed >= batchLimit)
                        {
                            processed = 0;
                            yield return null;
                        }
                    }

                    yield return wf;
                }
            }
        }

        // A2: SteamP2PMenuHandlerScript.UpdateRefresh() — runs SetActive on ~10 UI GameObjects
        // and allocates TMP clock strings every frame/0.5s even when menu is closed and disconnected.
        // Uses Prefix so TLD-RevaMP's Transpiler (SteamMenuDebugText) remains 100% intact when menu is open.
        [HarmonyPatch(typeof(SteamP2PMenuHandlerScript), nameof(SteamP2PMenuHandlerScript.UpdateRefresh))]
        public static class SteamMenuIdleRefreshPatch
        {
            public static bool Prefix(SteamP2PMenuHandlerScript __instance)
            {
                if (!DejankConfig.FixSteamMenuIdleRefresh.Value)
                    return true;

                if (__instance.menuOpen || SteamP2PNetworkingUnderTheHoodScript.IsConnected())
                    return true;

                if (__instance.windowFocused)
                    __instance.SetWindowFocused(false);

                SetInactiveIfActive(__instance.windowWrongPassword);
                SetInactiveIfActive(__instance.GMainScreen);
                SetInactiveIfActive(__instance.GMessage);
                SetInactiveIfActive(__instance.GMicrophone);
                SetInactiveIfActive(__instance.GChatRed);
                return false;
            }

            private static void SetInactiveIfActive(GameObject go)
            {
                if (go != null && go.activeSelf)
                    go.SetActive(false);
            }
        }

        // A3a: SteamP2PNetworkingUnderTheHoodScript.VoiceChatUpdMic() — hijacks OS Microphone.devices
        // and calls Microphone.End/Start on voice key press even in SP or during TLD-RevaMP sessions!
        [HarmonyPatch(typeof(SteamP2PNetworkingUnderTheHoodScript), nameof(SteamP2PNetworkingUnderTheHoodScript.VoiceChatUpdMic))]
        public static class VoiceMicHijackPatch
        {
            public static bool Prefix()
            {
                if (!DejankConfig.FixVoiceMicHijack.Value)
                    return true;

                return SteamP2PNetworkingUnderTheHoodScript.IsConnected();
            }
        }

        // A3b: SteamP2PNetworkingUnderTheHoodScript.Upd() — skips UpdDataText() string allocations
        // and microphone polling while disconnected, and also destroys leaked AudioClips (B3) during cleanup.
        [HarmonyPatch(typeof(SteamP2PNetworkingUnderTheHoodScript), nameof(SteamP2PNetworkingUnderTheHoodScript.Upd))]
        public static class HoodIdleUpdPatch
        {
            public static bool Prefix(SteamP2PNetworkingUnderTheHoodScript __instance)
            {
                if (!DejankConfig.FixVoiceMicHijack.Value)
                    return true;

                if (SteamP2PNetworkingUnderTheHoodScript.IsConnected())
                    return true;

                // Only clean up any lingering voiceAudioSources if non-empty
                var list = networkingScript.s != null ? networkingScript.s.voiceAudioSources : null;
                if (list != null && list.Count > 0)
                {
                    float now = SteamP2PNetworkingUnderTheHoodScript.GetTime();
                    for (int i = list.Count - 1; i >= 0; i--)
                    {
                        var entry = list[i];
                        if (entry == null)
                        {
                            list.RemoveAt(i);
                            continue;
                        }
                        if (now > entry.destroyTime)
                        {
                            DestroyVoiceEntry(entry);
                            list.RemoveAt(i);
                        }
                    }
                }
                return false;
            }

            internal static void DestroyVoiceEntry(destroyVoiceAudioSourceClass entry)
            {
                if (entry.obj != null)
                {
                    if (DejankConfig.FixVoiceLeaksAndLipsync.Value)
                    {
                        AudioSource src = entry.obj.GetComponent<AudioSource>();
                        if (src != null && src.clip != null)
                        {
                            Object.Destroy(src.clip);
                            src.clip = null;
                        }
                    }
                    Object.Destroy(entry.obj);
                }
            }
        }
    }
}
