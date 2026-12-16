using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Phew.Core.Models;
using Phew.Core.Services;
using Phew.Infrastructure.Services;

namespace Phew.Tests.Infrastructure;

public class FamilyMemberServiceTests : IDisposable
{
    private readonly TestDbContextFactory _dbFactory;
    private readonly FamilyMemberNotifier _notifier;
    private readonly FamilyMemberService _service;

    public FamilyMemberServiceTests()
    {
        _dbFactory = new TestDbContextFactory();
        _notifier = new FamilyMemberNotifier();
        _service = new FamilyMemberService(_dbFactory, _notifier);
    }

    public void Dispose()
    {
        _dbFactory.Dispose();
    }

    [Fact]
    public async Task CreateAndRename_ShouldTrimAndPreserveStableId()
    {
        var created = await _service.CreateAsync("  Ebba  ");
        created.Id.Should().BeGreaterThan(0);
        created.Name.Should().Be("Ebba");
        created.IsActive.Should().BeTrue();
        created.SortOrder.Should().Be(1);

        var renamed = await _service.RenameAsync(created.Id, "  Ebba K  ");
        renamed.Id.Should().Be(created.Id);
        renamed.Name.Should().Be("Ebba K");

        var all = await _service.GetAllAsync();
        all.Should().ContainSingle(m => m.Id == created.Id && m.Name == "Ebba K");
    }

    [Fact]
    public async Task CreateAsync_WhenDuplicateCaseInsensitive_ShouldThrowAndNotCreateDuplicate()
    {
        await _service.CreateAsync("Ebba");

        var actAscii = () => _service.CreateAsync("ebba");
        await actAscii.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*finns redan*");

        await _service.CreateAsync("Åsa");
        var actSwedish = () => _service.CreateAsync("åsa");
        await actSwedish.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*finns redan*");

        var all = await _service.GetAllAsync();
        all.Should().HaveCount(2);
    }

