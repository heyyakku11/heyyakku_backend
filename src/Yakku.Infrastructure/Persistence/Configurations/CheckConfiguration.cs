using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Yakku.Domain;
using Yakku.Domain.Entities;
using Yakku.Domain.Enums;

namespace Yakku.Infrastructure.Persistence.Configurations
{
    internal class CheckConfiguration : IEntityTypeConfiguration<Check>
    {
        public void Configure(EntityTypeBuilder<Check> builder)
        {
            builder.ToTable("checks", table =>
            {
                // Weekly checks go live on a Monday.
                table.HasCheckConstraint(
                    "CK_checks_live_week_start",
                    "EXTRACT(ISODOW FROM \"live_week_start\") = 1");
            });
            builder.HasKey(x => x.Id);

            builder.Property(x => x.Id).HasColumnName("id");
            builder.Property(x => x.LiveWeekStart).HasColumnName("live_week_start").HasColumnType("date").IsRequired();
            builder.Property(x => x.Title).HasColumnName("title").HasMaxLength(100).IsRequired();
            builder.Property(x => x.Question).HasColumnName("question").HasMaxLength(ContentLengthLimits.MaxQuestionLength).IsRequired();
            builder.Property(x => x.IsActive).HasColumnName("is_active").IsRequired().HasDefaultValue(true);
            builder.Property(x => x.CreatedAt).HasColumnName("created_at").IsRequired().HasDefaultValueSql("now()");
            builder.Property(x => x.UpdatedAt).HasColumnName("updated_at").IsRequired().HasDefaultValueSql("now()");

            // Checks go live by week; within a week they are listed by creation time.
            builder.HasIndex(x => new { x.LiveWeekStart, x.CreatedAt })
                .HasDatabaseName("IX_checks_live_week_start_created_at");

            builder.Property(x => x.CardThemeId).HasColumnName("card_theme_id");
            builder.HasIndex(x => x.CardThemeId).HasDatabaseName("IX_checks_card_theme_id");

            builder.HasOne(x => x.CardTheme)
                .WithMany()
                .HasForeignKey(x => x.CardThemeId)
                .IsRequired(false)
                .OnDelete(DeleteBehavior.Restrict);
            builder.Navigation(x => x.CardTheme).AutoInclude();

            builder.HasMany(x => x.Options)
                .WithOne(x => x.Check)
                .HasForeignKey(x => x.CheckId)
                .OnDelete(DeleteBehavior.Cascade);
        }
    }

    internal class CheckOptionConfiguration : IEntityTypeConfiguration<CheckOption>
    {
        public void Configure(EntityTypeBuilder<CheckOption> builder)
        {
            builder.ToTable("check_options");
            builder.HasKey(x => x.Id);

            builder.Property(x => x.Id).HasColumnName("id");
            builder.Property(x => x.CheckId).HasColumnName("check_id").IsRequired();
            builder.Property(x => x.Text).HasColumnName("text").HasMaxLength(ContentLengthLimits.MaxAnswerLength).IsRequired();
            builder.Property(x => x.SortOrder).HasColumnName("sort_order").IsRequired();

            builder.HasIndex(x => new { x.CheckId, x.SortOrder })
                .IsUnique()
                .HasDatabaseName("IX_check_options_check_id_sort_order");

            // Alternate key lets votes reference (option, check) so an option must belong to the voted check.
            builder.HasAlternateKey(x => new { x.Id, x.CheckId });
        }
    }

