using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

namespace GameCore.Services
{
    /// <summary>How often interstitials come from a level on, so new players see few ads and loyal players the normal amount.</summary>
    [Serializable]
    public sealed class AdLevelRule
    {
        [Min(0)] public int FromLevel;
        [Min(0)] public float IntervalSeconds = 45f;
        [Tooltip("Finished levels between two interstitials. 0 or 1 = after every level. Needs IAdsService.LevelFinished().")]
        [Min(0)] public int EveryLevels;

        /// <summary>Remote form "from:interval:every", several separated by ';', e.g. "3:90:2;10:60:1".</summary>
        public static bool TryParse(string text, List<AdLevelRule> rules)
        {
            rules.Clear();
            if (string.IsNullOrWhiteSpace(text)) return false;
            foreach (string part in text.Split(';'))
            {
                if (string.IsNullOrWhiteSpace(part)) continue;
                string[] v = part.Split(':');
                if (v.Length < 2 || !int.TryParse(v[0].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int from)
                    || !float.TryParse(v[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float interval) || from < 0 || interval < 0)
                { rules.Clear(); return false; }
                int every = 0;
                if (v.Length > 2 && !int.TryParse(v[2].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out every)) { rules.Clear(); return false; }
                rules.Add(new AdLevelRule { FromLevel = from, IntervalSeconds = interval, EveryLevels = every });
            }
            return rules.Count > 0;
        }

        /// <summary>The rule with the highest FromLevel the player has reached, or null.</summary>
        public static AdLevelRule Find(IReadOnlyList<AdLevelRule> rules, int level)
        {
            AdLevelRule best = null;
            for (int i = 0; i < rules.Count; i++)
                if (rules[i] != null && rules[i].FromLevel <= level && (best == null || rules[i].FromLevel > best.FromLevel)) best = rules[i];
            return best;
        }
    }
}
