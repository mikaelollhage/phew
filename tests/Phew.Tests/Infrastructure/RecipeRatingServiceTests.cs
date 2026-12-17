using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Phew.Core.Models;
using Phew.Core.Services;
using Phew.Infrastructure.Data;
using Phew.Infrastructure.Services;

namespace Phew.Tests.Infrastructure;

public class RecipeRatingServiceTests : IDisposable
{
    private readonly TestDbContextFactory _dbFactory;
    private readonly RecipeRatingNotifier _ratingNotifier;
    private readonly FamilyMemberNotifier _memberNotifier;
    private readonly RecipeRatingService _ratingService;
    private readonly FamilyMemberService _memberService;
    private readonly RecipeService _recipeService;

    public RecipeRatingServiceTests()
    {
        _dbFactory = new TestDbContextFactory();
        using var db = _dbFactory.CreateDbContext();
        DbInitializer.InitializeAsync(db, NullLogger.Instance).GetAwaiter().GetResult();

        _ratingNotifier = new RecipeRatingNotifier();
        _memberNotifier = new FamilyMemberNotifier();
        _ratingService = new RecipeRatingService(_dbFactory, _ratingNotifier, logger: NullLogger<RecipeRatingService>.Instance);
        _memberService = new FamilyMemberService(_dbFactory, _memberNotifier, recipeRatingNotifier: _ratingNotifier);
        _recipeService = new RecipeService(_dbFactory, new MockImageStorageService(), NullLogger<RecipeService>.Instance);
    }

    public void Dispose() => _dbFactory.Dispose();

    private async Task<Recipe> CreateRecipeAsync(string title = "Testrecept")
    {
        return await _recipeService.CreateRecipeAsync(new Recipe { Title = title, Servings = 4 });
    }

    [Fact]
    public async Task SaveRatingsAsync_AppliesOnlyChanges_AndPreservesHiddenAndConcurrentVotes()
    {
        var recipe = await CreateRecipeAsync("Pasta");
        var other = await CreateRecipeAsync("Pizza");
        var anna = await _memberService.CreateAsync("Anna");
        var erik = await _memberService.CreateAsync("Erik");
        var maja = await _memberService.CreateAsync("Maja");
        var bo = await _memberService.CreateAsync("Bo");
        var ida = await _memberService.CreateAsync("Ida");
        await _ratingService.SetRatingAsync(recipe.Id, anna.Id, 1);
        await _ratingService.SetRatingAsync(recipe.Id, erik.Id, 2);
        await _ratingService.SetRatingAsync(recipe.Id, bo.Id, 5);
        await _memberService.DeactivateAsync(bo.Id);
        await _ratingService.SetRatingAsync(other.Id, anna.Id, 3);
        await _ratingService.SetRatingAsync(recipe.Id, ida.Id, 4);

        await using var db = _dbFactory.CreateDbContext();
        var untouched = db.RecipeRatings.AsNoTracking().Where(r =>
            r.RecipeId == other.Id || r.FamilyMemberId == bo.Id || r.FamilyMemberId == ida.Id)
            .Select(r => new { r.Id, r.Stars, r.CreatedAt, r.UpdatedAt });
        var before = await untouched.ToListAsync();
        var version = _ratingService.CurrentVersion;
        var changes = new Dictionary<int, int?> { [anna.Id] = null, [erik.Id] = 4, [maja.Id] = 3 };
        var result = await _ratingService.SaveRatingsAsync(recipe.Id, changes);
        result.Summary.Should().Be(new RecipeRatingSummary(4, 4));
        result.MemberRows.Single(r => r.FamilyMemberId == anna.Id).Stars.Should().BeNull();
        result.MemberRows.Single(r => r.FamilyMemberId == erik.Id).Stars.Should().Be(4);
        result.MemberRows.Single(r => r.FamilyMemberId == maja.Id).Stars.Should().Be(3);
        (await untouched.ToListAsync()).Should().BeEquivalentTo(before);
        _ratingService.CurrentVersion.Should().Be(version + 1);
        await _ratingService.SaveRatingsAsync(recipe.Id, changes);
        _ratingService.CurrentVersion.Should().Be(version + 1);
        var last = await _ratingService.SaveRatingsAsync(other.Id, new Dictionary<int, int?> { [anna.Id] = null });
        last.Summary.Should().Be(RecipeRatingSummary.Empty);
        (await db.RecipeRatings.AnyAsync(r => r.RecipeId == other.Id)).Should().BeFalse();
    }

