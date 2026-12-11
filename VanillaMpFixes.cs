using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using GeneszSteamP2PBase;
using HarmonyLib;
using Steamworks;
using UnityEngine;

namespace TLDDejank
{
    /// <summary>
    /// Block B — Catastrophic bugs, memory leaks, GC storms, and crashes in vanilla multiplayer.
    /// Safe when TLD-RevaMP is installed (RevaMP bypasses these vanilla MP paths).
    /// </summary>
    public static class VanillaMpFixes
    {
        // B1: syncScript.RecTank() — POI branch omitted `int poigenid` (4-byte offset corruption -> OOM)
        // and discarded every deserialized value with `out var _`.
        [HarmonyPatch(typeof(syncScript), nameof(syncScript.RecTank))]
        public static class RecTankPoiFixPatch
        {
            public static bool Prefix(byte[] _bytes)
            {
                if (!DejankConfig.FixRecTankCrash.Value)
                    return true;

                if (_bytes == null || _bytes.Length < 2)
                    return false;

                DataByteConverterScript.Receive<bool>(_bytes, out bool isPoi);
                if (!isPoi)
                    return true; // Let vanilla handle normal item tank sync

                DataByteConverterScript.Receive<bool, int, Vector3d, int, int[], float[]>(
                    _bytes, out _, out int poigenid, out Vector3d poiid, out int tankid,
                    out int[] types, out float[] amounts);

                if (types == null || amounts == null || types.Length != amounts.Length)
                    return false;

                var mainMap = menuhandler.s != null ? menuhandler.s.currentMainMap : null;
                if (mainMap == null || mainMap.poiGens == null || poigenid < 0 || poigenid >= mainMap.poiGens.Count)
                    return false;

                var poiGen = mainMap.poiGens[poigenid];
                Vector3d chunkPos = mainscript.GetChunkPos(poiid, poiGen.chunkSize);
                if (!poiGen.chunks.TryGetValue(chunkPos, out var chunk))
                    return false;
                if (!chunk.pois.TryGetValue(poiid, out var poi) || poi.pobj == null || poi.pobj.tanks == null)
                    return false;
                if (tankid < 0 || tankid >= poi.pobj.tanks.Count)
                    return false;

                var tank = poi.pobj.tanks[tankid];
                if (tank == null || tank.F == null)
                    return false;

                tank.F.fluids.Clear();
                for (int i = 0; i < types.Length; i++)
                {
                    if (!float.IsNaN(amounts[i]) && amounts[i] > 0f)
                    {
                        tank.F.fluids.Add(new mainscript.fluid
                        {
                            type = (mainscript.fluidenum)types[i],
                            amount = amounts[i]
                        });
                    }
                }
                return false;
            }
        }

        // B2: DataByteConverterScript.GetBytes(params object[]) — copy-paste bug casts Vector2Int to Vector3Int
        // in both array-element and scalar branches -> guaranteed InvalidCastException.
        [HarmonyPatch(typeof(DataByteConverterScript), nameof(DataByteConverterScript.GetBytes))]
        public static class DataByteConverterVector2IntPatch
        {
            private static readonly MethodInfo Vec3IntGetX = AccessTools.PropertyGetter(typeof(Vector3Int), nameof(Vector3Int.x));
            private static readonly MethodInfo Vec3IntGetY = AccessTools.PropertyGetter(typeof(Vector3Int), nameof(Vector3Int.y));
            private static readonly MethodInfo Vec2IntGetX = AccessTools.PropertyGetter(typeof(Vector2Int), nameof(Vector2Int.x));
            private static readonly MethodInfo Vec2IntGetY = AccessTools.PropertyGetter(typeof(Vector2Int), nameof(Vector2Int.y));

            public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
            {
                if (!DejankConfig.FixDataByteConverter.Value)
                    return instructions;

                var list = new List<CodeInstruction>(instructions);
                bool inVec2Branch = false;

                for (int i = 0; i < list.Count; i++)
                {
                    var ins = list[i];

                    // Detect `isinst Vector2Int`
                    if (ins.opcode == OpCodes.Isinst && Equals(ins.operand, typeof(Vector2Int)))
                    {
                        inVec2Branch = true;
                        continue;
                    }

                    if (inVec2Branch)
                    {
                        // Stop once we reach the next type check (`isinst kickType` or another `isinst`)
                        if (ins.opcode == OpCodes.Isinst)
                        {
                            inVec2Branch = false;
                            continue;
                        }

                        if (ins.opcode == OpCodes.Unbox_Any && Equals(ins.operand, typeof(Vector3Int)))
                        {
                            ins.operand = typeof(Vector2Int);
                        }
                        else if (ins.Calls(Vec3IntGetX))
                        {
                            ins.operand = Vec2IntGetX;
                        }
                        else if (ins.Calls(Vec3IntGetY))
                        {
                            ins.operand = Vec2IntGetY;
                        }
                    }
                }

                return list;
            }
        }

