using BepInEx.Configuration;

namespace TLDDejank
{
    public static class DejankConfig
    {
        // Block A — Vanilla netcode still running in SP & with TLD-RevaMP
        public static ConfigEntry<bool> FixSyncStuffLoop;
        public static ConfigEntry<bool> FixSteamMenuIdleRefresh;
        public static ConfigEntry<bool> FixVoiceMicHijack;

        // Block B — Vanilla MP catastrophic bugs & leaks
        public static ConfigEntry<bool> FixRecTankCrash;
        public static ConfigEntry<bool> FixDataByteConverter;
        public static ConfigEntry<bool> FixVoiceLeaksAndLipsync;
        public static ConfigEntry<bool> FixStartSyncDoubleDump;
        public static ConfigEntry<bool> FixSoundOriginAndParseGuards;

        // Block C — Engine, vehicle, physics, leaks, and gameplay blunders
        public static ConfigEntry<bool> FixCarThrottleRedundantLoops;
        public static ConfigEntry<bool> FixFluidMixtureMath;
        public static ConfigEntry<bool> FixBikeBalancePid;
        public static ConfigEntry<bool> FixCarDamageBloodNre;
        public static ConfigEntry<bool> FixCarAutoShiftSpeedSquared;
        public static ConfigEntry<bool> FixEngineAndRadiatorFan;
        public static ConfigEntry<bool> FixMetalDetectorSort;
        public static ConfigEntry<bool> FixWeatherTempAndClouds;
        public static ConfigEntry<bool> FixScreenshotAndMaterialLeaks;
        public static ConfigEntry<bool> FixPickupableInteriorCheck;
        public static ConfigEntry<bool> FixInteriorAudioAndSens2;
        public static ConfigEntry<bool> FixMirrorsSortAndFarClip;
        public static ConfigEntry<bool> FixRadioMaterialAndStations;
        public static ConfigEntry<bool> FixAttachableScanAlloc;
        public static ConfigEntry<bool> FixMiscBlunders;
        public static ConfigEntry<bool> FixSmallObjectThrowVelocity;

        // Block D — TLD-RevaMP multiplayer netcode optimizations
        public static ConfigEntry<bool> RevaMpDisableDebugTelemetry;
        public static ConfigEntry<bool> RevaMpCacheHotGetComponents;
        public static ConfigEntry<float> RevaMpCopyFarShadowsDist;