    internal class UserCheckConfiguration : IEntityTypeConfiguration<UserCheck>
    {
        public void Configure(EntityTypeBuilder<UserCheck> builder)
        {
            builder.ToTable("user_checks", table =>
            {
                table.HasCheckConstraint(
                    "CK_user_checks_share_code_not_blank",
                    "char_length(btrim(\"share_code\")) > 0");
                table.HasCheckConstraint(
                    "CK_user_checks_status",
                    "\"status\" IN ('CREATED', 'ACTIVE', 'CLOSED', 'EXPIRED')");
            });
            builder.HasKey(x => x.Id);

            builder.Property(x => x.Id).HasColumnName("id");
            builder.Property(x => x.UserId).HasColumnName("user_id").IsRequired();
            builder.Property(x => x.CheckId).HasColumnName("check_id").IsRequired();
            builder.Property(x => x.ShareCode).HasColumnName("share_code").HasMaxLength(ShareCodeGenerator.MaxLength).IsRequired();
            builder.Property(x => x.CreatedAt).HasColumnName("created_at").IsRequired().HasDefaultValueSql("now()");
            builder.Property(x => x.Status)
                .HasColumnName("status")
                .HasUppercaseEnumConversion()
                .HasMaxLength(20)
                .IsRequired()
                .HasDefaultValue(CardStatus.Created)
                .HasSentinel(CardStatus.Created);
            builder.Property(x => x.ClosedAt).HasColumnName("closed_at");
            builder.Property(x => x.ExpiresAt).HasColumnName("expires_at");

            builder.HasIndex(x => new { x.UserId, x.CheckId })
                .IsUnique()
                .HasDatabaseName("IX_user_checks_user_id_check_id");
            builder.HasIndex(x => x.CheckId).HasDatabaseName("IX_user_checks_check_id");
            builder.HasIndex(x => x.ShareCode).IsUnique().HasDatabaseName("IX_user_checks_share_code");
            // Newest-first paging for "my checks" / "my asks" (user_id, created_at DESC).
            builder.HasIndex(x => new { x.UserId, x.CreatedAt })
                .HasDatabaseName("IX_user_checks_user_id_created_at");

            builder.HasOne(x => x.User)
                .WithMany()
                .HasForeignKey(x => x.UserId)
                .OnDelete(DeleteBehavior.Cascade);

            builder.HasOne(x => x.Check)
                .WithMany(x => x.UserChecks)
                .HasForeignKey(x => x.CheckId)
                .OnDelete(DeleteBehavior.Restrict);
        }
    }

    internal class UserCheckVoteConfiguration : IEntityTypeConfiguration<UserCheckVote>
    {
        public void Configure(EntityTypeBuilder<UserCheckVote> builder)
        {
            builder.ToTable("user_check_votes", table =>
            {
                table.HasCheckConstraint(
                    "CK_user_check_votes_one_choice",
                    """
                    ("check_option_id" IS NOT NULL AND "custom_answer" IS NULL)
                    OR
                    ("check_option_id" IS NULL AND "custom_answer" IS NOT NULL)
                    """);
                table.HasCheckConstraint(
                    "CK_user_check_votes_custom_answer_not_blank",
                    "\"custom_answer\" IS NULL OR char_length(btrim(\"custom_answer\")) > 0");
                table.HasCheckConstraint(
                    "CK_user_check_votes_reason_not_blank",
                    "\"reason\" IS NULL OR char_length(btrim(\"reason\")) > 0");
            });
            builder.HasKey(x => x.Id);

            builder.Property(x => x.Id).HasColumnName("id");
            builder.Property(x => x.UserCheckId).HasColumnName("user_check_id").IsRequired();
            builder.Property(x => x.CheckId).HasColumnName("check_id").IsRequired();
            builder.Property(x => x.CheckOptionId).HasColumnName("check_option_id");
            builder.Property(x => x.CustomAnswer).HasColumnName("custom_answer").HasColumnType("text");
            builder.Property(x => x.VoterId).HasColumnName("voter_id").IsRequired();
            builder.Property(x => x.VoterRole)
                .HasColumnName("voter_role")
                .HasUppercaseEnumConversion()
                .HasMaxLength(20)
                .IsRequired()
                .HasDefaultValue(VoterRole.User);
            builder.Property(x => x.Reason).HasColumnName("reason").HasColumnType("text");
            builder.Property(x => x.CreatedAt).HasColumnName("created_at").IsRequired().HasDefaultValueSql("now()");

            builder.HasIndex(x => new { x.UserCheckId, x.VoterId })
                .IsUnique()
                .HasDatabaseName("IX_user_check_votes_user_check_id_voter_id");
            builder.HasIndex(x => x.VoterId).HasDatabaseName("IX_user_check_votes_voter_id");
            builder.HasIndex(x => x.CheckOptionId).HasDatabaseName("IX_user_check_votes_check_option_id");

            builder.HasOne(x => x.UserCheck)
                .WithMany(x => x.Votes)
                .HasForeignKey(x => x.UserCheckId)
                .OnDelete(DeleteBehavior.Cascade);

            // voter_id holds a user id or a guest id (see voter_role), so it has no foreign key.

            // (check_option_id, check_id) guarantees the option belongs to the same check as the shared item.
            builder.HasOne(x => x.CheckOption)
                .WithMany(x => x.Votes)
                .HasForeignKey(x => new { x.CheckOptionId, x.CheckId })
                .HasPrincipalKey(x => new { x.Id, x.CheckId })
                .IsRequired(false)
                .OnDelete(DeleteBehavior.Restrict);
        }
    }

