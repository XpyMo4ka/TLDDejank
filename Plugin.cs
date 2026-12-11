using System;
using BepInEx;
using BepInEx.Logging;
using HarmonyLib;

namespace TLDDejank
{
    [BepInPlugin(PluginGuid, PluginName, PluginVersion)]
    [BepInDependency("tldrevamp.core", BepInDependency.DependencyFlags.SoftDependency)]
    public class Plugin : BaseUnityPlugin
    {
        public const string PluginGuid = "tlddejank.fixes";
        public const string PluginName = "TLDDejank";
        public const string PluginVersion = "1.1.2";

        public static ManualLogSource Log;
        public static Harmony HarmonyInstance;
        public static bool HasRevaMP { get; private set; }

        private void Awake()
        {
            Log = Logger;
            DejankConfig.Bind(Config);
            HasRevaMP = AccessTools.TypeByName("TLDRevamp.Net.Mp") != null;

            HarmonyInstance = new Harmony(PluginGuid);

            int applied = 0;
            applied += TryPatch(typeof(NetcodeFixes), "Block A (Always-Active Netcode)");
            applied += TryPatch(typeof(VanillaMpFixes), "Block B (Vanilla Multiplayer)");
            applied += TryPatch(typeof(VehicleAndPhysicsFixes), "Block C1-C6 (Vehicle & Physics)");
            applied += TryPatch(typeof(GameplayAndLeakFixes), "Block C7-C9,C13,C15 (Gameplay & Leaks)");
            applied += TryPatch(typeof(PerformanceFixes), "Block C10-C12,C14 (Performance & GC)");

            if (HasRevaMP)
            {
                try
                {
                    int dCount = RevaMpNetcodeFixes.Apply(HarmonyInstance);
                    Log.LogInfo($"  [OK] Block D (TLD-RevaMP Netcode): {dCount} patches/tweaks");
                    applied++;
                }
                catch (Exception ex)
                {
                    Log.LogError($"  [FAIL] Block D (TLD-RevaMP Netcode): {ex}");
                }
            }

            Log.LogInfo($"{PluginName} v{PluginVersion} initialized ({applied} patch groups active, RevaMP detected: {HasRevaMP}).");
        }

        private static int TryPatch(Type patchContainer, string label)
        {
            try
            {
                int count = 0;
                foreach (Type nested in patchContainer.GetNestedTypes(AccessTools.all))
                {
                    if (nested.GetCustomAttributes(typeof(HarmonyPatch), inherit: false).Length > 0)
                    {
                        HarmonyInstance.CreateClassProcessor(nested).Patch();
                        count++;
                    }
                }
                Log.LogInfo($"  [OK] {label}: {count} patches");
                return 1;
            }
            catch (Exception ex)
            {
                Log.LogError($"  [FAIL] {label}: {ex}");
                return 0;
            }
        }
    }
}
