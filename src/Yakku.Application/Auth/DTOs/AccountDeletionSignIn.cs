namespace Yakku.Application.Auth.DTOs
{
    /// <summary>Who proved ownership of the number, and when their account is already due to be deleted.</summary>
    public sealed record AccountDeletionSignIn(Guid UserId, DateTime? DeletionScheduledFor);
}
