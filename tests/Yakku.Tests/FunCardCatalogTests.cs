using Yakku.Domain.Entities;

namespace Yakku.Tests;

/// <summary>The fun card catalog is its own entity, separate from the weekly checks.</summary>
public class FunCardCatalogTests
{
    [Fact]
    public void ANewFunCard_IsActive_AndOwnsNumberedOptions()
    {
        var card = FunCard.Create("Heading", "Pick one?", ["Yes", "No", "Maybe"], Guid.NewGuid());

        Assert.True(card.IsActive);
        Assert.Equal([1, 2, 3], card.Options.Select(o => o.SortOrder));
        Assert.All(card.Options, option => Assert.Equal(card.Id, option.FunCardId));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void AFunCard_NeedsTwoOrThreeOptions(int count)
    {
        var options = Enumerable.Range(1, count).Select(i => $"Option {i}");

        Assert.Throws<ArgumentException>(() => FunCard.Create("Heading", "Question?", options, Guid.NewGuid()));
    }

    [Fact]
    public void UpdatingAFunCard_CanDeactivateIt()
    {
        var card = FunCard.Create("Heading", "Question?", ["A", "B"], Guid.NewGuid());

        card.Update("Heading", "Changed?", isActive: false);

        Assert.False(card.IsActive);
        Assert.Equal("Changed?", card.Question);
    }

    [Fact]
    public void AWeeklyCheck_AlwaysHasALiveWeek()
    {
        var week = new DateOnly(2026, 12, 7);

        var check = Check.Create(week, "Heading", "Question?", ["A", "B"], Guid.NewGuid());

        Assert.Equal(week, check.LiveWeekStart);
    }
}
