namespace FusionMP.Core.Ui
{
    public enum ClickRoute { Button, Mouse, EventSystem, None }

    public static class ClickRouting
    {
        /// <summary>Picks the first route to try. Fusion's own buttons are Collider + OnMouse scripts, so a collider wins over the EventSystem.</summary>
        public static ClickRoute Decide(bool hasUiButton, bool hasCollider, bool hasEventSystem)
            => hasUiButton ? ClickRoute.Button : hasCollider ? ClickRoute.Mouse : hasEventSystem ? ClickRoute.EventSystem : ClickRoute.None;

        public static string Name(ClickRoute r) => r == ClickRoute.Button ? "button" : r == ClickRoute.Mouse ? "mouse" : r == ClickRoute.EventSystem ? "event-system" : "none";
    }
}
