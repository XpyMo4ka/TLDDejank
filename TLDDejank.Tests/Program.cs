using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;
using TLDDejank;

namespace TLDDejank.Tests
{
    internal static class Program
    {
        private static readonly string GameDir = FindGameDir();
        private static readonly string AssemblyCSharpPath = Path.Combine(GameDir, "TheLongDrive_Data", "Managed", "Assembly-CSharp.dll");
        private static readonly string ModDllPath = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "bin", "Release", "net472", "TLDDejank.dll"));

        private static string FindGameDir()
        {
            string env = Environment.GetEnvironmentVariable("TLD_DIR");
            if (!string.IsNullOrWhiteSpace(env) && Directory.Exists(env)) return env;
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null)
            {
                if (File.Exists(Path.Combine(dir.FullName, "TheLongDrive_Data", "Managed", "Assembly-CSharp.dll")))
                    return dir.FullName;
                dir = dir.Parent;
            }
            string[] candidates =
            {
                @"C:\Program Files (x86)\Steam\steamapps\common\The Long Drive",
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share", "Steam", "steamapps", "common", "The Long Drive")
            };
            return candidates.FirstOrDefault(Directory.Exists) ?? candidates[0];
        }

        private static int _passed;
        private static int _failed;

        private static int Main()
        {
            Console.WriteLine("=== TLDDejank Automated Unit & Harmony/IL Verification Suite ===");

            // 1. Pure math & logic unit tests
            Run("SafeFluidPercent handles 0/0 without NaN", TestSafeFluidPercent);
            Run("ApplyProportionalDelta conserves volume and 50/50 ratio", TestFluidConservation);
            Run("ComputeUpdateTorqueScale normalizes 30/60/120 FPS", TestTorqueScale);
            Run("ClampIntegral guards NaN/Inf and bounds windup", TestClampIntegral);
            Run("FindTwoClosestStations finds 2nd closest when best is index 0", TestRadioStations);
            Run("InsertionSortByKey sorts unsorted raycast distances in-place", TestInsertionSort);
            Run("UpdateRadiatorFanState preserves ON state in hysteresis band", TestRadiatorHysteresis);
            Run("StaggerInterval spreads objects deterministically", TestStaggerInterval);
            Run("SafeParseInt handles empty/garbage/out-of-range inputs", TestSafeParseInt);
            Run("ComputeRms computes exact RMS amplitude", TestComputeRms);
            Run("ConsoleRingBuffer bounds line count and preserves FIFO order", TestConsoleRingBuffer);
            Run("ComputeSafeThrowDeltaSpeed clamps tiny-mass throw spikes", TestSafeThrowDeltaSpeed);

            // 2. Mono.Cecil verification against Assembly-CSharp.dll and compiled TLDDejank.dll
            Run("All [HarmonyPatch] targets exist in Assembly-CSharp.dll", TestAllHarmonyTargetsExist);
            Run("IL Transpiler pattern: DataByteConverterScript.GetBytes Vector2Int bug", TestIlDataByteConverter);
            Run("IL Transpiler pattern: carscript.DamageStuff blood.ON NRE", TestIlCarDamageBlood);
            Run("IL Transpiler pattern: carscript.AutoShift speed-squared bug", TestIlAutoShift);
            Run("IL Transpiler pattern: enginescript.Upd Transform.Rotate", TestIlEngineUpdRotate);
            Run("IL Transpiler pattern: napszakvaltakozas.FixedUpdate 0.7f -> 9f typo", TestIlWeatherTempTypo);
            Run("IL Transpiler pattern: radioscript.Update set_material", TestIlRadioMaterial);
            Run("IL Transpiler pattern: metalDetectorScript.Scan discarded OrderBy", TestIlMetalDetectorOrderBy);
            Run("IL Transpiler pattern: explosionscript.Explode explosionForce + explosionForce", TestIlExplosionForce);
            Run("Block D (TLD-RevaMP) targets & IL GetComponent patterns exist", TestRevaMpBlockDTargets);

            Console.WriteLine($"\nResult: {_passed} passed, {_failed} failed.");
            return _failed == 0 ? 0 : 1;
        }

        private static void Run(string name, Action test)
        {
            try
            {
                test();
                _passed++;
                Console.WriteLine($"  [PASS] {name}");
            }
            catch (Exception ex)
            {
                _failed++;
                Console.WriteLine($"  [FAIL] {name}: {ex.Message}");
            }
        }

        private static void Assert(bool condition, string message)
        {
            if (!condition) throw new Exception(message);
        }

        private static void AssertNear(float actual, float expected, float eps, string label)
        {
            if (float.IsNaN(actual) || Math.Abs(actual - expected) > eps)
                throw new Exception($"{label}: expected {expected} +/- {eps}, got {actual}");
        }

        // --- Unit Tests ---

        private static void TestSafeFluidPercent()
        {
            AssertNear(DejankMath.SafeFluidPercent(0f, 0f), 0f, 1e-6f, "0/0");
            AssertNear(DejankMath.SafeFluidPercent(float.NaN, 10f), 0f, 1e-6f, "NaN num");
            AssertNear(DejankMath.SafeFluidPercent(5f, float.NaN), 0f, 1e-6f, "NaN den");
            AssertNear(DejankMath.SafeFluidPercent(5f, 10f), 0.5f, 1e-6f, "5/10");
            AssertNear(DejankMath.SafeFluidPercent(15f, 10f), 1f, 1e-6f, "clamped >1");
        }

        private static void TestFluidConservation()
        {
            float[] mix = { 10f, 10f };
            DejankMath.ApplyProportionalDelta(mix, 2, -2f);
            AssertNear(mix[0], 9f, 1e-5f, "fluid0");
            AssertNear(mix[1], 9f, 1e-5f, "fluid1");
            AssertNear(mix[0] + mix[1], 18f, 1e-5f, "total conserved");

            // 95/5 two-stroke mix
            float[] twoStroke = { 9.5f, 0.5f };
            DejankMath.ApplyProportionalDelta(twoStroke, 2, -1f);
            AssertNear(twoStroke[0] / (twoStroke[0] + twoStroke[1]), 0.95f, 1e-5f, "2-stroke ratio preserved");
        }

        private static void TestTorqueScale()
        {
            AssertNear(DejankMath.ComputeUpdateTorqueScale(1f / 50f, 0.02f), 1f, 1e-4f, "50fps");
            AssertNear(DejankMath.ComputeUpdateTorqueScale(1f / 100f, 0.02f), 0.5f, 1e-4f, "100fps");
            AssertNear(DejankMath.ComputeUpdateTorqueScale(1f / 25f, 0.02f), 2f, 1e-4f, "25fps");
            AssertNear(DejankMath.ComputeUpdateTorqueScale(1f, 0.02f), 4f, 1e-4f, "clamped max");
        }

        private static void TestClampIntegral()
        {
            AssertNear(DejankMath.ClampIntegral(float.NaN), 0f, 1e-6f, "NaN");
            AssertNear(DejankMath.ClampIntegral(float.PositiveInfinity), 0f, 1e-6f, "Inf");
            AssertNear(DejankMath.ClampIntegral(500f, 45f), 45f, 1e-6f, "max");
            AssertNear(DejankMath.ClampIntegral(-500f, 45f), -45f, 1e-6f, "min");
        }

        private static void TestRadioStations()
        {
            // Bug case in vanilla: best station is at index 0, so vanilla left secondIdx == -1!
            float[] freqs = { 100f, 102f, 105f };
            DejankMath.FindTwoClosestStations(freqs, freqs.Length, 100.2f,
                out int bestIdx, out float bestDist, out int secondIdx, out float secondDist);
            Assert(bestIdx == 0, $"expected bestIdx=0, got {bestIdx}");
            Assert(secondIdx == 1, $"expected secondIdx=1, got {secondIdx}");
            AssertNear(bestDist, 0.2f, 1e-5f, "bestDist");
            AssertNear(secondDist, 1.8f, 1e-5f, "secondDist");

            // Empty list
            DejankMath.FindTwoClosestStations(Array.Empty<float>(), 0, 100f,
                out int b2, out _, out int s2, out _);
            Assert(b2 == -1 && s2 == -1, "empty list should yield -1");
        }

        private static void TestInsertionSort()
        {
            float[] dists = { 5.5f, 1.2f, 9.0f, 2.3f, 0.4f, 99f };
            DejankMath.InsertionSortByKey(dists, 5, x => x);
            AssertNear(dists[0], 0.4f, 1e-6f, "idx0");
            AssertNear(dists[1], 1.2f, 1e-6f, "idx1");
            AssertNear(dists[2], 2.3f, 1e-6f, "idx2");
            AssertNear(dists[3], 5.5f, 1e-6f, "idx3");
            AssertNear(dists[4], 9.0f, 1e-6f, "idx4");
            AssertNear(dists[5], 99f, 1e-6f, "untouched tail");
        }

        private static void TestRadiatorHysteresis()
        {
            // Turns on above fanOnTemp (95)
            Assert(DejankMath.UpdateRadiatorFanState(false, 96f, 95f, 85f, false), "should turn on at 96");
            // Stays on in hysteresis band [85..95]
            Assert(DejankMath.UpdateRadiatorFanState(true, 90f, 95f, 85f, false), "should stay on at 90");
            // Stays off in band if previously off
            Assert(!DejankMath.UpdateRadiatorFanState(false, 90f, 95f, 85f, false), "should stay off at 90");
            // Turns off below fanOffTemp (85)
            Assert(!DejankMath.UpdateRadiatorFanState(true, 84f, 95f, 85f, false), "should turn off at 84");
        }

        private static void TestStaggerInterval()
        {
            float a = DejankMath.StaggerInterval(0, 10f);
            float b = DejankMath.StaggerInterval(63, 10f);
            AssertNear(a, 10f, 1e-5f, "bucket 0");
            AssertNear(b, 13.15f, 1e-5f, "bucket 63");
        }

        private static void TestSafeParseInt()
        {
            Assert(DejankMath.SafeParseInt("", 4, 2, 250) == 4, "empty -> fallback");
            Assert(DejankMath.SafeParseInt("abc", 4, 2, 250) == 4, "garbage -> fallback");
            Assert(DejankMath.SafeParseInt("1", 4, 2, 250) == 2, "clamp min");
            Assert(DejankMath.SafeParseInt("999", 4, 2, 250) == 250, "clamp max");
            Assert(DejankMath.SafeParseInt(" 16 ", 4, 2, 250) == 16, "valid trimmed");
        }

        private static void TestComputeRms()
        {
            float[] buf = { 0.5f, -0.5f, 0.5f, -0.5f };
            AssertNear(DejankMath.ComputeRms(buf, buf.Length), 0.5f, 1e-6f, "rms");
        }

        private static void TestConsoleRingBuffer()
        {
            var ring = new DejankMath.ConsoleRingBuffer(3);
            ring.Append("L1");
            ring.Append("L2");
            ring.Append("L3");
            ring.Append("L4");
            Assert(ring.Count == 3, "count capped at 3");
            Assert(ring.BuildText() == "L2\nL3\nL4", $"unexpected text: {ring.BuildText()}");
        }

        private static void TestSafeThrowDeltaSpeed()
        {
            // Tiny 0.05 kg item with huge throwForce would be 2000*0.02/0.05 = 800 m/s in vanilla; must clamp to 28 m/s
            float tiny = DejankMath.ComputeSafeThrowDeltaSpeed(2000f, 0.02f, 0.05f);
            AssertNear(tiny, 28f, 1e-4f, "tiny item clamped to 28 m/s");
            // Normal 5 kg item with moderate force: 500*0.02/5 = 2 m/s unchanged
            float normal = DejankMath.ComputeSafeThrowDeltaSpeed(500f, 0.02f, 5f);
            AssertNear(normal, 2f, 1e-4f, "normal item unchanged");
            // Zero/NaN mass uses floor (0.75 kg)
            float zeroMass = DejankMath.ComputeSafeThrowDeltaSpeed(75f, 0.02f, 0f);
            AssertNear(zeroMass, 2f, 1e-4f, "zero mass uses 0.75 kg floor");
        }

        // --- Mono.Cecil Verification ---

        private static AssemblyDefinition LoadAsm(string path)
        {
            Assert(File.Exists(path), $"Assembly not found: {path}");
            var resolver = new DefaultAssemblyResolver();
            resolver.AddSearchDirectory(Path.GetDirectoryName(AssemblyCSharpPath));
            resolver.AddSearchDirectory(GameDir + @"\BepInEx\core");
            return AssemblyDefinition.ReadAssembly(path, new ReaderParameters { AssemblyResolver = resolver });
        }

        private static TypeDefinition FindType(AssemblyDefinition asm, string fullName)
        {
            // Support nested types with '+' or '/'
            string cecilName = fullName.Replace('+', '/');
            foreach (var t in asm.MainModule.Types)
            {
                var found = FindTypeRecursive(t, cecilName);
                if (found != null) return found;
            }
            return null;
        }

        private static TypeDefinition FindTypeRecursive(TypeDefinition t, string cecilFullName)
        {
            if (t.FullName == cecilFullName) return t;
            foreach (var nt in t.NestedTypes)
            {
                var f = FindTypeRecursive(nt, cecilFullName);
                if (f != null) return f;
            }
            return null;
        }

        private static void TestAllHarmonyTargetsExist()
        {
            using var gameAsm = LoadAsm(AssemblyCSharpPath);
            using var modAsm = LoadAsm(ModDllPath);

            int checkedPatches = 0;
            foreach (var type in modAsm.MainModule.Types)
            {
                foreach (var nested in type.NestedTypes)
                {
                    var patchAttrs = nested.CustomAttributes
                        .Where(a => a.AttributeType.FullName == "HarmonyLib.HarmonyPatch")
                        .ToList();
                    if (patchAttrs.Count == 0) continue;

                    foreach (var attr in patchAttrs)
                    {
                        TypeReference targetTypeRef = null;
                        string methodName = null;
                        TypeReference[] argTypes = null;

                        foreach (var arg in attr.ConstructorArguments)
                        {
                            if (arg.Type.FullName == "System.Type" && arg.Value is TypeReference tr)
                                targetTypeRef = tr;
                            else if (arg.Type.FullName == "System.String" && arg.Value is string s)
                                methodName = s;
                            else if (arg.Type.IsArray && arg.Value is CustomAttributeArgument[] arr)
                                argTypes = arr.Select(x => x.Value as TypeReference).ToArray();
                        }

                        Assert(targetTypeRef != null, $"{nested.FullName}: missing target Type in [HarmonyPatch]");
                        Assert(!string.IsNullOrEmpty(methodName), $"{nested.FullName}: missing method name in [HarmonyPatch]");

                        var targetType = FindType(gameAsm, targetTypeRef.FullName);
                        Assert(targetType != null, $"{nested.FullName}: target type '{targetTypeRef.FullName}' not found in Assembly-CSharp.dll");

                        var candidates = targetType.Methods.Where(m => m.Name == methodName).ToList();
                        Assert(candidates.Count > 0, $"{nested.FullName}: method '{targetType.FullName}.{methodName}' not found");

                        if (argTypes != null)
                        {
                            bool match = candidates.Any(m =>
                                m.Parameters.Count == argTypes.Length &&
                                Enumerable.Range(0, argTypes.Length).All(i =>
                                    m.Parameters[i].ParameterType.FullName == argTypes[i].FullName));
                            Assert(match, $"{nested.FullName}: overload '{targetType.FullName}.{methodName}({string.Join(", ", argTypes.Select(a => a.Name))})' not found");
                        }
                        else
                        {
                            Assert(candidates.Count == 1, $"{nested.FullName}: ambiguous overloads for '{targetType.FullName}.{methodName}' ({candidates.Count} found) — specify argument types!");
                        }

                        checkedPatches++;
                    }
                }
            }

            Assert(checkedPatches >= 25, $"Expected >= 25 Harmony patches, found {checkedPatches}");
            Console.WriteLine($"    Verified {checkedPatches} Harmony patch targets cleanly against Assembly-CSharp.dll");
        }

        private static MethodDefinition GetGameMethod(AssemblyDefinition asm, string typeName, string methodName)
        {
            var t = FindType(asm, typeName);
            Assert(t != null, $"Type {typeName} not found");
            var m = t.Methods.FirstOrDefault(x => x.Name == methodName);
            Assert(m != null, $"Method {typeName}.{methodName} not found");
            return m;
        }

        private static void TestIlDataByteConverter()
        {
            using var gameAsm = LoadAsm(AssemblyCSharpPath);
            var m = GetGameMethod(gameAsm, "GeneszSteamP2PBase.DataByteConverterScript", "GetBytes");
            var ins = m.Body.Instructions;
            int vec2Checks = 0, badUnboxes = 0;
            bool inVec2 = false;
            foreach (var i in ins)
            {
                if (i.OpCode == OpCodes.Isinst && i.Operand is TypeReference tr)
                {
                    if (tr.Name == "Vector2Int") { inVec2 = true; vec2Checks++; }
                    else inVec2 = false;
                }
                else if (inVec2 && i.OpCode == OpCodes.Unbox_Any && i.Operand is TypeReference tr2 && tr2.Name == "Vector3Int")
                {
                    badUnboxes++;
                }
            }
            Assert(vec2Checks == 2 && badUnboxes >= 2, $"Expected 2 Vector2Int->Vector3Int cast bugs, found checks={vec2Checks}, badUnboxes={badUnboxes}");
        }

        private static void TestIlCarDamageBlood()
        {
            using var gameAsm = LoadAsm(AssemblyCSharpPath);
            var m = GetGameMethod(gameAsm, "carscript", "DamageStuff");
            var ins = m.Body.Instructions;
            int matches = 0;
            for (int i = 0; i < ins.Count - 1; i++)
            {
                if (ins[i].OpCode == OpCodes.Ldfld && ins[i].Operand is FieldReference f1 && f1.Name == "blood" &&
                    ins[i + 1].OpCode == OpCodes.Ldfld && ins[i + 1].Operand is FieldReference f2 && f2.Name == "ON")
                {
                    matches++;
                }
            }
            Assert(matches >= 1, $"Expected >=1 blood.ON load pattern in carscript.DamageStuff, found {matches}");
        }

        private static void TestIlAutoShift()
        {
            using var gameAsm = LoadAsm(AssemblyCSharpPath);
            var m = GetGameMethod(gameAsm, "carscript", "AutoShift");
            var ins = m.Body.Instructions;
            bool found = false;
            for (int i = 0; i < ins.Count - 1; i++)
            {
                if (ins[i].OpCode == OpCodes.Call && ins[i].Operand is MethodReference mr1 && mr1.Name == "op_Multiply" &&
                    ins[i + 1].OpCode == OpCodes.Call && ins[i + 1].Operand is MethodReference mr2 && mr2.Name == "Dot")
                {
                    found = true;
                    break;
                }
            }
            Assert(found, "Expected op_Multiply -> Dot pattern in carscript.AutoShift");
        }

        private static void TestIlEngineUpdRotate()
        {
            using var gameAsm = LoadAsm(AssemblyCSharpPath);
            var t = FindType(gameAsm, "enginescript");
            var m = t.Methods.FirstOrDefault(x => x.Name == "Upd" && x.Parameters.Count == 2);
            Assert(m != null, "enginescript.Upd(carscript, bool) not found");
            bool found = m.Body.Instructions.Any(i =>
                (i.OpCode == OpCodes.Callvirt || i.OpCode == OpCodes.Call) &&
                i.Operand is MethodReference mr && mr.Name == "Rotate" && (mr.Parameters.Count == 3 || mr.Parameters.Count == 4));
            Assert(found, "Expected Transform.Rotate(float,float,float[,Space]) in enginescript.Upd(carscript, bool)");
        }

        private static void TestIlWeatherTempTypo()
        {
            using var gameAsm = LoadAsm(AssemblyCSharpPath);
            var m = GetGameMethod(gameAsm, "napszakvaltakozas", "FixedUpdate");
            var ins = m.Body.Instructions;
            bool found = false;
            for (int i = 1; i < ins.Count; i++)
            {
                if (ins[i - 1].OpCode == OpCodes.Ldc_R4 && ins[i - 1].Operand is float f1 && Math.Abs(f1 - 0.7f) < 0.0001f &&
                    ins[i].OpCode == OpCodes.Ldc_R4 && ins[i].Operand is float f2 && Math.Abs(f2 - 9f) < 0.0001f)
                {
                    found = true;
                    break;
                }
            }
            Assert(found, "Expected ldc.r4 0.7 followed by ldc.r4 9.0 in napszakvaltakozas.FixedUpdate");
        }

        private static void TestIlRadioMaterial()
        {
            using var gameAsm = LoadAsm(AssemblyCSharpPath);
            var m = GetGameMethod(gameAsm, "radioscript", "Update");
            int hits = m.Body.Instructions.Count(i =>
                i.Operand is MethodReference mr && mr.Name == "set_material");
            Assert(hits == 4, $"Expected 4 set_material calls in radioscript.Update, found {hits}");
        }

        private static void TestIlMetalDetectorOrderBy()
        {
            using var gameAsm = LoadAsm(AssemblyCSharpPath);
            var m = GetGameMethod(gameAsm, "metalDetectorScript", "Scan");
            var ins = m.Body.Instructions;
            bool found = false;
            for (int i = 0; i < ins.Count - 1; i++)
            {
                if ((ins[i].OpCode == OpCodes.Call || ins[i].OpCode == OpCodes.Callvirt) &&
                    ins[i].Operand is MethodReference mr && mr.Name == "OrderBy" &&
                    ins[i + 1].OpCode == OpCodes.Pop)
                {
                    found = true;
                    break;
                }
            }
            Assert(found, "Expected OrderBy -> Pop pattern in metalDetectorScript.Scan");
        }

        private static void TestIlExplosionForce()
        {
            using var gameAsm = LoadAsm(AssemblyCSharpPath);
            var t = FindType(gameAsm, "explosionscript");
            var m = t.Methods.FirstOrDefault(x => x.Name == "Explode" && x.Parameters.Count == 0);
            Assert(m != null, "explosionscript.Explode() 0-arg overload not found");
            var ins = m.Body.Instructions;
            bool found = false;
            for (int i = 0; i < ins.Count - 4; i++)
            {
                if (ins[i].OpCode == OpCodes.Ldarg_0 &&
                    ins[i + 1].OpCode == OpCodes.Ldfld && ins[i + 1].Operand is FieldReference f1 && f1.Name == "explosionForce" &&
                    ins[i + 2].OpCode == OpCodes.Ldarg_0 &&
                    ins[i + 3].OpCode == OpCodes.Ldfld && ins[i + 3].Operand is FieldReference f2 && f2.Name == "explosionForce" &&
                    ins[i + 4].OpCode == OpCodes.Add)
                {
                    found = true;
                    break;
                }
            }
            Assert(found, "Expected explosionForce + explosionForce IL pattern in explosionscript.Explode");
        }

        private static void TestRevaMpBlockDTargets()
        {
            string revampPath = Path.Combine(GameDir, "BepInEx", "plugins", "TLDRevamp", "TLDRevamp.dll");
            if (!File.Exists(revampPath)) return;

            using var revampAsm = LoadAsm(revampPath);
            var repairT = FindType(revampAsm, "TLDRevamp.Net.EntityRepair");
            Assert(repairT?.Methods.Any(m => m.Name == "PoiCensusTick") == true, "EntityRepair.PoiCensusTick missing");

            var entitiesT = FindType(revampAsm, "TLDRevamp.Net.Entities");
            Assert(entitiesT?.Fields.Any(f => f.Name == "AnomalyWatch") == true, "Entities.AnomalyWatch missing");
            Assert(entitiesT?.Methods.Any(m => m.Name == "AnomalyTick") == true, "Entities.AnomalyTick missing");

            var tickOwned = entitiesT?.Methods.FirstOrDefault(m => m.Name == "TickOwnedState");
            Assert(tickOwned != null, "Entities.TickOwnedState missing");
            bool hasRbGetComp = tickOwned.Body.Instructions.Any(i =>
                (i.OpCode == OpCodes.Callvirt || i.OpCode == OpCodes.Call) &&
                i.Operand is GenericInstanceMethod gim &&
                gim.Name == "GetComponent" &&
                gim.GenericArguments.Count == 1 &&
                gim.GenericArguments[0].Name == "Rigidbody");
            Assert(hasRbGetComp, "Entities.TickOwnedState expected GetComponent<Rigidbody>() call");

            var cargoT = FindType(revampAsm, "TLDRevamp.Net.EntityCargoInteraction");
            var bodyNear = cargoT?.Methods.FirstOrDefault(m => m.Name == "BodyNearTick");
            Assert(bodyNear != null, "EntityCargoInteraction.BodyNearTick missing");
            bool hasRelayGetComp = bodyNear.Body.Instructions.Any(i =>
                (i.OpCode == OpCodes.Callvirt || i.OpCode == OpCodes.Call) &&
                i.Operand is GenericInstanceMethod gim &&
                gim.Name == "GetComponent" &&
                gim.GenericArguments.Count == 1 &&
                gim.GenericArguments[0].Name == "BodyContactRelay");
            Assert(hasRelayGetComp, "EntityCargoInteraction.BodyNearTick expected GetComponent<BodyContactRelay>() call");

            var proxyT = FindType(revampAsm, "TLDRevamp.Net.EntityProxyPresentation");
            Assert(proxyT?.Fields.Any(f => f.Name == "CopyFarShadowsM") == true, "EntityProxyPresentation.CopyFarShadowsM missing");
        }
    }
}