        // B3a: Destroy leaked AudioClip when voiceAudioSources expire while connected
        [HarmonyPatch(typeof(SteamP2PNetworkingUnderTheHoodScript), nameof(SteamP2PNetworkingUnderTheHoodScript.Upd))]
        public static class VoiceAudioClipLeakPatch
        {
            public static void Postfix()
            {
                // Handled in Prefix when disconnected; when connected, destroy clips slightly before or as vanilla destroys obj.
                // Vanilla destroys obj when GetTime() > destroyTime, so we clean clips on any soon-to-expire entries in Prefix instead.
            }

            public static void Prefix()
            {
                if (!DejankConfig.FixVoiceLeaksAndLipsync.Value)
                    return;
                if (!SteamP2PNetworkingUnderTheHoodScript.IsConnected())
                    return;

                var list = networkingScript.s != null ? networkingScript.s.voiceAudioSources : null;
                if (list == null || list.Count == 0)
                    return;

                float now = SteamP2PNetworkingUnderTheHoodScript.GetTime();
                for (int i = 0; i < list.Count; i++)
                {
                    var entry = list[i];
                    if (entry != null && now > entry.destroyTime && entry.obj != null)
                    {
                        AudioSource src = entry.obj.GetComponent<AudioSource>();
                        if (src != null && src.clip != null)
                        {
                            UnityEngine.Object.Destroy(src.clip);
                            src.clip = null;
                        }
                    }
                }
            }
        }

        // B3b: mpplayerscript.Upd() — replaces 32 KB/frame `new float[clip.samples]` + broken GetOutputData
        // with a static cached 64-sample RMS buffer (zero allocations).
        [HarmonyPatch(typeof(mpplayerscript), nameof(mpplayerscript.Upd))]
        public static class MpPlayerLipsyncAllocPatch
        {
            private static readonly float[] SampleBuf = new float[64];

            public static bool Prefix(mpplayerscript __instance)
            {
                if (!DejankConfig.FixVoiceLeaksAndLipsync.Value)
                    return true;

                var speak = __instance.currentSpeak;
                if (speak != null && speak.clip != null && speak.isPlaying && speak.time >= 0f && speak.time < speak.clip.length)
                {
                    speak.GetOutputData(SampleBuf, 0);
                    float rms = DejankMath.ComputeRms(SampleBuf, SampleBuf.Length);
                    __instance.lipTarget = Mathf.InverseLerp(__instance.lipMin, __instance.lipMax, rms);
                }
                else
                {
                    __instance.lipTarget = 0f;
                }

                __instance.lipCurrent = Mathf.Lerp(__instance.lipCurrent, __instance.lipTarget, Time.deltaTime * __instance.lipSpeed);
                if (__instance.lipT != null && __instance.lipC != null && __instance.lipO != null)
                {
                    __instance.lipT.SetPositionAndRotation(
                        Vector3.Lerp(__instance.lipC.position, __instance.lipO.position, __instance.lipCurrent),
                        Quaternion.Lerp(__instance.lipC.rotation, __instance.lipO.rotation, __instance.lipCurrent));
                    __instance.lipT.localScale = Vector3.Lerp(__instance.lipC.localScale, __instance.lipO.localScale, __instance.lipCurrent);
                }

                if (kaposztaleves.s != null && kaposztaleves.s.settings.bacon)
                {
                    deguScript.Line(__instance.transform.position + Vector3.up * 10f,
                        __instance.transform.position + Vector3.up * 8000f, Color.red, 7f);
                }
                return false;
            }
        }

        // B3c: networkingScript.SendType() — send voice & ping packets unreliable instead of head-of-line blocking reliable
        [HarmonyPatch(typeof(networkingScript), nameof(networkingScript.SendType))]
        public static class VoiceAndPingUnreliablePatch
        {
            public static void Postfix(msgType _type, ref EP2PSend __result)
            {
                if (!DejankConfig.FixVoiceLeaksAndLipsync.Value)
                    return;

                if (_type == msgType.voiceChat || _type == msgType.ping || _type == msgType.pingBack)
                {
                    __result = EP2PSend.k_EP2PSendUnreliableNoDelay;
                }
            }
        }

        // B4: syncScript.RecAskStartStuff() — deduplicates items (removes redundant GetComponentsInChildren)
        // and spreads SyncAll() across frames in a coroutine instead of overflowing Steam's P2P buffer in 1 frame.
        [HarmonyPatch(typeof(syncScript), nameof(syncScript.RecAskStartStuff))]
        public static class RecAskStartStuffSpreadPatch
        {
            private const int ItemsPerFrame = 25;

