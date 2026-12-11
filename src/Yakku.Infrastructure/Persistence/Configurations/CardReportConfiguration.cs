using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Yakku.Domain.Entities;

namespace Yakku.Infrastructure.Persistence.Configurations
{
    internal class CardReportConfiguration : IEntityTypeConfiguration<CardReport>
    {
        public void Configure(EntityTypeBuilder<CardReport> builder)
        {
            builder.ToTable("card_reports");
            builder.HasKey(x => x.Id);

            builder.Property(x => x.Id).HasColumnName("id");
            builder.Property(x => x.ShareCode).HasColumnName("share_code").IsRequired().HasMaxLength(64);
            builder.Property(x => x.CardType).HasColumnName("card_type").IsRequired();
            builder.Property(x => x.CardId).HasColumnName("card_id").IsRequired();
            builder.Property(x => x.Reason).HasColumnName("reason").IsRequired().HasMaxLength(CardReport.MaxReasonLength);
            builder.Property(x => x.CreatedAt).HasColumnName("created_at").IsRequired();

            builder.HasIndex(x => x.CardId).HasDatabaseName("IX_card_reports_card_id");
        }
    }
}
