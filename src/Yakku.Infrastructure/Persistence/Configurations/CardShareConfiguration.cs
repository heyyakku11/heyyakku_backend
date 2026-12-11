using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Yakku.Domain.Entities;

namespace Yakku.Infrastructure.Persistence.Configurations
{
    /// <summary>The share counters of every card, one row per card, keyed by the card's share code.</summary>
    internal class CardShareConfiguration : IEntityTypeConfiguration<CardShare>
    {
        public void Configure(EntityTypeBuilder<CardShare> builder)
        {
            builder.ToTable("card_shares", table =>
            {
                table.HasCheckConstraint(
                    "CK_card_shares_card_type",
                    "\"card_type\" IN ('POLL', 'CHECK', 'PERSONALITY', 'FUNCARD')");
                table.HasCheckConstraint(
                    "CK_card_shares_counts",
                    "\"instagram\" >= 0 AND \"whatsapp\" >= 0 AND \"facebook\" >= 0 AND \"snapchat\" >= 0");
            });

            builder.HasKey(x => x.ShareCode);

            builder.Property(x => x.ShareCode)
                .HasColumnName("share_code")
                .HasMaxLength(ShareCodeGenerator.MaxLength)
                .ValueGeneratedNever()
                .IsRequired();
            builder.Property(x => x.UserId).HasColumnName("user_id").IsRequired();
            builder.Property(x => x.CardId).HasColumnName("card_id").IsRequired();
            builder.Property(x => x.CardType)
                .HasColumnName("card_type")
                .HasUppercaseEnumConversion()
                .HasMaxLength(20)
                .IsRequired();

            builder.Property(x => x.Instagram).HasColumnName("instagram").IsRequired().HasDefaultValue(0);
            builder.Property(x => x.Whatsapp).HasColumnName("whatsapp").IsRequired().HasDefaultValue(0);
            builder.Property(x => x.Facebook).HasColumnName("facebook").IsRequired().HasDefaultValue(0);
            builder.Property(x => x.Snapchat).HasColumnName("snapchat").IsRequired().HasDefaultValue(0);

            builder.Property(x => x.UpdatedAt)
                .HasColumnName("updated_at")
                .IsRequired()
                .HasDefaultValueSql("now()");

            // One row per card.
            builder.HasIndex(x => new { x.CardType, x.CardId })
                .IsUnique()
                .HasDatabaseName("IX_card_shares_card_type_card_id");
            builder.HasIndex(x => x.UserId)
                .HasDatabaseName("IX_card_shares_user_id");

            builder.HasOne<User>()
                .WithMany()
                .HasForeignKey(x => x.UserId)
                .OnDelete(DeleteBehavior.Cascade);

            // The share code registry row goes when the card is deleted, and takes the counters with it.
            builder.HasOne<ShareCode>()
                .WithOne()
                .HasForeignKey<CardShare>(x => x.ShareCode)
                .OnDelete(DeleteBehavior.Cascade);
        }
    }
}
