namespace DorfromantikAP
{
    /// <summary>
    /// Whether the randomizer is on right now.
    ///
    /// Not a setting: every launch starts with it on, and the connection window's Vanilla
    /// button turns it off for the rest of the session only. Everything that changes game
    /// state checks this each time it runs, which is what lets it switch on the main menu
    /// without a restart. Use <see cref="ConnectionWindow.SetMode"/> to change it, not the
    /// field, so saves and the menu backdrop are brought in line.
    /// </summary>
    internal static class ApMode
    {
        internal static volatile bool On = true;
    }
}
