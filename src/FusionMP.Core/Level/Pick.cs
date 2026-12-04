namespace FusionMP.Core.Level
{
    /// <summary>One card in a seed bank: the plant and whether it is the game's double-cost "extra" copy.</summary>
    public readonly record struct Pick(int Plant, bool IsExtra);

    /// <summary>One player's card-pick state as the host sees it. Forced = New Game+ cards dealt to this player.</summary>
    /// <summary>Rev: the revision of this player's last MyPicks the host handled (play run 2: a friend takes the host's
    /// ready verdict only from a state that has seen its latest message).</summary>
    public sealed record PlayerPicks(byte Id, byte Share, bool Loaded, bool Ready, Pick[] Picks, int[] Forced, ushort Rev = 0);

    public enum LevelEndReason : byte { Left = 1, Lost = 2, Finished = 3, StartedWithoutYou = 4 }
}
