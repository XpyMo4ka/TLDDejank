using System;
using System.Collections.Generic;
using System.Text;

namespace TLDDejank
{
    /// <summary>
    /// Pure Unity-free math, sorting, buffer, and state helpers shared between
    /// TLDDejank and TLDDejank.Tests so all core fix logic is unit-testable.
    /// </summary>
    public static class DejankMath
    {
        public const float FluidEpsilon = 1e-6f;
        public const float DefaultBalanceIntegralLimit = 45f;
        public const int DefaultConsoleMaxLines = 50;

        /// <summary>
        /// Safe fluid percentage calculation preventing 0/0 = NaN poisoning.
        /// </summary>
        public static float SafeFluidPercent(float fluidAmount, float totalAmount)
        {
            if (totalAmount <= FluidEpsilon || float.IsNaN(totalAmount) || float.IsInfinity(totalAmount))
                return 0f;
            if (fluidAmount <= 0f || float.IsNaN(fluidAmount))
                return 0f;
            float pct = fluidAmount / totalAmount;
            return pct > 1f ? 1f : pct;
        }

        /// <summary>
        /// Applies a proportional volume delta to all fluids in a tank using a frozen
        /// pre-mutation total so volume is conserved and mixture ratios never drift.
        /// </summary>
        public static void ApplyProportionalDelta(float[] amounts, int count, float delta)
        {
            if (amounts == null || count <= 0 || Math.Abs(delta) <= 0f)
                return;

            float total = 0f;
            for (int i = 0; i < count; i++)
            {
                if (!float.IsNaN(amounts[i]) && amounts[i] > 0f)
                    total += amounts[i];
            }
            if (total <= FluidEpsilon)
                return;

            float invTotal = 1f / total;
            for (int i = 0; i < count; i++)
            {
                float a = amounts[i];
                if (float.IsNaN(a) || a <= 0f)
                {
                    amounts[i] = 0f;
                    continue;
                }
                float next = a + delta * (a * invTotal);
                amounts[i] = next < 0f ? 0f : next;
            }
        }

        /// <summary>
        /// Computes framerate-independent torque scale factor for ForceMode.Force calls
        /// made inside Update() rather than FixedUpdate().
        /// </summary>
        public static float ComputeUpdateTorqueScale(float deltaTime, float fixedDeltaTime)
        {
            if (fixedDeltaTime <= 1e-5f || deltaTime <= 0f)
                return 1f;
            float scale = deltaTime / fixedDeltaTime;
            if (scale < 0.05f) return 0.05f;
            if (scale > 4f) return 4f;
            return scale;
        }

        /// <summary>
        /// Clamps PID integral accumulator to prevent windup explosions.
        /// </summary>
        public static float ClampIntegral(float integral, float maxAbs = DefaultBalanceIntegralLimit)
        {
            if (float.IsNaN(integral) || float.IsInfinity(integral))
                return 0f;
            if (integral > maxAbs) return maxAbs;
            if (integral < -maxAbs) return -maxAbs;
            return integral;
        }

        /// <summary>
        /// Finds both the closest and second-closest station indices to targetFr.
        /// Fixes the vanilla radioscript.SetRadio() bug where second-closest was only
        /// updated when a new closest station was found.
        /// </summary>
        public static void FindTwoClosestStations(float[] stationFreqs, int count, float targetFr,
            out int bestIdx, out float bestDist, out int secondIdx, out float secondDist)
        {
            bestIdx = -1;
            secondIdx = -1;
            bestDist = float.MaxValue;
            secondDist = float.MaxValue;

            if (stationFreqs == null || count <= 0)
                return;

            for (int i = 0; i < count; i++)
            {
                float dist = Math.Abs(stationFreqs[i] - targetFr);
                if (dist < bestDist)
                {
                    if (bestIdx != -1)
                    {
                        secondDist = bestDist;
                        secondIdx = bestIdx;
                    }
                    bestDist = dist;
                    bestIdx = i;
                }
                else if (dist < secondDist)
                {
                    secondDist = dist;
                    secondIdx = i;
                }
            }
        }

        /// <summary>
        /// Zero-allocation in-place insertion sort for small arrays (e.g. RaycastNonAlloc hits).
        /// </summary>
        public static void InsertionSortByKey<T>(T[] items, int count, Func<T, float> keySelector)
        {
            if (items == null || count <= 1)
                return;

            for (int i = 1; i < count; i++)
            {
                T current = items[i];
                float currentKey = keySelector(current);
                int j = i - 1;
                while (j >= 0 && keySelector(items[j]) > currentKey)
                {
                    items[j + 1] = items[j];
                    j--;
                }
                items[j + 1] = current;
            }
        }

