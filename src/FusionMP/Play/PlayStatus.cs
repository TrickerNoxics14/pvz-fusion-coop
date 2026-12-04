using System.Collections.Generic;
using System.Linq;
using FusionMP.Mirror;
using Il2Cpp;

namespace FusionMP.Play
{
    /// <summary>Bot listing for the 3b scenario (test copies): both sides of playing together, plus each plant's owner.</summary>
    public static class PlayStatus
    {
        public static Dictionary<string, object?> Now()
        {
            var d = new Dictionary<string, object?>
            {
                ["friendActive"] = FriendPlay.Active,
                ["friendHooksOk"] = FriendPlay.HooksOk,
                ["requestsSent"] = FriendPlay.RequestsSent,
                ["refusedHere"] = FriendPlay.RefusedLocal,
                ["replies"] = FriendPlay.Replies.ToDictionary(kv => kv.Key.ToString(), kv => (object?)kv.Value),
                ["lastText"] = FriendPlay.LastText,
                ["hold"] = HostPlay.Hold,
                ["heldMax"] = HostPlay.HeldMax,
                ["handled"] = HostPlay.Handled.ToList(),
                ["banks"] = HostPlay.Banks.ToDictionary(kv => kv.Key.ToString(), kv => (object?)kv.Value.All.Select(p => new Dictionary<string, object?>
                {
                    ["type"] = p.Type, ["extra"] = p.Extra, ["cost"] = p.Cost, ["cd"] = System.Math.Round(p.Cd, 3), ["fullCd"] = p.FullCd, ["uses"] = p.Uses, ["maxUses"] = p.MaxUses,
                }).ToList()),
            };
            var plants = new List<object?>();
            foreach (var p in UnityEngine.Object.FindObjectsOfType<Plant>())
            {
                uint id = 0; byte owner = 0;
                if (HostCapture.TryId(p.Pointer, out uint hid)) { id = hid; owner = HostCapture.OwnerOf(hid); }
                else if (FriendMirror.TryId(p.Pointer, out uint fid)) id = fid;
                plants.Add(new Dictionary<string, object?> { ["id"] = id, ["type"] = (int)p.thePlantType, ["row"] = p.thePlantRow, ["col"] = p.thePlantColumn, ["owner"] = owner });
            }
            d["plants"] = plants;
            return d;
        }
    }
}