            public static bool Prefix(syncScript __instance, CSteamID _sender)
            {
                if (!DejankConfig.FixStartSyncDoubleDump.Value)
                    return true;

                __instance.StartCoroutine(SpreadStartSync(_sender));
                return false;
            }

            private static IEnumerator SpreadStartSync(CSteamID sender)
            {
                syncScript.SetSendUnusualToOneReliable(sender);
                if (menuhandler.s != null)
                    menuhandler.s.SyncAll();
                syncScript.ResetSendUnusual();

                var dict = savedatascript.s != null ? savedatascript.s.items : null;
                if (dict == null || dict.Count == 0)
                    yield break;

                var snapshot = new List<uint>(dict.Count);
                foreach (uint key in dict.Keys)
                    snapshot.Add(key);

                int sent = 0;
                for (int i = 0; i < snapshot.Count; i++)
                {
                    if (!syncScript.IsConnected())
                        yield break;

                    if (dict.TryGetValue(snapshot[i], out tosaveitemscript item) && item != null)
                    {
                        syncScript.SetSendUnusualToOneReliable(sender);
                        item.SyncAll();
                        syncScript.ResetSendUnusual();
                        sent++;
                    }

                    if (sent >= ItemsPerFrame)
                    {
                        sent = 0;
                        yield return null;
                    }
                }
            }
        }

        // B5a: syncScript.SendSound / RecSound — convert through GlobalFromUnityPos / UnityPosFromGlobal
        [HarmonyPatch(typeof(syncScript), nameof(syncScript.SendSound))]
        public static class SendSoundFloatingOriginPatch
        {
            public static bool Prefix(Vector3 _pos, soundenum _soundenum, int _clip, float _volume, float _pitch, int _priority)
            {
                if (!DejankConfig.FixSoundOriginAndParseGuards.Value)
                    return true;

                Vector3d globalPos = mainscript.GlobalFromUnityPos(_pos);
                SteamP2PNetworkingUnderTheHoodScript.Send(msgType.soundplay, globalPos, (int)_soundenum, _clip, _volume, _pitch, _priority);
                return false;
            }
        }

        [HarmonyPatch(typeof(syncScript), nameof(syncScript.RecSound))]
        public static class RecSoundFloatingOriginPatch
        {
            public static bool Prefix(byte[] _bytes)
            {
                if (!DejankConfig.FixSoundOriginAndParseGuards.Value)
                    return true;

                if (_bytes == null || _bytes.Length < 41)
                    return false;

                DataByteConverterScript.Receive<Vector3d, int, int, float, float, int>(
                    _bytes, out Vector3d globalPos, out int soundEnum, out int clip,
                    out float volume, out float pitch, out int priority);

                Vector3 unityPos = mainscript.UnityPosFromGlobal(globalPos);
                soundMainScript.s.PlaySound(unityPos, (soundenum)soundEnum, clip, volume, pitch, priority);
                return false;
            }
        }

        // B5b: Guard unchecked int.Parse calls in SteamP2PMenuHandlerScript & syncScript
        [HarmonyPatch(typeof(SteamP2PMenuHandlerScript), nameof(SteamP2PMenuHandlerScript.APressedCreate))]
        public static class SafeParseCreateLobbyPatch
        {
            public static bool Prefix(SteamP2PMenuHandlerScript __instance)
            {
                if (!DejankConfig.FixSoundOriginAndParseGuards.Value)
                    return true;

                __instance.PressedAnything();
                int maxPlayers = DejankMath.SafeParseInt(__instance.IFMaxPlayers != null ? __instance.IFMaxPlayers.text : null, 4, 2, 250);
                SteamMatchmaking.CreateLobby(ELobbyType.k_ELobbyTypePublic, maxPlayers);
                return false;
            }
        }

        [HarmonyPatch(typeof(SteamP2PMenuHandlerScript), nameof(SteamP2PMenuHandlerScript.AChangedMaxPlayers))]
        public static class SafeParseMaxPlayersPatch
        {
            public static bool Prefix(SteamP2PMenuHandlerScript __instance)
            {
                if (!DejankConfig.FixSoundOriginAndParseGuards.Value)
                    return true;

                __instance.ChangedAnything();
                int maxPlayers = DejankMath.SafeParseInt(__instance.IFMaxPlayers != null ? __instance.IFMaxPlayers.text : null, 4, 2, 250);
                if (__instance.IFMaxPlayers != null)
                    __instance.IFMaxPlayers.SetTextWithoutNotify(maxPlayers.ToString());
                if (SteamP2PNetworkingUnderTheHoodScript.IsHost())
                {
                    SteamMatchmaking.SetLobbyMemberLimit(networkingScript.s.hood.ConnectedLobbyID, maxPlayers);
                }
                return false;
            }
        }