    internal class FunCardConfiguration : IEntityTypeConfiguration<FunCard>
    {
        public void Configure(EntityTypeBuilder<FunCard> builder)
        {
            builder.ToTable("fun_cards");
            builder.HasKey(x => x.Id);

            builder.Property(x => x.Id).HasColumnName("id");
            builder.Property(x => x.Title).HasColumnName("title").HasMaxLength(100).IsRequired();
            builder.Property(x => x.Question).HasColumnName("question").HasMaxLength(ContentLengthLimits.MaxQuestionLength).IsRequired();
            builder.Property(x => x.IsActive).HasColumnName("is_active").IsRequired().HasDefaultValue(true);
            builder.Property(x => x.CreatedAt).HasColumnName("created_at").IsRequired().HasDefaultValueSql("now()");
            builder.Property(x => x.UpdatedAt).HasColumnName("updated_at").IsRequired().HasDefaultValueSql("now()");

            builder.HasIndex(x => x.CreatedAt).HasDatabaseName("IX_fun_cards_created_at");

            builder.Property(x => x.CardThemeId).HasColumnName("card_theme_id");
            builder.HasIndex(x => x.CardThemeId).HasDatabaseName("IX_fun_cards_card_theme_id");

            builder.HasOne(x => x.CardTheme)
                .WithMany()
                .HasForeignKey(x => x.CardThemeId)
                .IsRequired(false)
                .OnDelete(DeleteBehavior.Restrict);
            builder.Navigation(x => x.CardTheme).AutoInclude();

            builder.HasMany(x => x.Options)
                .WithOne(x => x.FunCard)
                .HasForeignKey(x => x.FunCardId)
                .OnDelete(DeleteBehavior.Cascade);
        }
    }

    internal class FunCardOptionConfiguration : IEntityTypeConfiguration<FunCardOption>
    {
        public void Configure(EntityTypeBuilder<FunCardOption> builder)
        {
            builder.ToTable("fun_card_options");
            builder.HasKey(x => x.Id);

            builder.Property(x => x.Id).HasColumnName("id");
            builder.Property(x => x.FunCardId).HasColumnName("fun_card_id").IsRequired();
            builder.Property(x => x.Text).HasColumnName("text").HasMaxLength(ContentLengthLimits.MaxAnswerLength).IsRequired();
            builder.Property(x => x.SortOrder).HasColumnName("sort_order").IsRequired();

            builder.HasIndex(x => new { x.FunCardId, x.SortOrder })
                .IsUnique()
                .HasDatabaseName("IX_fun_card_options_fun_card_id_sort_order");

            // Alternate key lets votes reference (option, fun card) so an option must belong to the voted card.
            builder.HasAlternateKey(x => new { x.Id, x.FunCardId });
        }
    }

    internal class UserFunCardConfiguration : IEntityTypeConfiguration<UserFunCard>
    {
        public void Configure(EntityTypeBuilder<UserFunCard> builder)
        {
            builder.ToTable("user_fun_cards", table =>
            {
                table.HasCheckConstraint(
                    "CK_user_fun_cards_share_code_not_blank",
                    "char_length(btrim(\"share_code\")) > 0");
                table.HasCheckConstraint(
                    "CK_user_fun_cards_status",
                    "\"status\" IN ('DRAFT', 'ACTIVE', 'CLOSED', 'EXPIRED')");
            });
            builder.HasKey(x => x.Id);

            builder.Property(x => x.Id).HasColumnName("id");
            builder.Property(x => x.UserId).HasColumnName("user_id").IsRequired();
            builder.Property(x => x.FunCardId).HasColumnName("fun_card_id").IsRequired();
            builder.Property(x => x.ShareCode).HasColumnName("share_code").HasMaxLength(ShareCodeGenerator.MaxLength).IsRequired();
            builder.Property(x => x.CreatedAt).HasColumnName("created_at").IsRequired().HasDefaultValueSql("now()");
            builder.Property(x => x.Status)
                .HasColumnName("status")
                .HasUppercaseEnumConversion()
                .HasMaxLength(20)
                .IsRequired()
                .HasDefaultValue(CardStatus.Draft);
            builder.Property(x => x.ClosedAt).HasColumnName("closed_at");
            builder.Property(x => x.ExpiresAt).HasColumnName("expires_at");

            builder.HasIndex(x => new { x.UserId, x.FunCardId })
                .IsUnique()
                .HasDatabaseName("IX_user_fun_cards_user_id_fun_card_id");
            builder.HasIndex(x => x.FunCardId).HasDatabaseName("IX_user_fun_cards_fun_card_id");
            builder.HasIndex(x => x.ShareCode).IsUnique().HasDatabaseName("IX_user_fun_cards_share_code");
            // Newest-first paging for "my checks" / "my asks" (user_id, created_at DESC).
            builder.HasIndex(x => new { x.UserId, x.CreatedAt })
                .HasDatabaseName("IX_user_fun_cards_user_id_created_at");

            builder.HasOne(x => x.User)
                .WithMany()
                .HasForeignKey(x => x.UserId)
                .OnDelete(DeleteBehavior.Cascade);

            builder.HasOne(x => x.FunCard)
                .WithMany(x => x.UserFunCards)
                .HasForeignKey(x => x.FunCardId)
                .OnDelete(DeleteBehavior.Restrict);
        }
    }

