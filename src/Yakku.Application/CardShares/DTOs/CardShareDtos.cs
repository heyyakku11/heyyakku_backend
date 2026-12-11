namespace Yakku.Application.CardShares.DTOs
{
    /// <summary>Records one share of the caller's own card.</summary>
    /// <summary>What someone sends to report a card from its share link.</summary>
    public class ReportCardRequest
    {
        /// <summary>Why, as text the client chooses. Required, up to 120 characters.</summary>
        public string? Reason { get; set; }
    }

    public class TrackCardShareRequest
    {
        /// <summary>The share code of the poll, check or personality card that was shared.</summary>
        public string? ShareCode { get; set; }

        /// <summary>
        /// The app it was shared through: 0 instagram, 1 whatsapp, 2 snapchat, 3 facebook. Nullable only so a
        /// missing value is rejected instead of silently counting as instagram (0).
        /// </summary>
        public int? ShareRoute { get; set; }
    }

    /// <summary>How often a card has been shared, per app, after the share that was just recorded.</summary>
    public class CardShareResponse
    {
        public string ShareCode { get; set; } = string.Empty;

        /// <summary>poll, check or personality.</summary>
        public string CardType { get; set; } = string.Empty;

        public int Instagram { get; set; }
        public int Whatsapp { get; set; }
        public int Snapchat { get; set; }
        public int Facebook { get; set; }
        public DateTime UpdatedAt { get; set; }
    }
}