        [HarmonyPatch(typeof(SteamP2PMenuHandlerScript), nameof(SteamP2PMenuHandlerScript.GetSpawnType))]
        public static class SafeParseSpawnTypePatch
        {
            public static bool Prefix(ref SteamP2PMenuHandlerScript.startSpawnType __result)
            {
                if (!DejankConfig.FixSoundOriginAndParseGuards.Value)
                    return true;

                string raw = SteamMatchmaking.GetLobbyData(networkingScript.s.hood.ConnectedLobbyID, "spawntype");
                __result = (SteamP2PMenuHandlerScript.startSpawnType)DejankMath.SafeParseInt(raw, 0, 0, 10);
                return false;
            }
        }

        [HarmonyPatch(typeof(syncScript), nameof(syncScript.GetPhysicsLock))]
        public static class SafeParsePhysicsLockPatch
        {
            public static bool Prefix(ref int __result)
            {
                if (!DejankConfig.FixSoundOriginAndParseGuards.Value)
                    return true;

                string raw = SteamMatchmaking.GetLobbyData(networkingScript.s.hood.ConnectedLobbyID, "physicslock");
                __result = DejankMath.SafeParseInt(raw, 0, 0, 10);
                return false;
            }
        }

        // B5c: SteamP2PNetworkingUnderTheHoodScript.ReadMessage() — guard 0-byte packets and cap packets/frame
        [HarmonyPatch(typeof(SteamP2PNetworkingUnderTheHoodScript), nameof(SteamP2PNetworkingUnderTheHoodScript.ReadMessage))]
        public static class SafeReadMessagePatch
        {
            private const int MaxPacketsPerFrame = 256;
            private const uint MaxPacketBytes = 1024 * 1024; // 1 MB sanity cap

            public static bool Prefix(SteamP2PNetworkingUnderTheHoodScript __instance)
            {
                if (!DejankConfig.FixSoundOriginAndParseGuards.Value)
                    return true;

                int count = 0;
                while (count < MaxPacketsPerFrame && SteamNetworking.IsP2PPacketAvailable(out uint pcubMsgSize))
                {
                    count++;
                    if (pcubMsgSize == 0 || pcubMsgSize > MaxPacketBytes)
                    {
                        byte[] discard = new byte[pcubMsgSize > MaxPacketBytes ? MaxPacketBytes : 1];
                        SteamNetworking.ReadP2PPacket(discard, (uint)discard.Length, out _, out _);
                        continue;
                    }

                    __instance.dataIn += (int)pcubMsgSize;
                    byte[] array = new byte[pcubMsgSize];
                    if (SteamNetworking.ReadP2PPacket(array, pcubMsgSize, out uint bytesRead, out CSteamID psteamIDRemote) && bytesRead > 0)
                    {
                        msgType mtype = (msgType)array[0];
                        if (SteamP2PNetworkingUnderTheHoodScript.Expected(psteamIDRemote, mtype))
                        {
                            networkingScript.s.ProcessMessage(psteamIDRemote, array, mtype);
                        }
                        else if (__instance.debugRecMessages >= 1)
                        {
                            networkingScript.DebugLog(
                                "Unexpected Message From: " + SteamFriends.GetFriendPersonaName(psteamIDRemote) +
                                " Type: " + mtype + " , Length: " + array.Length);
                        }
                    }
                }
                return false;
            }
        }

        // B5d: networkingScript.DebugLog() — bounded ring buffer instead of unbounded string concatenation
        [HarmonyPatch(typeof(networkingScript), nameof(networkingScript.DebugLog))]
        public static class BoundedDebugConsolePatch
        {
            private static readonly DejankMath.ConsoleRingBuffer Ring = new DejankMath.ConsoleRingBuffer(DejankMath.DefaultConsoleMaxLines);

            public static bool Prefix(string _msg)
            {
                if (!DejankConfig.FixSoundOriginAndParseGuards.Value)
                    return true;

                Debug.Log(_msg);
                var menu = networkingScript.Menu();
                if (menu == null)
                    return false;

                Ring.Append(SteamP2PNetworkingUnderTheHoodScript.GetTimeString() + ": " + _msg);
                if (menu.console != null)
                    menu.console.text = Ring.BuildText();
                menu.StartCoroutine(menu.DoChatDownScroll());
                menu.newMessage = true;
                menu.NewTime();
                return false;
            }
        }
    }
}