    [Fact]
    public async Task SaveRatingsAsync_DatabaseFailure_RollsBackEarlierWrites()
    {
        var recipe = await CreateRecipeAsync();
        var anna = await _memberService.CreateAsync("Anna");
        var erik = await _memberService.CreateAsync("Erik");
        await _ratingService.SetRatingAsync(recipe.Id, anna.Id, 4);
        await _ratingService.SetRatingAsync(recipe.Id, erik.Id, 5);
        await using var db = _dbFactory.CreateDbContext();
        var before = await db.RecipeRatings.AsNoTracking().OrderBy(r => r.Id).ToListAsync();
        var version = _ratingService.CurrentVersion;
        // Force the second update to fail, regardless of which member EF updates first.
        await db.Database.ExecuteSqlRawAsync("""
            CREATE TRIGGER reject_second_vote BEFORE UPDATE ON RecipeRatings
            WHEN EXISTS (SELECT 1 FROM RecipeRatings WHERE Stars = 1)
            BEGIN SELECT RAISE(ABORT, 'test failure'); END;
            """);

        await Assert.ThrowsAsync<DbUpdateException>(() => _ratingService.SaveRatingsAsync(recipe.Id,
            new Dictionary<int, int?> { [anna.Id] = 1, [erik.Id] = 1 }));
        (await db.RecipeRatings.AsNoTracking().OrderBy(r => r.Id).ToListAsync()).Should().BeEquivalentTo(before);
        _ratingService.CurrentVersion.Should().Be(version);
    }

