using System.Collections.Generic;

namespace FusionMP.Core.Mirror
{
    /// <summary>Missing effects, part 2 (2026-12-10): a Helper entity (a fly, a wingman, a little squash, the doom star, an item a
    /// plant makes) is named by a stable code of its prefab's name (FNV-1a of the name without "(Clone)"): the friend finds the
    /// same prefab by that code, through a known Resources path or among the prefabs its game has loaded.</summary>
    public static class HelperNames
    {
        public static string Clean(string name)
        {
            var s = (name ?? "").Replace("(Clone)", "").Trim();
            while (s.EndsWith(" ")) s = s.TrimEnd();
            return s;
        }

        public static int Code(string name)
        {
            uint h = 0x811C9DC5;
            foreach (char ch in Clean(name))
            {
                // UTF-16 code units, low byte then high byte for non-ASCII (names are ASCII in practice)
                h ^= (byte)ch; h = unchecked(h * 0x01000193);
                if (ch > 0xFF) { h ^= (byte)(ch >> 8); h = unchecked(h * 0x01000193); }
            }
            return unchecked((int)h);
        }

        /// <summary>Prefabs the game loads by path (ISIL string literals): the friend can load them before it has seen one.</summary>
        public static readonly string[] Paths =
        {
            "Plants/Pumpkin/SuperPumpkin/LittleFly",
            "Plants/Pumpkin/UltimatePumpkin/UltimateLittleFly",
            "Plants/Pumpkin/CherryUltimatePumpkin/CherryFly",
            "Plants/Blover/CactusBlover/UltimateLittleFly/UltimateFly",
            "Items/DoomStar",
            "Items/LittleSquash/LittleSquash",
            "Items/LittleSquash/LittleSquash_cherry",
            "Items/LittleSquash/LittleSquash_corn",
            "Items/LittleSquash/LittleSquash_hypno",
            "Items/LittleSquash/LittleSquash_jala",
            "Items/LittleSquash/LittleSquash_lour",
            "Items/LittleSquash/LittleSquash_melon",
            "Items/LittleSquash/LittleSquash_nuclear",
            "Items/LittleSquash/LittleSquash_star",
            "Items/SproutPotPrize/SproutPotPrize",
            "Items/Fertilize/Ferilize",
            "Items/Bucket",
            "Items/Pickaxe",
            "Items/PortalHeart",
            "Plants/Umbrellaleaf/LaserUmbrella/theLight",
        };

        static Dictionary<int, string>? _byCode;

        /// <summary>The Resources path of a known prefab by its code, or null (a prefab held in a plant's field).</summary>
        public static string? PathOf(int code)
        {
            if (_byCode == null)
            {
                var d = new Dictionary<int, string>();
                foreach (var p in Paths) d[Code(p.Substring(p.LastIndexOf('/') + 1))] = p;
                _byCode = d;
            }
            return _byCode.TryGetValue(code, out var path) ? path : null;
        }
    }
}
