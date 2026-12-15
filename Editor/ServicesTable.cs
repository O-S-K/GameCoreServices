using System;
using System.Collections.Generic;
using System.Linq;

namespace GameCore.Services.Editor
{
    /// <summary>Filtering, sorting and naming for the Control Panel tables, without any UI.</summary>
    internal static class ServicesTable
    {
        private sealed class KeyComparer : IComparer<IComparable>
        {
            public int Compare(IComparable a, IComparable b)
            {
                if (a is string x && b is string y) return StringComparer.OrdinalIgnoreCase.Compare(x, y);
                if (a == null) return b == null ? 0 : -1;
                return a.CompareTo(b);
            }
        }

        /// <summary>Indices of the visible rows in display order. Rows with equal keys keep their order; a null key keeps the list order.</summary>
        public static List<int> Order(int count, Func<int, string> text, string search, Func<int, IComparable> key, bool ascending)
        {
            IEnumerable<int> rows = Enumerable.Range(0, count);
            if (!string.IsNullOrWhiteSpace(search))
            {
                string needle = search.Trim();
                rows = rows.Where(i => (text(i) ?? "").IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0);
            }
            if (key != null)
                rows = ascending ? rows.OrderBy(key, new KeyComparer()) : rows.OrderByDescending(key, new KeyComparer());
            return rows.ToList();
        }

        /// <summary>"revive" -> "revive_2", "revive_3"... until it is not taken.</summary>
        public static string UniqueId(IEnumerable<string> existing, string wanted)
        {
            var taken = new HashSet<string>(existing.Where(e => e != null), StringComparer.Ordinal);
            if (!taken.Contains(wanted)) return wanted;

            string stem = wanted;
            int underscore = wanted.LastIndexOf('_');
            if (underscore > 0 && int.TryParse(wanted.Substring(underscore + 1), out _)) stem = wanted.Substring(0, underscore);
            for (int n = 2; ; n++)
            {
                string candidate = $"{stem}_{n}";
                if (!taken.Contains(candidate)) return candidate;
            }
        }
    }
}
