namespace Yakku.Domain.Entities
{
    public class FunCardOption
    {
        public Guid Id { get; private set; }
        public Guid FunCardId { get; private set; }
        public string Text { get; private set; } = string.Empty;
        public int SortOrder { get; private set; }

        public FunCard FunCard { get; private set; } = null!;
        public List<UserFunCardVote> Votes { get; private set; } = new();

        private FunCardOption()
        {
        }

        public static FunCardOption Create(Guid funCardId, string text, int sortOrder)
        {
            return new FunCardOption { Id = Guid.NewGuid(), FunCardId = funCardId, Text = text, SortOrder = sortOrder };
        }
    }
}