    [Fact]
    public async Task DatabaseConstraint_ShouldEnforceCaseInsensitiveUniqueness()
    {
        await _service.CreateAsync("Ebba");

        await using var db = _dbFactory.CreateDbContext();
        db.FamilyMembers.Add(new FamilyMember
        {
            Name = "EBBA",
            IsActive = true,
            SortOrder = 2,
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow
        });

        Func<Task> act = () => db.SaveChangesAsync();
        await act.Should().ThrowAsync<DbUpdateException>();
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\t\n")]
    public async Task CreateAndRename_WhenEmptyOrWhitespace_ShouldThrowArgumentException(string invalidName)
    {
        var createAct = () => _service.CreateAsync(invalidName);
        await createAct.Should().ThrowAsync<ArgumentException>();

        var member = await _service.CreateAsync("Erik");
        var renameAct = () => _service.RenameAsync(member.Id, invalidName);
        await renameAct.Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    public async Task CreateAsync_WhenExceedsMaxLength_ShouldThrowArgumentException()
    {
        var tooLong = new string('a', FamilyMember.MaxNameLength + 1);
        var act = () => _service.CreateAsync(tooLong);
        await act.Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    public async Task RenameAsync_AllowCaseOnlyChangeForSameMember()
    {
        var created = await _service.CreateAsync("ebba");
        var renamed = await _service.RenameAsync(created.Id, "Ebba");

        renamed.Id.Should().Be(created.Id);
        renamed.Name.Should().Be("Ebba");
    }

    [Fact]
    public async Task DeactivateAndReactivate_ShouldPreserveRecordAndSuggestReactivationOnCreate()
    {
        var member = await _service.CreateAsync("Anna");
        var deactivated = await _service.DeactivateAsync(member.Id);

        deactivated.Id.Should().Be(member.Id);
        deactivated.IsActive.Should().BeFalse();

        var activeOnly = await _service.GetAllAsync(includeInactive: false);
        activeOnly.Should().BeEmpty();

        var all = await _service.GetAllAsync(includeInactive: true);
        all.Should().ContainSingle(m => m.Id == member.Id && !m.IsActive);

        var createSameName = () => _service.CreateAsync("anna");
        await createSameName.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*inaktiv*Återaktivera*");

        var reactivated = await _service.ReactivateAsync(member.Id);
        reactivated.Id.Should().Be(member.Id);
        reactivated.IsActive.Should().BeTrue();

        (await _service.GetAllAsync(includeInactive: false))
            .Should().ContainSingle(m => m.Id == member.Id && m.IsActive);
    }

    [Fact]
    public async Task MoveAsync_ShouldReorderActiveMembersPredictably()
    {
        var first = await _service.CreateAsync("Anna");
        var second = await _service.CreateAsync("Erik");
        var third = await _service.CreateAsync("Ebba");

        var moved = await _service.MoveAsync(third.Id, -1);
        moved.Should().BeTrue();

        var active = await _service.GetAllAsync(includeInactive: false);
        active.Select(m => m.Name).Should().Equal("Anna", "Ebba", "Erik");
        active.Select(m => m.SortOrder).Should().Equal(1, 2, 3);
    }

    [Fact]
    public async Task Notifier_ShouldIncrementAndRaiseOnChangesOnly()
    {
        var receivedVersions = new List<long>();
        _notifier.OnChanged += v => receivedVersions.Add(v);

        var member = await _service.CreateAsync("Anna");
        await _service.RenameAsync(member.Id, "Anna-Karin");
        await _service.DeactivateAsync(member.Id);
        await _service.ReactivateAsync(member.Id);

        // No-op rename with identical casing/name should not notify
        await _service.RenameAsync(member.Id, "Anna-Karin");

        receivedVersions.Should().Equal(1, 2, 3, 4);
        _notifier.Version.Should().Be(4);
    }

    [Fact]
    public async Task DeleteAsync_ShouldPermanentlyRemoveActiveMember_AndAllowRecreatingName()
    {
        var member = await _service.CreateAsync("Anna");
        var versionBefore = _notifier.Version;

        var deleted = await _service.DeleteAsync(member.Id);

        deleted.Id.Should().Be(member.Id);
        deleted.Name.Should().Be("Anna");
        _notifier.Version.Should().Be(versionBefore + 1);

        var all = await _service.GetAllAsync(includeInactive: true);
        all.Should().BeEmpty();

        var recreated = await _service.CreateAsync("Anna");
        recreated.Id.Should().NotBe(member.Id);
        recreated.Name.Should().Be("Anna");
    }

    [Fact]
    public async Task DeleteAsync_WhenMemberIsInactive_ShouldPermanentlyRemoveRecord()
    {
        var member = await _service.CreateAsync("Erik");
        await _service.DeactivateAsync(member.Id);

        var deleted = await _service.DeleteAsync(member.Id);

        deleted.Id.Should().Be(member.Id);
        deleted.IsActive.Should().BeFalse();
        (await _service.GetAllAsync(includeInactive: true)).Should().BeEmpty();
    }

    [Fact]
    public async Task DeleteAsync_WhenMemberDoesNotExist_ShouldThrowKeyNotFoundAndNotNotify()
    {
        var versionBefore = _notifier.Version;

        var act = () => _service.DeleteAsync(9999);

        await act.Should().ThrowAsync<KeyNotFoundException>();
        _notifier.Version.Should().Be(versionBefore);
    }

    [Fact]
    public async Task DeleteAsync_ShouldLeaveCalendarEventsAndFreeTextNamesIntact()
    {
        var anna = await _service.CreateAsync("Anna");
        await using (var db = _dbFactory.CreateDbContext())
        {
            db.CalendarEvents.Add(new CalendarEvent
            {
                Title = "Fotboll",
                StartDate = new DateOnly(2026, 11, 21),
                IsAllDay = true,
                FamilyMembersCsv = "Anna, Erik",
                CreatedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow
            });
            await db.SaveChangesAsync();
        }

        await _service.DeleteAsync(anna.Id);

        await using var verifyDb = _dbFactory.CreateDbContext();
        var ev = await verifyDb.CalendarEvents.SingleAsync();
        ev.Title.Should().Be("Fotboll");
        ev.FamilyMembersCsv.Should().Be("Anna, Erik");
    }

    [Fact]
    public void Palette_ShouldHave12ApprovedColorsWithoutCopper()
    {
        FamilyMemberColorPalette.Options.Should().HaveCount(12);
        FamilyMemberColorPalette.Options.Select(o => o.Key).Should().NotContain("copper");
        FamilyMemberColorPalette.Options.Select(o => o.SwedishName).Should().NotContain("Koppar");
        FamilyMemberColorPalette.IsValidKey("copper").Should().BeFalse();
        FamilyMemberColorPalette.ResolveOrDefault("#7b9c85").Key.Should().Be("sage");
        FamilyMemberColorPalette.ResolveOrDefault("unknown").Key.Should().Be(FamilyMemberColorPalette.DefaultKey);
    }

    [Fact]
    public async Task CreateAsync_ShouldAssignUnusedColorsInPaletteOrder_AndAllowReuseWhenAll12Used()
    {
        var created = new List<FamilyMember>();
        for (int i = 1; i <= 14; i++)
        {
            created.Add(await _service.CreateAsync($"Medlem {i:00}"));
        }

        // First 12 members get distinct colors in palette order
        var expectedKeys = FamilyMemberColorPalette.Options.Select(o => o.Key).ToList();
        created.Take(12).Select(m => m.ColorKey).Should().Equal(expectedKeys);

        // Members 13 and 14 still succeed and reuse palette colors deterministically
        FamilyMemberColorPalette.IsValidKey(created[12].ColorKey).Should().BeTrue();
        FamilyMemberColorPalette.IsValidKey(created[13].ColorKey).Should().BeTrue();
    }

    [Fact]
    public async Task UpdateColorAsync_ShouldPersistColor_AllowDuplicates_AndNotAffectOtherMembers()
    {
        var anna = await _service.CreateAsync("Anna");
        var erik = await _service.CreateAsync("Erik");
        anna.ColorKey.Should().Be("sage");
        erik.ColorKey.Should().Be("lavender");

        var updatedAnna = await _service.UpdateColorAsync(anna.Id, "terracotta");
        updatedAnna.ColorKey.Should().Be("terracotta");

        // Explicit duplicate selection is allowed without changing the other member
        var updatedErik = await _service.UpdateColorAsync(erik.Id, "terracotta");
        updatedErik.ColorKey.Should().Be("terracotta");

        var all = await _service.GetAllAsync();
        all.Single(m => m.Id == anna.Id).ColorKey.Should().Be("terracotta");
        all.Single(m => m.Id == erik.Id).ColorKey.Should().Be("terracotta");
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("copper")]
    [InlineData("#123")]
    [InlineData("#12345678")]
    [InlineData("#12345g")]
    [InlineData("#fff;xx")]
    [InlineData("123456")]
    [InlineData("red")]
    [InlineData("unknown-key")]
    public async Task UpdateColorAsync_WhenInvalidColorKey_ShouldThrowArgumentExceptionAndNotPersist(string invalidColor)
    {
        var anna = await _service.CreateAsync("Anna");
        var versionBefore = _notifier.Version;

        var act = () => _service.UpdateColorAsync(anna.Id, invalidColor);

        await act.Should().ThrowAsync<ArgumentException>();
        _notifier.Version.Should().Be(versionBefore);
        (await _service.GetAllAsync()).Single(m => m.Id == anna.Id).ColorKey.Should().Be("sage");
    }

    [Fact]
    public async Task UpdateAsync_CustomColor_RoundTripsAndSupportsSubsequentEdits()
    {
        var anna = await _service.CreateAsync("Anna");
        await _service.UpdateAsync(anna.Id, anna.Name, "#AbC123", anna.Name, anna.ColorKey);
        var saved = (await _service.GetAllAsync()).Single(m => m.Id == anna.Id);
        saved.ColorKey.Should().Be("#abc123");
        FamilyMemberColorPalette.ResolveOrDefault(saved.ColorKey).Hex.Should().Be("#abc123");

        await _service.UpdateAsync(anna.Id, "Anja", "#ffffff", anna.Name, saved.ColorKey);
        var restored = await _service.UpdateAsync(anna.Id, "Anja", "indigo", "Anja", "#ffffff");
        restored.ColorKey.Should().Be("indigo");
    }

    [Fact]
    public async Task UpdateColorAsync_WhenUnchangedColor_ShouldNotWriteOrNotify()
    {
        var anna = await _service.CreateAsync("Anna");
        var versionAfterCreate = _notifier.Version;
        var updatedAtBefore = anna.UpdatedAt;

        var result = await _service.UpdateColorAsync(anna.Id, anna.ColorKey);

        result.ColorKey.Should().Be(anna.ColorKey);
        result.UpdatedAt.Should().Be(updatedAtBefore);
        _notifier.Version.Should().Be(versionAfterCreate);
    }

    [Fact]
    public async Task RenameDeactivateAndReactivate_ShouldPreserveColorKey()
    {
        var anna = await _service.CreateAsync("Anna");
        await _service.UpdateColorAsync(anna.Id, "turquoise");

        var renamed = await _service.RenameAsync(anna.Id, "Anna-Karin");
        renamed.ColorKey.Should().Be("turquoise");

        var deactivated = await _service.DeactivateAsync(anna.Id);
        deactivated.ColorKey.Should().Be("turquoise");

        var reactivated = await _service.ReactivateAsync(anna.Id);
        reactivated.ColorKey.Should().Be("turquoise");
    }

    [Fact]
    public async Task UpdateAsync_ShouldSupportNameOnly_ColorOnly_AndCombinedUpdates_WithSingleNotification()
    {
        var anna = await _service.CreateAsync("Anna");
        var v0 = _notifier.Version;

        // Name-only
        var nameUpdated = await _service.UpdateAsync(anna.Id, "Anna-Karin", anna.ColorKey, anna.Name, anna.ColorKey);
        nameUpdated.Name.Should().Be("Anna-Karin");
        nameUpdated.ColorKey.Should().Be("sage");
        _notifier.Version.Should().Be(v0 + 1);

        // Color-only
        var colorUpdated = await _service.UpdateAsync(anna.Id, "Anna-Karin", "lavender", "Anna-Karin", "sage");
        colorUpdated.Name.Should().Be("Anna-Karin");
        colorUpdated.ColorKey.Should().Be("lavender");
        _notifier.Version.Should().Be(v0 + 2);

        // Combined
        var bothUpdated = await _service.UpdateAsync(anna.Id, "Anneli", "turquoise", "Anna-Karin", "lavender");
        bothUpdated.Id.Should().Be(anna.Id);
        bothUpdated.Name.Should().Be("Anneli");
        bothUpdated.ColorKey.Should().Be("turquoise");
        _notifier.Version.Should().Be(v0 + 3);
    }

    [Fact]
    public async Task UpdateAsync_WhenValidationFails_ShouldPreventBothChanges()
    {
        var anna = await _service.CreateAsync("Anna");
        await _service.CreateAsync("Erik");
        var versionBefore = _notifier.Version;

        // Invalid name prevents color change
        var emptyAct = () => _service.UpdateAsync(anna.Id, "   ", "turquoise", "Anna", "sage");
        await emptyAct.Should().ThrowAsync<ArgumentException>();

        // Duplicate name prevents color change
        var dupAct = () => _service.UpdateAsync(anna.Id, "erik", "turquoise", "Anna", "sage");
        await dupAct.Should().ThrowAsync<InvalidOperationException>();

        // Invalid color prevents name change
        var badColorAct = () => _service.UpdateAsync(anna.Id, "Anneli", "copper", "Anna", "sage");
        await badColorAct.Should().ThrowAsync<ArgumentException>();

        _notifier.Version.Should().Be(versionBefore);
        var persisted = (await _service.GetAllAsync()).Single(m => m.Id == anna.Id);
        persisted.Name.Should().Be("Anna");
        persisted.ColorKey.Should().Be("sage");
    }

    [Fact]
    public async Task UpdateAsync_WhenNoOp_ShouldNotWriteOrNotify()
    {
        var anna = await _service.CreateAsync("Anna");
        var versionBefore = _notifier.Version;
        var updatedAtBefore = anna.UpdatedAt;

        var result = await _service.UpdateAsync(anna.Id, "  Anna  ", "sage", "Anna", "sage");

        result.UpdatedAt.Should().Be(updatedAtBefore);
        _notifier.Version.Should().Be(versionBefore);
    }

    [Fact]
    public async Task UpdateAsync_Concurrency_ShouldPreserveNonConflictingExternalChanges_AndRejectOverlappingConflicts()
    {
        var anna = await _service.CreateAsync("Anna");

        // Session B changes name to "Anna B" while Session A still had original ("Anna", "sage")
        await _service.UpdateAsync(anna.Id, "Anna B", "sage", "Anna", "sage");

        // Session A changes only color to "rose" -> must NOT overwrite "Anna B"
        var colorResult = await _service.UpdateAsync(anna.Id, "Anna", "rose", "Anna", "sage");
        colorResult.Name.Should().Be("Anna B");
        colorResult.ColorKey.Should().Be("rose");

        // Now Session C changes color to "teal" while Session D had ("Anna B", "rose")
        await _service.UpdateAsync(anna.Id, "Anna B", "teal", "Anna B", "rose");

        // Session D changes only name to "Anna D" -> must NOT overwrite "teal"
        var nameResult = await _service.UpdateAsync(anna.Id, "Anna D", "rose", "Anna B", "rose");
        nameResult.Name.Should().Be("Anna D");
        nameResult.ColorKey.Should().Be("teal");

        // Overlapping conflict: Session E had ("Anna D", "teal"), Session F changes name to "Anna F",
        // then Session E tries to change both name ("Anna E") and color ("ochre") -> rejected without partial save
        await _service.UpdateAsync(anna.Id, "Anna F", "teal", "Anna D", "teal");
        var conflictAct = () => _service.UpdateAsync(anna.Id, "Anna E", "ochre", "Anna D", "teal");
        await conflictAct.Should().ThrowAsync<FamilyMemberConcurrencyException>()
            .WithMessage("*annan enhet*");

        var finalMember = (await _service.GetAllAsync()).Single(m => m.Id == anna.Id);
        finalMember.Name.Should().Be("Anna F");
        finalMember.ColorKey.Should().Be("teal");
    }

    [Fact]
    public async Task UpdateAsync_WhenMemberMissing_ShouldThrowKeyNotFound()
    {
        var act = () => _service.UpdateAsync(99999, "Ny", "sage");
        await act.Should().ThrowAsync<KeyNotFoundException>();
    }
}
