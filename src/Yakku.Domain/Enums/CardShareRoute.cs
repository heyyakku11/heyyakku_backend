namespace Yakku.Domain.Enums
{
    /// <summary>
    /// The app a card was shared through. The numbers are part of the API: the mobile app sends them, so they must
    /// never be renumbered.
    /// </summary>
    public enum CardShareRoute
    {
        Instagram = 0,
        Whatsapp = 1,
        Snapchat = 2,
        Facebook = 3,

        /// <summary>The link was copied. It makes the card live like any share, but has no counter.</summary>
        CopyLink = 4
    }
}