        public static void Bind(ConfigFile cfg)
        {
            const string secA = "A. Netcode (Always Active - SP & RevaMP)";
            FixSyncStuffLoop = cfg.Bind(secA, "A1_FixSyncStuffLoop", true,
                "Fix missing 'continue;' in syncScript.SyncStuff() that runs an O(N^2) loop over all world items even when disconnected.");
            FixSteamMenuIdleRefresh = cfg.Bind(secA, "A2_FixSteamMenuIdleRefresh", true,
                "Skip redundant SetActive/TMP string updates in SteamP2PMenuHandlerScript.UpdateRefresh() when menu is closed and disconnected.");
            FixVoiceMicHijack = cfg.Bind(secA, "A3_FixVoiceMicHijack", true,
                "Prevent SteamP2PNetworkingUnderTheHoodScript.Upd() from hijacking Microphone.devices and allocating UpdDataText() strings while disconnected.");

            const string secB = "B. Vanilla Multiplayer Fixes";
            FixRecTankCrash = cfg.Bind(secB, "B1_FixRecTankCrash", true,
                "Fix 4-byte deserialization offset bug and discarded outputs in syncScript.RecTank() for POI tanks.");
            FixDataByteConverter = cfg.Bind(secB, "B2_FixDataByteConverter", true,
                "Fix Vector2Int->Vector3Int InvalidCastException and string[] Activator.CreateInstance crash in DataByteConverterScript.");
            FixVoiceLeaksAndLipsync = cfg.Bind(secB, "B3_FixVoiceLeaksAndLipsync", true,
                "Destroy leaked voice AudioClips, replace 32KB/frame mpplayerscript lip-sync allocation with cached RMS, and use unreliable P2P for voice.");
            FixStartSyncDoubleDump = cfg.Bind(secB, "B4_FixStartSyncDoubleDump", true,
                "Fix RecAskStartStuff() dumping every world item twice in a single frame by deduplicating and spreading over frames.");
            FixSoundOriginAndParseGuards = cfg.Bind(secB, "B5_FixSoundOriginAndParseGuards", true,
                "Use global Vector3d in SendSound/RecSound, guard unchecked int.Parse calls, guard 0-byte P2P packets, and cap debug console length.");

            const string secC = "C. Engine, Vehicle, Memory & Gameplay Fixes";
            FixCarThrottleRedundantLoops = cfg.Bind(secC, "C1_FixCarThrottleRedundantLoops", true,
                "Fix carscript.Throttle() calling SetWheel() once per driven wheel (40 foreach loops/frame on 4WD) and cache DrivenWheelsNum().");
            FixFluidMixtureMath = cfg.Bind(secC, "C2_FixFluidMixtureMath", true,
                "Snapshot total fluid amount before mutating in ChangeWithoutMix/pour and guard 0/0 NaN in GetPercent().");
            FixBikeBalancePid = cfg.Bind(secC, "C3_FixBikeBalancePid", true,
                "Make carscript.Balance() framerate-independent and clamp/reset BalanceIntegral to stop motorcycle physics explosions.");
            FixCarDamageBloodNre = cfg.Bind(secC, "C4_FixCarDamageBloodNre", true,
                "Guard blood.ON null dereference in carscript.DamageStuff() on vehicles without a windshield blood trigger.");
            FixCarAutoShiftSpeedSquared = cfg.Bind(secC, "C5_FixCarAutoShiftSpeedSquared", true,
                "Fix carscript.AutoShift() computing v_fwd * |v| (speed squared) instead of signed forward speed.");
            FixEngineAndRadiatorFan = cfg.Bind(secC, "C6_FixEngineAndRadiatorFan", true,
                "Fix framerate-dependent pulley spin and late T!=null check in enginescript.Upd(), and apply radiator fan airflow in hysteresis band.");
            FixMetalDetectorSort = cfg.Bind(secC, "C7_FixMetalDetectorSort", true,
                "Sort RaycastNonAlloc hits in-place in metalDetectorScript.Scan() instead of discarding hits.OrderBy(...).");
            FixWeatherTempAndClouds = cfg.Bind(secC, "C8_FixWeatherTempAndClouds", true,
                "Fix afternoon cooldown typo (9f -> 0.9f) in napszakvaltakozas.FixedUpdate() and smooth CloudPerlin wrap in single-player.");
            FixScreenshotAndMaterialLeaks = cfg.Bind(secC, "C9_FixScreenshotAndMaterialLeaks", true,
                "Reuse pause screenshot Texture2D/Sprite, release RenderTexture bindings, and destroy leaked Materials/RenderTextures on mirrors, headlights, and fluid graphics.");
            FixPickupableInteriorCheck = cfg.Bind(secC, "C10_FixPickupableInteriorCheck", true,
                "Replace allocating Physics.OverlapSphere with staggered zero-alloc Physics.CheckSphere in pickupable.FixedUpdate().");
            FixInteriorAudioAndSens2 = cfg.Bind(secC, "C11_FixInteriorAudioAndSens2", true,
                "Eliminate per-frame float[]/GetComponent churn in fpscontroller.SetOutSideAudio() and OverlapSphere allocations in sens2.FixedUpdate().");
            FixMirrorsSortAndFarClip = cfg.Bind(secC, "C12_FixMirrorsSortAndFarClip", true,
                "Replace per-frame LINQ .OrderBy().ToList() in MirrorsUpdate/MoveReflectionCam with in-place sort and set farClipPlane before Render().");
            FixRadioMaterialAndStations = cfg.Bind(secC, "C13_FixRadioMaterialAndStations", true,
                "Avoid per-frame .material churn on radioscript.Update() and fix missing 2nd-closest station branch + empty-list guard in SetRadio().");
            FixAttachableScanAlloc = cfg.Bind(secC, "C14_FixAttachableScanAlloc", true,
                "Replace OverlapSphere + LINQ .OrderBy().ToArray() in attachablescript.Scan() with zero-alloc O(N) nearest-slot scan.");
            FixMiscBlunders = cfg.Bind(secC, "C15_FixMiscBlunders", true,
                "Fix explosionscript.Explode() ignoring computed power, tankscript.OnDestroy() null guard, and AirPlaneSpawnScript.Upd() spawning at world origin.");
            FixSmallObjectThrowVelocity = cfg.Bind(secC, "C16_FixSmallObjectThrowVelocity", true,
                "Clamp minimum effective mass (0.75 kg) and max throw speed (28 m/s) in pickupable.Drop() so tossing small items cannot launch them at 900+ km/h and kill players.");

            const string secD = "D. TLD-RevaMP Netcode Optimizations";
            RevaMpDisableDebugTelemetry = cfg.Bind(secD, "D1_DisableDebugTelemetry", true,
                "Disable TLD-RevaMP background debug-only PoiCensusTick (5s O(N^2) building scan) and AnomalyWatch car census.");
            RevaMpCacheHotGetComponents = cfg.Bind(secD, "D2_CacheHotGetComponents", true,
                "Cache GetComponent<Rigidbody>() in 20Hz Entities.TickOwnedState and GetComponent<BodyContactRelay>() in BodyNearTick.");
            RevaMpCopyFarShadowsDist = cfg.Bind(secD, "D3_CopyFarShadowsDistance", 45f,
                new ConfigDescription("Disable shadows on remote players' car copies beyond this distance in metres (0 = disabled).", new AcceptableValueRange<float>(0f, 200f)));
        }
    }
}
