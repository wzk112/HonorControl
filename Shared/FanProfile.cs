using System;
using System.Collections.Generic;
using System.Linq;

namespace HonorControl.Shared
{
    // Persisted level -> firmware readback mapping for the HUNTER fan presets.
    // DRA-XX reports the selector byte itself; other BIOS releases can report a
    // different value for the same preset, so the backend learns the mapping once.
    internal sealed class FanMap
    {
        public int Version;
        public bool Probed;
        public readonly Dictionary<int, int> Readback = new Dictionary<int, int>();

        public int LevelForSelector(int selector)
        {
            foreach (var pair in Readback)
                if (pair.Value == selector) return pair.Key;
            return 0;
        }
    }

    internal static class FanProfile
    {
        public const int MapVersion = 2;
        // Verified HUNTER selector order on DRA-XX: levels 1..5.
        public static readonly byte[] Selectors = { 0xAA, 0xAB, 0xAC, 0xAD, 0xA0 };

        public static int SelectorForLevel(int level)
        {
            return level >= 1 && level <= Selectors.Length ? Selectors[level - 1] : 0;
        }

        public static int LegacyLevelForSelector(int selector)
        {
            for (int index = 0; index < Selectors.Length; index++)
                if (Selectors[index] == selector) return index + 1;
            return 0;
        }

        public static int LevelForSelector(int selector, FanMap map)
        {
            if (map != null)
            {
                int mapped = map.LevelForSelector(selector);
                if (mapped != 0) return mapped;
            }
            return LegacyLevelForSelector(selector);
        }

        // The readback value expected after selecting a level. Without a learned
        // map this is the selector byte itself, matching the verified DRA-XX path.
        public static int ExpectedReadback(int level, FanMap map)
        {
            int value;
            if (map != null && map.Readback.TryGetValue(level, out value)) return value;
            return SelectorForLevel(level);
        }

        public static FanMap Parse(IEnumerable<string> lines)
        {
            var map = new FanMap();
            if (lines == null) return map;
            foreach (string line in lines)
            {
                if (String.IsNullOrWhiteSpace(line) || line.IndexOf('=') < 0) continue;
                string[] parts = line.Split('=');
                if (parts.Length != 2) continue;
                string key = parts[0].Trim();
                string text = parts[1].Trim();
                int value;
                if (String.Equals(key, "version", StringComparison.OrdinalIgnoreCase))
                {
                    if (Int32.TryParse(text, out value)) map.Version = value;
                    continue;
                }
                if (String.Equals(key, "probed", StringComparison.OrdinalIgnoreCase))
                {
                    map.Probed = text == "1";
                    continue;
                }
                int level;
                if (Int32.TryParse(key, out level) && Int32.TryParse(text, out value) && level >= 1 && level <= Selectors.Length && value >= 0 && value <= 255)
                    map.Readback[level] = value;
            }
            return map;
        }

        public static string[] Serialize(FanMap map)
        {
            var lines = new List<string> { "version=" + MapVersion, "probed=" + (map != null && map.Probed ? "1" : "0") };
            if (map != null)
                foreach (var pair in map.Readback.OrderBy(pair => pair.Key))
                    lines.Add(pair.Key + "=" + pair.Value);
            return lines.ToArray();
        }

        public static bool IsUsable(FanMap map)
        {
            return map != null && map.Readback.Count > 0 && map.Readback.Values.Distinct().Count() == map.Readback.Count;
        }
    }
}