    [Fact]
    public async Task SaveRatingsAsync_InvalidOrInactiveMember_RejectsWholeBatch()
    {
        var recipe = await CreateRecipeAsync();
        var anna = await _memberService.CreateAsync("Anna");
        var erik = await _memberService.CreateAsync("Erik");
        await _ratingService.SetRatingAsync(recipe.Id, anna.Id, 4);
        await _ratingService.SetRatingAsync(recipe.Id, erik.Id, 5);
        await _memberService.DeactivateAsync(erik.Id);
        var version = _ratingService.CurrentVersion;
        await Assert.ThrowsAsync<KeyNotFoundException>(() => _ratingService.SaveRatingsAsync(recipe.Id,
            new Dictionary<int, int?> { [anna.Id] = 1, [erik.Id] = null }));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => _ratingService.SaveRatingsAsync(recipe.Id,
            new Dictionary<int, int?> { [anna.Id] = null, [erik.Id] = 0 }));
        (await _ratingService.GetSummaryAsync(recipe.Id)).Should().Be(new RecipeRatingSummary(4.5, 2));
        _ratingService.CurrentVersion.Should().Be(version);
    }

    [Fact]
    public async Task ClearRatingAsync_DeletesOnlySelectedVote_AndAllowsRerating()
    {
        var recipe = await CreateRecipeAsync("Pasta");
        var other = await CreateRecipeAsync("Pizza");
        var anna = await _memberService.CreateAsync("Anna");
        var erik = await _memberService.CreateAsync("Erik");
        var maja = await _memberService.CreateAsync("Maja");
        await _ratingService.SetRatingAsync(recipe.Id, anna.Id, 1);
        await _ratingService.SetRatingAsync(recipe.Id, erik.Id, 4);
        await _ratingService.SetRatingAsync(recipe.Id, maja.Id, 5);
        await _ratingService.SetRatingAsync(other.Id, anna.Id, 2);
        await _memberService.DeactivateAsync(maja.Id);

        var version = _ratingService.CurrentVersion;
        var result = await _ratingService.ClearRatingAsync(recipe.Id, anna.Id);
        result.Summary.Should().Be(new RecipeRatingSummary(4.5, 2));
        result.MemberRows.Single(r => r.FamilyMemberId == anna.Id).Stars.Should().BeNull();
        result.MemberRows.Single(r => r.FamilyMemberId == erik.Id).Stars.Should().Be(4);
        result.MemberRows.Should().NotContain(r => r.FamilyMemberId == maja.Id);
        _ratingService.CurrentVersion.Should().Be(version + 1);

        var repeated = await _ratingService.ClearRatingAsync(recipe.Id, anna.Id);
        repeated.Should().BeEquivalentTo(result);
        _ratingService.CurrentVersion.Should().Be(version + 1);
        await using var db = _dbFactory.CreateDbContext();
        (await db.RecipeRatings.CountAsync(r => r.RecipeId == recipe.Id)).Should().Be(2);
        (await _ratingService.GetSummaryAsync(other.Id)).Should().Be(new RecipeRatingSummary(2, 1));

        var last = await _ratingService.ClearRatingAsync(other.Id, anna.Id);
        last.Summary.Should().Be(RecipeRatingSummary.Empty);
        (await db.RecipeRatings.AnyAsync(r => r.RecipeId == other.Id)).Should().BeFalse();
        (await _ratingService.SetRatingAsync(other.Id, anna.Id, 3)).Should().Be(new RecipeRatingSummary(3, 1));
    }

    [Fact]
    public async Task SetRatingAsync_ShouldCreateAndUpdateRating_AndEnforceOneRatingPerMemberPerRecipe()
    {
        var recipe = await CreateRecipeAsync("Pannkakor");
        var anna = await _memberService.CreateAsync("Anna");
        var erik = await _memberService.CreateAsync("Erik");

        var s1 = await _ratingService.SetRatingAsync(recipe.Id, anna.Id, 4);
        s1.VoteCount.Should().Be(1);
        s1.AverageStars.Should().Be(4.0);

        // Updating Anna's rating should overwrite rather than add a second row
        var s2 = await _ratingService.SetRatingAsync(recipe.Id, anna.Id, 5);
        s2.VoteCount.Should().Be(1);
        s2.AverageStars.Should().Be(5.0);

        // Adding Erik's rating should not affect Anna's rating
        var s3 = await _ratingService.SetRatingAsync(recipe.Id, erik.Id, 3);
        s3.VoteCount.Should().Be(2);
        s3.AverageStars.Should().Be(4.0);

        await using var db = _dbFactory.CreateDbContext();
        var rows = await db.RecipeRatings.Where(r => r.RecipeId == recipe.Id).ToListAsync();
        rows.Should().HaveCount(2);
        rows.Single(r => r.FamilyMemberId == anna.Id).Stars.Should().Be(5);
        rows.Single(r => r.FamilyMemberId == erik.Id).Stars.Should().Be(3);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(6)]
    public async Task SetRatingAsync_InvalidStars_ShouldThrowArgumentOutOfRangeException(int invalidStars)
    {
        var recipe = await CreateRecipeAsync("Soppa");
        var anna = await _memberService.CreateAsync("Anna");

        var act = async () => await _ratingService.SetRatingAsync(recipe.Id, anna.Id, invalidStars);
        await act.Should().ThrowAsync<ArgumentOutOfRangeException>();
    }

    [Fact]
    public async Task GetSummaryAsync_UnratedRecipe_ShouldReturnEmptySummary()
    {
        var recipe = await CreateRecipeAsync("Obetygsatt");
        var summary = await _ratingService.GetSummaryAsync(recipe.Id);

        summary.HasRatings.Should().BeFalse();
        summary.VoteCount.Should().Be(0);
        summary.AverageStars.Should().BeNull();
        summary.FormatBadgeText().Should().Be("Betygsätt");
    }

    [Fact]
    public void RecipeRatingSummary_ShouldFormatSwedishAverageAndSingularPluralVotes()
    {
        var oneVote = RecipeRatingSummary.FromRatings([new RecipeRating { Stars = 5 }]);
        oneVote.FormatBadgeText().Should().Be("5,0 (1 röst)");

        var threeVotes = RecipeRatingSummary.FromRatings([
            new RecipeRating { Stars = 5 },
            new RecipeRating { Stars = 4 },
            new RecipeRating { Stars = 4 }
        ]);
        threeVotes.FormatAverageSwedish().Should().Be("4,3");
        threeVotes.FormatBadgeText().Should().Be("4,3 (3 röster)");
    }

    [Fact]
    public async Task GetModalDataAsync_ShouldReturnAllActiveMembersInOrder_WithUnratedMembersHavingNullStars()
    {
        var recipe = await CreateRecipeAsync("Lasagne");
        var anna = await _memberService.CreateAsync("Anna");
        var erik = await _memberService.CreateAsync("Erik");
        var lisa = await _memberService.CreateAsync("Lisa");
        await _memberService.DeactivateAsync(lisa.Id);

        await _ratingService.SetRatingAsync(recipe.Id, anna.Id, 5);

        var modalData = await _ratingService.GetModalDataAsync(recipe.Id);
        modalData.Summary.VoteCount.Should().Be(1);
        modalData.Summary.AverageStars.Should().Be(5.0);
        modalData.MemberRows.Should().HaveCount(2);
        modalData.MemberRows[0].FamilyMemberName.Should().Be("Anna");
        modalData.MemberRows[0].Stars.Should().Be(5);
        modalData.MemberRows[1].FamilyMemberName.Should().Be("Erik");
        modalData.MemberRows[1].Stars.Should().BeNull();
    }

    [Fact]
    public async Task RenameFamilyMember_ShouldPreserveRatings()
    {
        var recipe = await CreateRecipeAsync("Tacos");
        var anna = await _memberService.CreateAsync("Anna");
        await _ratingService.SetRatingAsync(recipe.Id, anna.Id, 4);

        await _memberService.RenameAsync(anna.Id, "Anna-Karin");

        var modalData = await _ratingService.GetModalDataAsync(recipe.Id);
        modalData.Summary.VoteCount.Should().Be(1);
        modalData.Summary.AverageStars.Should().Be(4.0);
        modalData.MemberRows.Should().ContainSingle(r => r.FamilyMemberName == "Anna-Karin" && r.Stars == 4);
    }

    [Fact]
    public async Task DeleteFamilyMember_ShouldRemoveTheirRatings_WithoutDeletingRecipes()
    {
        var recipe = await CreateRecipeAsync("Köttbullar");
        var anna = await _memberService.CreateAsync("Anna");
        var erik = await _memberService.CreateAsync("Erik");
        await _ratingService.SetRatingAsync(recipe.Id, anna.Id, 5);
        await _ratingService.SetRatingAsync(recipe.Id, erik.Id, 3);

        await _memberService.DeleteAsync(anna.Id);

        var loadedRecipe = await _recipeService.GetRecipeByIdAsync(recipe.Id);
        loadedRecipe.Should().NotBeNull();
        loadedRecipe!.Ratings.Should().ContainSingle(r => r.FamilyMemberId == erik.Id && r.Stars == 3);

        var summary = await _ratingService.GetSummaryAsync(recipe.Id);
        summary.VoteCount.Should().Be(1);
        summary.AverageStars.Should().Be(3.0);
    }

    [Fact]
    public async Task DeleteRecipe_ShouldRemoveItsRatings_WithoutDeletingFamilyMembers()
    {
        var recipe = await CreateRecipeAsync("Wok");
        var anna = await _memberService.CreateAsync("Anna");
        await _ratingService.SetRatingAsync(recipe.Id, anna.Id, 5);

        await _recipeService.DeleteRecipeAsync(recipe.Id);

        await using var db = _dbFactory.CreateDbContext();
        (await db.RecipeRatings.Where(r => r.RecipeId == recipe.Id).CountAsync()).Should().Be(0);
        (await db.FamilyMembers.AnyAsync(m => m.Id == anna.Id)).Should().BeTrue();
    }
}
