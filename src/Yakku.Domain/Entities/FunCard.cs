namespace Yakku.Domain.Entities
{
    /// <summary>
    /// An admin-made just-for-fun card: the question and options users can pick up and answer. Unlike a
    /// <see cref="Check"/> it has no live week; it is available while active. Visual look comes from <see cref="CardTheme"/>.
    /// </summary>
    public class FunCard
    {
        public const int MinOptions = 2;
        public const int MaxOptions = 3;

        public Guid Id { get; private set; }

        public string Title { get; private set; } = string.Empty;
        public string Question { get; private set; } = string.Empty;
        public bool IsActive { get; private set; }

        public Guid? CardThemeId { get; private set; }
        public CardTheme? CardTheme { get; private set; }

        public DateTime CreatedAt { get; private set; }
        public DateTime UpdatedAt { get; private set; }

        public List<FunCardOption> Options { get; private set; } = new();
        public List<UserFunCard> UserFunCards { get; private set; } = new();

        private FunCard()
        {
        }

        public static FunCard Create(string title, string question, IEnumerable<string> options, Guid cardThemeId)
        {
            var now = DateTime.UtcNow;
            var card = new FunCard
            {
                Id = Guid.NewGuid(),
                Title = title,
                Question = question,
                IsActive = true,
                CardThemeId = cardThemeId,
                CreatedAt = now,
                UpdatedAt = now
            };
            card.ReplaceOptions(options);
            return card;
        }

        public void Update(string title, string question, bool isActive)
        {
            Title = title;
            Question = question;
            IsActive = isActive;
            UpdatedAt = DateTime.UtcNow;
        }

        /// <summary>Assigns the theme and snapshots its name into Title.</summary>
        public void AssignTheme(Guid cardThemeId, string title)
        {
            CardThemeId = cardThemeId;
            Title = title;
            UpdatedAt = DateTime.UtcNow;
        }

        public void ReplaceOptions(IEnumerable<string> options)
        {
            var texts = options.ToList();
            if (texts.Count is < MinOptions or > MaxOptions)
            {
                throw new ArgumentException($"A fun card needs {MinOptions} to {MaxOptions} options.", nameof(options));
            }

            Options.Clear();
            Options.AddRange(texts.Select((text, index) => FunCardOption.Create(Id, text, index + 1)));
            UpdatedAt = DateTime.UtcNow;
        }
    }
}
