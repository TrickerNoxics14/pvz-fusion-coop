using System;
using System.Collections.Generic;

namespace FusionMP.Core.Ui
{
    /// <summary>Hierarchy path format used by dump-ui and click: "Root/Child/Grandchild". '%' and '/' inside a name are escaped as %25 and %2F.</summary>
    public static class HierarchyPath
    {
        public static string Escape(string name) => (name ?? "").Replace("%", "%25").Replace("/", "%2F");
        public static string Unescape(string seg) => seg.Replace("%2F", "/").Replace("%2f", "/").Replace("%25", "%");

        public static string Join(string? parentPath, string name)
            => string.IsNullOrEmpty(parentPath) ? Escape(name) : parentPath + "/" + Escape(name);

        /// <summary>Splits a path into unescaped names. Empty path or empty segments yield an empty list.</summary>
        public static List<string> Split(string path)
        {
            var r = new List<string>();
            if (string.IsNullOrEmpty(path)) return r;
            foreach (var s in path.Split('/'))
            {
                if (s.Length == 0) return new List<string>();
                r.Add(Unescape(s));
            }
            return r;
        }

        /// <summary>Compact float for JSON: invariant, at most 3 decimals, no "-0".</summary>
        public static double Round(float v)
        {
            if (float.IsNaN(v) || float.IsInfinity(v)) return 0;
            double d = Math.Round((double)v, 3);
            return d == 0 ? 0 : d;
        }
    }
}
