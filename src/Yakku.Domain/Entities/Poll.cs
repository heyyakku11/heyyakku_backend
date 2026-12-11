using Yakku.Domain.Enums;

namespace Yakku.Domain.Entities
{
    public class Poll
    {
        public Guid Id { get; private set; }
        public Guid CreatorId { get; private set; }

        /// <summary>Unique, auto-generated code used in shared links instead of the poll id.</summary>
        public string ShareCode { get; private set; } = string.Empty;
        public string Question { get; private set; } = string.Empty;
        public PollContentType ContentType { get; private set; }
        public CardStatus Status { get; private set; }
        public DateTime? ExpiresAt { get; private set; }
        public DateTime CreatedAt { get; private set; }

        /// <summary>When the owner closed it; null while it is open (or if it only ran out of time).</summary>
        public DateTime? ClosedAt { get; private set; }
        public DateTime UpdatedAt { get; private set; }

        /// <summary>Client-supplied key that makes creation idempotent per creator; null when the client sent none.</summary>
        public string? IdempotencyKey { get; private set; }

        /// <summary>SHA-256 (hex) of the normalized create request, to tell a retry from a different request reusing the key.</summary>
        public string? RequestHash { get; private set; }

        public User Creator { get; private set; } = null!;
        public ICollection<PollOption> Options { get; private set; } = new List<PollOption>();
        public PollMedia? Media { get; private set; }
        public ICollection<PollVote> Votes { get; private set; } = new List<PollVote>();
        public ICollection<SavedCard> SavedCards { get; private set; } = new List<SavedCard>();
        public ICollection<MediaUploadSession> UploadSessions { get; private set; } = new List<MediaUploadSession>();

        private Poll()
        {
        }

        public Poll(
            Guid creatorId,
            string question,
            PollContentType contentType,
            DateTime? expiresAt = null)
        {
            Id = Guid.NewGuid();
            CreatorId = creatorId;
            Question = question;
            ContentType = contentType;
            Status = CardStatus.Draft;
            ExpiresAt = expiresAt;
            CreatedAt = DateTime.UtcNow;
            ShareCode = ShareCodeGenerator.New();
            UpdatedAt = CreatedAt;
        }

        public void SetIdempotency(string idempotencyKey, string requestHash)
        {
            IdempotencyKey = idempotencyKey;
            RequestHash = requestHash;
        }

        /// <summary>True while the owner can still edit the poll: it has not been shared yet (Draft, Created or Registered).</summary>
        public bool IsEditable => Status.IsEditable();

        /// <summary>Replaces the share code, used when the generated one is already taken.</summary>
        public void AssignShareCode(string shareCode)
        {
            ShareCode = shareCode;
        }

        public void AddTextOption(string text, int sortOrder)
        {
            Options.Add(PollOption.CreateText(Id, text, sortOrder));
        }

        public string? GetMediaAttachmentBlocker(PollMediaType mediaType)
        {
            if (!Status.IsEditable())
            {
                return "Media can only be attached to a poll that has not been shared yet.";
            }

            if (ContentType == PollContentType.Question)
            {
                return "Question polls cannot have media.";
            }

            if (Media is not null)
            {
                return "This poll already has media.";
            }

            if (!ContentTypeMatches(mediaType))
            {
                return "Media type does not match the poll content type.";
            }

            return null;
        }

        public void AttachMedia(PollMedia media)
        {
            var blocker = GetMediaAttachmentBlocker(media.MediaType);
            if (blocker is not null)
            {
                throw new InvalidOperationException(blocker);
            }

            Media = media;
            UpdatedAt = DateTime.UtcNow;
        }

        public PollMedia? ClearMedia()
        {
            if (!Status.IsEditable())
            {
                throw new InvalidOperationException("Media can only be changed on a poll that has not been shared yet.");
            }

            var existing = Media;
            Media = null;
            UpdatedAt = DateTime.UtcNow;
            return existing;
        }

        public void UpdateQuestion(string question)
        {
            if (!Status.IsEditable())
            {
                throw new InvalidOperationException("Only a poll that has not been shared yet can be edited.");
            }

            Question = question;
            UpdatedAt = DateTime.UtcNow;
        }

