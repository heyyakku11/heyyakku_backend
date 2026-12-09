namespace Yakku.Domain.Enums
{
    public enum CardStatus
    {
        Draft = 0,
        Active = 1,
        Closed = 2,
        Expired = 3
    }

    public static class CardStatusExtensions
    {
        /// <summary>A made card's owner may still change it: only while it is a Draft (not yet shared).</summary>
        public static bool IsEditable(this CardStatus status) => status == CardStatus.Draft;
    }
}
