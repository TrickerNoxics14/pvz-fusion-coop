using Il2Cpp;
using UnityEngine;

namespace FusionMP.Play
{
    /// <summary>
    /// What the host's mouse holds, kept across one game call the host makes for a friend. The tools' Use empties the mouse
    /// first (Mouse.ClearItemOnMouse(false), ISIL Mouse.txt 20840: it only resets these fields, destroying nothing when its
    /// argument is false), so the host's own card, tool or plant in hand comes back unchanged afterwards and a friend's tool
    /// no longer has to wait until the host's hand is empty. Set through the game's own field setters (GC write barriers).
    /// The Hover Garden's ClearItemOnMouse also cancels a held placement: there the host's hand must be empty
    /// (<see cref="Borrowable"/>).
    /// </summary>
    public readonly struct MouseHand
    {
        readonly PlantType _plantType; readonly Towards _towards; readonly ZombieType _zombieType;
        readonly GameObject? _item; readonly CardUI? _card; readonly MouseItemType _itemType; readonly IZECard? _ize;
        readonly Plant? _glovePlant; readonly Zombie? _gloveZombie; readonly Il2CppZenGarden.GardenPlant? _gardenPlant; readonly Plant? _cannon;
        readonly int _row, _col;
        readonly Vector2 _at;

        MouseHand(Mouse m)
        {
            _plantType = m.thePlantTypeOnMouse; _towards = m.plantTowards; _zombieType = m.theZombieTypeOnMouse;
            _item = m.theItemOnMouse; _card = m.theCardOnMouse; _itemType = m.mouseItemType; _ize = m.theIZECardOnMouse;
            _glovePlant = m.thePlantOnGlove; _gloveZombie = m.theZombieOnGlove; _gardenPlant = m.theGardenPlantOnGlove; _cannon = m.cannonPlant;
            _row = m.theMouseRow; _col = m.theMouseColumn; _at = m.MousePosition;
        }

        public static MouseHand Save(Mouse m) => new MouseHand(m);

        /// <summary>The hand, the mouse's cell and its world point as they were.</summary>
        public void Restore(Mouse m)
        {
            m.thePlantTypeOnMouse = _plantType; m.plantTowards = _towards; m.theZombieTypeOnMouse = _zombieType;
            m.theItemOnMouse = _item; m.theCardOnMouse = _card; m.mouseItemType = _itemType; m.theIZECardOnMouse = _ize;
            m.thePlantOnGlove = _glovePlant; m.theZombieOnGlove = _gloveZombie; m.theGardenPlantOnGlove = _gardenPlant; m.cannonPlant = _cannon;
            m.theMouseRow = _row; m.theMouseColumn = _col;
            HostPlay.SetMouseAt(m, _at);
        }

        /// <summary>The host holds something (a card, a tool, a plant or zombie on the glove ...).</summary>
        public static bool Full(Mouse m) => m.theItemOnMouse != null || m.theCardOnMouse != null || m.thePlantOnGlove != null
            || m.theZombieOnGlove != null || m.theGardenPlantOnGlove != null || m.theIZECardOnMouse != null;

        /// <summary>The host's mouse may serve one call for a friend with this tool: not while the host holds that very tool
        /// (its Use would put it down under the host's hand), nor with a full hand in the Hover Garden.</summary>
        public static bool Borrowable(Mouse m, InGameTool? tool)
        {
            var item = m.theItemOnMouse;
            if (tool != null && item != null && item.Pointer == tool.gameObject.Pointer) return false;
            if (Full(m) && HoverGardenManager.IsLevel) return false;
            return true;
        }

        /// <summary>The host's hand refers to this plant: on its glove (the game's glove pick leaves the plant on the lawn,
        /// Mouse.TryToPickPlant 338) or as the cannon it aims. A friend's tool must not shovel, lift or move it: the host's
        /// next placement would run on a dead or moved plant.</summary>
        public static bool HoldsPlant(Mouse m, Plant? p)
        {
            if (p == null) return false;
            var glove = m.thePlantOnGlove;
            if (glove != null && glove.Pointer == p.Pointer) return true;
            var cannon = m.cannonPlant;
            return cannon != null && cannon.Pointer == p.Pointer;
        }
    }
}