        public void UpdateExpiresAt(DateTime? expiresAt)
        {
            if (!Status.IsEditable())
            {
                throw new InvalidOperationException("Only a poll that has not been shared yet can be edited.");
            }

            ExpiresAt = expiresAt;
            UpdatedAt = DateTime.UtcNow;
        }

        /// <summary>
        /// Changes the option texts in place, matched by display order. The options keep their ids, so the
        /// owner's answer still points at the one they picked.
        /// </summary>
        public void UpdateOptionTexts(IReadOnlyList<(string Text, int DisplayOrder)> options)
        {
            if (!Status.IsEditable())
            {
                throw new InvalidOperationException("Only a poll that has not been shared yet can be edited.");
            }

            var current = Options.OrderBy(option => option.SortOrder).ToList();
            var texts = options.OrderBy(option => option.DisplayOrder).Select(option => option.Text).ToList();
            for (var i = 0; i < current.Count; i++)
            {
                current[i].UpdateText(texts[i]);
            }

            UpdatedAt = DateTime.UtcNow;
        }

        public string? GetPublishBlocker()
        {
            if (!Status.IsEditable())
            {
                return "Only a poll that has not been shared yet can be published.";
            }

            if (string.IsNullOrWhiteSpace(Question))
            {
                return "Question is required.";
            }

            if (Options.Count is < 2 or > 3)
            {
                return "A poll must have 2 or 3 options.";
            }

            if (ContentType == PollContentType.Question)
            {
                return Media is null
                    ? null
                    : "Question polls cannot have media.";
            }

            if (Media is null || !ContentTypeMatches(Media.MediaType))
            {
                return "This poll needs one matching media item before it can be published.";
            }

            return null;
        }

        public void Publish()
        {
            var blocker = GetPublishBlocker();
            if (blocker is not null)
            {
                throw new InvalidOperationException(blocker);
            }

            MarkPublished();
        }

        public void MarkPublished()
        {
            Status = CardStatus.Active;
            UpdatedAt = DateTime.UtcNow;
        }

        public bool TryClose()
        {
            if (Status != CardStatus.Active)
            {
                return false;
            }

            var now = DateTime.UtcNow;
            Status = CardStatus.Closed;
            ClosedAt = now;
            UpdatedAt = now;
            return true;
        }

        /// <summary>How much longer a reshared poll stays open.</summary>
        public static readonly TimeSpan ReshareExtension = TimeSpan.FromHours(24);

        /// <summary>
        /// True when the poll no longer takes votes because the owner closed it or its time ran out. A draft is not
        /// closed, and a poll still open is not either.
        /// </summary>
        public bool IsClosed(DateTime utcNow)
        {
            return Status == CardStatus.Closed
                || (Status == CardStatus.Active && ExpiresAt is not null && ExpiresAt <= utcNow);
        }

        /// <summary>
        /// Opens a closed poll again. The new expiry is the moment it was closed plus <see cref="ReshareExtension"/>.
        /// A poll that only ran out of time has no <see cref="ClosedAt"/>, so that 24 hours is counted from now.
        /// Status goes back to active, <see cref="ClosedAt"/> is cleared, and the share code stays the same.
        /// False when the poll is not closed.
        /// </summary>
        public bool TryReshare(DateTime utcNow)
        {
            if (!IsClosed(utcNow))
            {
                return false;
            }

            var closedAt = ClosedAt ?? utcNow;
            ExpiresAt = closedAt + ReshareExtension;
            Status = CardStatus.Active;
            ClosedAt = null;
            UpdatedAt = utcNow;
            return true;
        }

        public bool IsAcceptingVotes(DateTime utcNow)
        {
            if (Status != CardStatus.Active)
            {
                return false;
            }

            return ExpiresAt is null || ExpiresAt > utcNow;
        }

        public bool MatchesMedia(PollMediaType mediaType)
        {
            return ContentTypeMatches(mediaType);
        }

        private bool ContentTypeMatches(PollMediaType mediaType)
        {
            return ContentType switch
            {
                PollContentType.Image => mediaType == PollMediaType.Image,
                PollContentType.Video => mediaType == PollMediaType.Video,
                PollContentType.Audio => mediaType == PollMediaType.Audio,
                _ => false
            };
        }
    }
}
