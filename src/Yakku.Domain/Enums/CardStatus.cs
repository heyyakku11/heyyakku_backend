namespace Yakku.Domain.Enums
{
    public enum CardStatus
    {
        Draft = 0,
        Active = 1,
        Closed = 2,
        Expired = 3,

        /// <summary>A made check that has not been shared yet. Fun cards and polls use <see cref="Draft"/>.</summary>
        Created = 4
    }

    public static class CardStatusExtensions
    {
        /// <summary>A made card's owner may still change it: only while it is not yet shared (Created or Draft).</summary>
        public static bool IsEditable(this CardStatus status) =>
            status is CardStatus.Created or CardStatus.Draft;
    }
}