    internal class UserFunCardVoteConfiguration : IEntityTypeConfiguration<UserFunCardVote>
    {
        public void Configure(EntityTypeBuilder<UserFunCardVote> builder)
        {
            builder.ToTable("user_fun_card_votes", table =>
            {
                table.HasCheckConstraint(
                    "CK_user_fun_card_votes_one_choice",
                    """
                    ("fun_card_option_id" IS NOT NULL AND "custom_answer" IS NULL)
                    OR
                    ("fun_card_option_id" IS NULL AND "custom_answer" IS NOT NULL)
                    """);
                table.HasCheckConstraint(
                    "CK_user_fun_card_votes_custom_answer_not_blank",
                    "\"custom_answer\" IS NULL OR char_length(btrim(\"custom_answer\")) > 0");
                table.HasCheckConstraint(
                    "CK_user_fun_card_votes_reason_not_blank",
                    "\"reason\" IS NULL OR char_length(btrim(\"reason\")) > 0");
            });
            builder.HasKey(x => x.Id);

            builder.Property(x => x.Id).HasColumnName("id");
            builder.Property(x => x.UserFunCardId).HasColumnName("user_fun_card_id").IsRequired();
            builder.Property(x => x.FunCardId).HasColumnName("fun_card_id").IsRequired();
            builder.Property(x => x.FunCardOptionId).HasColumnName("fun_card_option_id");
            builder.Property(x => x.CustomAnswer).HasColumnName("custom_answer").HasColumnType("text");
            builder.Property(x => x.VoterId).HasColumnName("voter_id").IsRequired();
            builder.Property(x => x.VoterRole)
                .HasColumnName("voter_role")
                .HasUppercaseEnumConversion()
                .HasMaxLength(20)
                .IsRequired()
                .HasDefaultValue(VoterRole.User);
            builder.Property(x => x.Reason).HasColumnName("reason").HasColumnType("text");
            builder.Property(x => x.CreatedAt).HasColumnName("created_at").IsRequired().HasDefaultValueSql("now()");

            builder.HasIndex(x => new { x.UserFunCardId, x.VoterId })
                .IsUnique()
                .HasDatabaseName("IX_user_fun_card_votes_user_fun_card_id_voter_id");
            builder.HasIndex(x => x.VoterId).HasDatabaseName("IX_user_fun_card_votes_voter_id");
            builder.HasIndex(x => x.FunCardOptionId).HasDatabaseName("IX_user_fun_card_votes_fun_card_option_id");

            builder.HasOne(x => x.UserFunCard)
                .WithMany(x => x.Votes)
                .HasForeignKey(x => x.UserFunCardId)
                .OnDelete(DeleteBehavior.Cascade);

            // voter_id holds a user id or a guest id (see voter_role), so it has no foreign key.

            // (check_option_id, check_id) guarantees the option belongs to the same check as the shared item.
            builder.HasOne(x => x.FunCardOption)
                .WithMany(x => x.Votes)
                .HasForeignKey(x => new { x.FunCardOptionId, x.FunCardId })
                .HasPrincipalKey(x => new { x.Id, x.FunCardId })
                .IsRequired(false)
                .OnDelete(DeleteBehavior.Restrict);
        }
    }
}