        /// <summary>
        /// Computes radiator fan hysteresis state and whether fan airflow should be applied.
        /// Fixes vanilla coolantTankscript.Cool() failing to apply airflow while fanOn == true
        /// in [fanOffTemp, fanOnTemp].
        /// </summary>
        public static bool UpdateRadiatorFanState(bool currentlyOn, float engineTemp,
            float fanOnTemp, float fanOffTemp, bool fanOnWhenEngineRuns)
        {
            if (engineTemp > fanOnTemp || fanOnWhenEngineRuns)
                return true;
            if (engineTemp < fanOffTemp)
                return false;
            return currentlyOn;
        }

        /// <summary>
        /// Deterministic per-object stagger offset in [0, 3.15s] to break 10-second thundering herds.
        /// </summary>
        public static float StaggerInterval(int instanceId, float baseInterval = 10f)
        {
            int bucket = instanceId & 63;
            return baseInterval + bucket * 0.05f;
        }

        /// <summary>
        /// Safe integer parser with default fallback and optional clamping.
        /// </summary>
        public static int SafeParseInt(string text, int fallback, int min = int.MinValue, int max = int.MaxValue)
        {
            if (string.IsNullOrWhiteSpace(text) || !int.TryParse(text.Trim(), out int val))
                val = fallback;
            if (val < min) return min;
            if (val > max) return max;
            return val;
        }

        /// <summary>
        /// Computes RMS amplitude of an audio sample buffer for lip-sync without full-clip allocations.
        /// </summary>
        public static float ComputeRms(float[] samples, int count)
        {
            if (samples == null || count <= 0)
                return 0f;
            if (count > samples.Length)
                count = samples.Length;

            float sumSq = 0f;
            for (int i = 0; i < count; i++)
            {
                float s = samples[i];
                sumSq += s * s;
            }
            return (float)Math.Sqrt(sumSq / count);
        }

        /// <summary>
        /// Fixed-capacity ring buffer for debug console lines to prevent unbounded string growth.
        /// </summary>
        public sealed class ConsoleRingBuffer
        {
            private readonly string[] _lines;
            private readonly StringBuilder _sb = new StringBuilder(2048);
            private int _head;
            private int _count;

            public ConsoleRingBuffer(int capacity = DefaultConsoleMaxLines)
            {
                _lines = new string[capacity > 0 ? capacity : DefaultConsoleMaxLines];
            }

            public int Count => _count;

            public void Append(string line)
            {
                int idx = (_head + _count) % _lines.Length;
                if (_count == _lines.Length)
                {
                    _lines[_head] = line;
                    _head = (_head + 1) % _lines.Length;
                }
                else
                {
                    _lines[idx] = line;
                    _count++;
                }
            }

            public void Clear()
            {
                Array.Clear(_lines, 0, _lines.Length);
                _head = 0;
                _count = 0;
            }

            public string BuildText()
            {
                _sb.Clear();
                for (int i = 0; i < _count; i++)
                {
                    if (i > 0) _sb.Append('\n');
                    _sb.Append(_lines[(_head + i) % _lines.Length]);
                }
                return _sb.ToString();
            }
        }

        /// <summary>
        /// Computes a safe throw impulse delta-speed for pickupable.Drop().
        /// Vanilla divides `throwForce * fixedDeltaTime / RB.mass` with no lower mass floor or speed cap,
        /// launching tiny items (0.05 kg) at 250+ m/s (900+ km/h) and instantly killing nearby players.
        /// </summary>
        public static float ComputeSafeThrowDeltaSpeed(
            float forceMagnitude, float fixedDeltaTime, float mass,
            float minEffectiveMass = 0.75f, float maxAddedSpeed = 28f)
        {
            if (float.IsNaN(forceMagnitude) || float.IsInfinity(forceMagnitude) || forceMagnitude <= 0f)
                return 0f;
            if (float.IsNaN(fixedDeltaTime) || float.IsInfinity(fixedDeltaTime) || fixedDeltaTime <= 0f)
                return 0f;
            float effMass = (float.IsNaN(mass) || float.IsInfinity(mass) || mass < minEffectiveMass)
                ? minEffectiveMass
                : mass;
            float delta = forceMagnitude * fixedDeltaTime / effMass;
            if (float.IsNaN(delta) || float.IsInfinity(delta) || delta < 0f)
                return 0f;
            return delta > maxAddedSpeed ? maxAddedSpeed : delta;
        }
    }
}
