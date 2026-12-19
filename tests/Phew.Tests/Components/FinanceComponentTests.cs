using System.Net;
using System.Net.Http.Json;
using Bunit;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.FluentUI.AspNetCore.Components;
using Phew.Client.Components.Finance;
using Phew.Client.Components.Layout;
using Phew.Client.Pages;
using Phew.Client.Services;
using Phew.Core.Interfaces;
using Phew.Core.Models;

namespace Phew.Tests.Components;

public class FinanceComponentTests : TestContext
{
    public FinanceComponentTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddFluentUIComponents();
    }

    [Fact]
    public void NavMenu_ShouldContainHouseholdFinanceEntry()
    {
        var cut = RenderComponent<NavMenu>();

        var financeLink = cut.FindAll("a.nav-link-custom")
            .FirstOrDefault(a => a.GetAttribute("href") == "finances");

        financeLink.Should().NotBeNull();
        financeLink!.TextContent.Should().Contain("Ekonomi");
    }

    [Fact]
    public void ExpenseFormModal_NewExpense_ShouldNotDefaultCategoryAndShouldRequireCategory()
    {
        ExpenseDraft? submitted = null;
        var categories = new List<ExpenseCategoryDto>
        {
            new() { Id = 1, Key = "housing", Name = "Boende", IconKey = "home" },
            new() { Id = 2, Key = "groceries", Name = "Mat & livsmedel", IconKey = "cart" }
        };

        var cut = RenderComponent<ExpenseFormModal>(parameters => parameters
            .Add(p => p.IsVisible, true)
            .Add(p => p.IsEditMode, false)
            .Add(p => p.InitialDraft, ExpenseDraft.CreateDefault(new DateOnly(2026, 12, 18), defaultCategoryId: null))
            .Add(p => p.Categories, categories)
            .Add(p => p.MerchantSuggestions, new List<string> { "ICA Maxi", "Willys" })
            .Add(p => p.OnSubmit, draft =>
            {
                submitted = draft;
                return Task.CompletedTask;
            }));

        // Verify refined form attributes
        var amountInput = cut.Find("#expense-amount-input");
        amountInput.GetAttribute("placeholder").Should().Be("0,00");
        amountInput.GetAttribute("inputmode").Should().Be("decimal");
        cut.Find("label[for='expense-merchant-input']").TextContent.Should().Be("Butik / mottagare");
        cut.Find("#expense-notes-input").GetAttribute("rows").Should().Be("2");
        cut.FindAll("#expense-form-delete-btn").Should().BeEmpty();

        // Category must initially have no selection ("Välj kategori...")
        cut.Find("#expense-category-select").GetAttribute("value").Should().BeEmpty();

        // Submit with amount but no category -> must fail category validation
        amountInput.Input("249,50");
        cut.Find("#expense-form-body").Submit();
        cut.Markup.Should().Contain("Välj en kategori");
        cut.Find("#expense-category-select").GetAttribute("aria-invalid").Should().Be("true");
        cut.Find("#expense-category-select").ClassList.Should().Contain("form-input-invalid");
        submitted.Should().BeNull();

        // Selecting a valid category must clear the error and invalid styling immediately without another submit
        cut.Find("#expense-category-select").Change("2");
        cut.Markup.Should().NotContain("Välj en kategori");
        cut.Find("#expense-category-select").GetAttribute("aria-invalid").Should().BeNull();
        cut.Find("#expense-category-select").ClassList.Should().NotContain("form-input-invalid");

        // Invalid amount -> error appears; correcting amount clears it immediately
        cut.Find("#expense-amount-input").Input("-10");
        cut.Find("#expense-form-body").Submit();
        cut.Markup.Should().Contain("Beloppet måste vara större än 0 kr.");
        submitted.Should().BeNull();

        cut.Find("#expense-amount-input").Input("249,50");
        cut.Markup.Should().NotContain("Beloppet måste vara större än 0 kr.");

        // Search merchant via autocomplete and submit
        cut.Find("#expense-merchant-input").Input("ica");
        cut.FindAll("#expense-merchant-autocomplete-list button.finance-autocomplete-item")
            .First(b => b.TextContent.Contains("ICA Maxi")).Click();
        cut.FindAll("#expense-merchant-autocomplete-list").Should().BeEmpty();
        cut.Find("#expense-form-body").Submit();

        submitted.Should().NotBeNull();
        submitted!.Amount.Should().Be(249.50m);
        submitted.Merchant.Should().Be("ICA Maxi");
        submitted.CategoryId.Should().Be(2);
        submitted.Date.Should().Be(new DateOnly(2026, 12, 18));
    }

    [Fact]
    public async Task ExpenseFormModal_EditMode_ShouldPreserveCategoryAndSupportDeleteConfirmAndCancel()
    {
        var deleted = false;
        var cancelled = false;
        var categories = new List<ExpenseCategoryDto>
        {
            new() { Id = 1, Key = "housing", Name = "Boende", IconKey = "home" },
            new() { Id = 2, Key = "groceries", Name = "Mat & livsmedel", IconKey = "cart" }
        };

        var cut = RenderComponent<ExpenseFormModal>(parameters => parameters
            .Add(p => p.IsVisible, true)
            .Add(p => p.IsEditMode, true)
            .Add(p => p.InitialDraft, new ExpenseDraft
            {
                Amount = 842m,
                Date = new DateOnly(2026, 12, 18),
                Merchant = "ICA Maxi",
                CategoryId = 2,
                Notes = "Veckohandling"
            })
            .Add(p => p.Categories, categories)
            .Add(p => p.OnDelete, () =>
            {
                deleted = true;
                return Task.CompletedTask;
            })
            .Add(p => p.OnCancel, () => { cancelled = true; }));

        cut.Find("#expense-category-select").GetAttribute("value").Should().Be("2");
        cut.Find("#expense-form-delete-btn").TextContent.Should().Contain("Ta bort utgift");

        // Edit amount before opening delete confirmation
        cut.Find("#expense-amount-input").Input("999");

        // Click delete -> opens ConfirmDialog
        cut.Find("#expense-form-delete-btn").Click();
        cut.Markup.Should().Contain("Ta bort utgift?");

        // Dismissing via Back while ConfirmDialog is open closes ONLY ConfirmDialog and preserves edited input
        await cut.InvokeAsync(() => cut.Instance.DismissExpenseFormAsync());
        cut.Markup.Should().NotContain("Ta bort utgift?");
        cancelled.Should().BeFalse();
        cut.Find("#expense-amount-input").GetAttribute("value").Should().Be("999");

        // Re-open delete confirmation and confirm deletion
        cut.Find("#expense-form-delete-btn").Click();
        cut.FindAll("button.btn-danger-custom").First(b => b.TextContent.Contains("Ta bort")).Click();
        deleted.Should().BeTrue();
    }

    [Fact]
    public void FinancePage_ShouldRenderCompactLayoutCollapsedFiltersAndFloatingSuccessFeedback()
    {
        var overview = CreateSampleOverview(expenseCount: 2);
        var deleteCalled = false;
        var lastRequestUri = string.Empty;

        var handler = new StubHttpMessageHandler(req =>
        {
            lastRequestUri = req.RequestUri?.PathAndQuery ?? string.Empty;
            if (req.Method == HttpMethod.Delete && lastRequestUri.StartsWith("/api/v1/finance/expenses/", StringComparison.Ordinal))
            {
                deleteCalled = true;
                return new HttpResponseMessage(HttpStatusCode.OK);
            }

            if (lastRequestUri.Contains("categoryId=2", StringComparison.Ordinal))
            {
                var filtered = CreateSampleOverview(expenseCount: 1);
                filtered.HasActiveFilters = true;
                filtered.FilteredExpenseCount = 1;
                filtered.FilteredTotalAmount = 842.50m;
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(filtered) };
            }

            return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(overview) };
        });

        var notifications = RegisterFinanceServices(handler);
        var cut = RenderComponent<FinancePage>();

        cut.WaitForAssertion(() =>
        {
            // Capitalized Swedish month heading, compact summary without disclaimer, compact clickable rows
            cut.Find("#finance-selected-month-label").TextContent.Should().Be("December 2026");
            cut.FindAll("#finance-return-current-month-btn").Should().BeEmpty();
            cut.Find("#finance-month-total").TextContent.Should().Contain("1\u00A0250,50\u00A0kr");
            cut.Find("#finance-month-count").TextContent.Trim().Should().Be("2");
            cut.Markup.Should().NotContain("utgör inte nödvändigtvis hushållets fullständiga utgifter");

            // Filter panel is collapsed by default
            cut.Find("#finance-filters-toggle").GetAttribute("aria-expanded").Should().Be("false");
            cut.FindAll("#finance-filters-panel").Should().BeEmpty();

            // Compact clickable expense rows without separate edit/delete buttons
            cut.FindAll("button.finance-expense-row").Should().HaveCount(2);
            cut.FindAll("button.finance-row-action-danger").Should().BeEmpty();
        });

        // Clicking a category breakdown row activates filter WITHOUT expanding filter panel
        cut.FindAll("button.finance-breakdown-row").First().Click();
        cut.WaitForAssertion(() =>
        {
            cut.Find("#finance-filters-toggle").GetAttribute("aria-expanded").Should().Be("false");
            cut.Find("#finance-active-filter-badge").TextContent.Should().Contain("1 aktivt");
            cut.Find("#finance-active-filter-summary").TextContent.Should().Contain("Mat & livsmedel");
            cut.FindAll("#finance-reset-filters-btn").Should().ContainSingle();
        });

        // Expand and collapse filter panel -> active filter persists
        cut.Find("#finance-filters-toggle").Click();
        cut.Find("#finance-filters-toggle").GetAttribute("aria-expanded").Should().Be("true");
        cut.FindAll("#finance-filters-panel").Should().ContainSingle();
        cut.Find("#finance-filters-toggle").Click();
        cut.Find("#finance-filters-toggle").GetAttribute("aria-expanded").Should().Be("false");
        cut.Find("#finance-active-filter-badge").TextContent.Should().Contain("1 aktivt");

        // Clearing filters from collapsed header restores unfiltered list
        cut.Find("#finance-reset-filters-btn").Click();
        cut.WaitForAssertion(() =>
        {
            cut.FindAll("#finance-active-filter-badge").Should().BeEmpty();
            cut.FindAll("button.finance-expense-row").Should().HaveCount(2);
        });

        // Click an expense row -> opens edit dialog with notes and delete option
        cut.FindAll("button.finance-expense-row").First().Click();
        cut.Find("#expense-form-dialog-title").TextContent.Should().Contain("Redigera utgift");
        cut.Find("#expense-notes-input").GetAttribute("value").Should().Be("Veckohandling");

        // Delete inside modal -> ConfirmDialog -> Confirm -> floating ContextualFeedback, NOT AppNotificationService
        cut.Find("#expense-form-delete-btn").Click();
        cut.FindAll("button.btn-danger-custom").First(b => b.TextContent.Contains("Ta bort")).Click();
        cut.WaitForAssertion(() =>
        {
            deleteCalled.Should().BeTrue();
            notifications.HasNotification.Should().BeFalse();
            cut.Find(".rb-feedback-floating").TextContent.Should().Contain("Utgiften har tagits bort.");
        });
    }

    [Fact]
    public void FinancePage_With30PlusExpensesLongMerchantsAndLargeAmounts_ShouldRenderCleanly()
    {
        var overview = CreateSampleOverview(expenseCount: 32);
        var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(overview)
        });

        RegisterFinanceServices(handler);
        var cut = RenderComponent<FinancePage>();

        cut.WaitForAssertion(() =>
        {
            cut.FindAll("button.finance-expense-row").Should().HaveCount(32);
            cut.Markup.Should().Contain("Utan butik");
            cut.Markup.Should().Contain("Mycket Långt Butiksnamn");
            cut.Markup.Should().Contain("125\u00A0450,75\u00A0kr");
        });
    }

    [Fact]
    public void FinancePage_EmptyStates_ShouldDistinguishZeroExpensesAndNoFilterMatches()
    {
        var emptyOverview = new FinanceOverviewDto
        {
            Year = 2026,
            Month = 12,
            MonthTotalAmount = 0m,
            MonthExpenseCount = 0,
            Categories = new List<ExpenseCategoryDto>
            {
                new() { Id = 2, Key = "groceries", Name = "Mat & livsmedel", IconKey = "cart", ColorHex = "#2a9d8f" }
            }
        };

        var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(emptyOverview)
        });

        RegisterFinanceServices(handler);
        var cut = RenderComponent<FinancePage>();

        cut.WaitForAssertion(() =>
        {
            cut.Markup.Should().Contain("Inga utgifter registrerade");
        });

        // Expand filter, select category -> filtered empty state
        cut.Find("#finance-filters-toggle").Click();
        cut.Find("#finance-filter-category").Change("2");

        cut.WaitForAssertion(() =>
        {
            cut.Markup.Should().Contain("Inga utgifter matchar filtret");
            cut.Markup.Should().Contain("Rensa filter");
        });
    }

    [Fact]
    public void FinancePage_ReturnToCurrentMonth_ShouldShowOnlyOnOtherMonthsAndNavigateBack()
    {
        var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(CreateSampleOverview(expenseCount: 1))
        });

        RegisterFinanceServices(handler);
        var cut = RenderComponent<FinancePage>();

        cut.WaitForAssertion(() =>
        {
            cut.Find("#finance-selected-month-label").TextContent.Should().Be("December 2026");
            cut.FindAll("#finance-return-current-month-btn").Should().BeEmpty();
        });

        // Navigate to next month (Januari 2027) -> return button appears
        cut.Find("#finance-next-month-btn").Click();
        cut.WaitForAssertion(() =>
        {
            cut.Find("#finance-selected-month-label").TextContent.Should().Be("Januari 2027");
            var returnBtn = cut.Find("#finance-return-current-month-btn");
            returnBtn.TextContent.Should().Contain("Gå till aktuell månad");
        });

            // Click return button -> returns to December 2026 and hides button
        cut.Find("#finance-return-current-month-btn").Click();
        cut.WaitForAssertion(() =>
        {
            cut.Find("#finance-selected-month-label").TextContent.Should().Be("December 2026");
            cut.FindAll("#finance-return-current-month-btn").Should().BeEmpty();
        });
    }

    [Fact]
    public void ExpenseFormModal_RegistryAutoCategorizationAndUnknownMerchantHint_ShouldWork()
    {
        ExpenseDraft? submitted = null;
        var categories = new List<ExpenseCategoryDto>
        {
            new() { Id = 1, Key = "housing", Name = "Boende", IconKey = "home" },
            new() { Id = 2, Key = "groceries", Name = "Mat & livsmedel", IconKey = "cart" },
            new() { Id = 8, Key = "restaurants-entertainment", Name = "Restaurang & nöje", IconKey = "food" }
        };
        var activeMerchants = new List<MerchantSuggestionDto>
        {
            new() { Id = 10, Name = "IKEA", DefaultCategoryId = 1, DefaultCategoryName = "Boende", Aliases = ["IKEA Malmö"] },
            new() { Id = 11, Name = "Willys", DefaultCategoryId = 2, DefaultCategoryName = "Mat & livsmedel" }
        };

        var cut = RenderComponent<ExpenseFormModal>(parameters => parameters
            .Add(p => p.IsVisible, true)
            .Add(p => p.IsEditMode, false)
            .Add(p => p.InitialDraft, ExpenseDraft.CreateDefault(new DateOnly(2026, 12, 18), defaultCategoryId: null))
            .Add(p => p.Categories, categories)
            .Add(p => p.ActiveMerchants, activeMerchants)
            .Add(p => p.OnSubmit, draft =>
            {
                submitted = draft;
                return Task.CompletedTask;
            }));

        // Empty input -> no hint
        cut.FindAll("#expense-new-merchant-hint").Should().BeEmpty();

        // Typing an unknown merchant shows the unobtrusive Swedish hint and no chips
        cut.FindAll("button.finance-merchant-chip").Should().BeEmpty();
        cut.Find("#expense-merchant-input").Input("Ny Gårdsbutik");
        cut.Find("#expense-new-merchant-hint").TextContent.Should().Contain("Ny butik. Sparas med vald standardkategori.");

        // Typing partial "ik" shows IKEA suggestion with explicit "Matchande butiker" + "Välj" + guidance, and hides confirmed & new-merchant hints
        cut.Find("#expense-merchant-input").Input("ik");
        cut.Find(".finance-autocomplete-header").TextContent.Should().Contain("Matchande butiker");
        cut.Find("#expense-merchant-guidance").TextContent.Should().Contain("Välj en befintlig butik eller fortsätt skriva.");
        cut.FindAll("#expense-merchant-confirmed-hint").Should().BeEmpty();
        cut.FindAll("#expense-merchant-autocomplete-list button.finance-autocomplete-item")
            .Should().ContainSingle(b => b.TextContent.Contains("IKEA") && b.TextContent.Contains("Välj"));
        cut.FindAll("#expense-new-merchant-hint").Should().BeEmpty();

        // Moving focus outside autocomplete dismisses suggestions
        cut.Find("#expense-notes-input").Focus();
        cut.FindAll("#expense-merchant-autocomplete-list").Should().BeEmpty();

        // Typing fuzzy "Willis" suggests "Willys" without silently selecting it, and hides the new merchant hint
        cut.Find("#expense-merchant-input").Input("Willis");
        cut.FindAll("#expense-merchant-autocomplete-list button.finance-autocomplete-item")
            .Should().ContainSingle(b => b.TextContent.Contains("Willys"));
        cut.FindAll("#expense-new-merchant-hint").Should().BeEmpty();
        cut.Find("#expense-category-select").GetAttribute("value").Should().BeEmpty();

        // Clicking suggestion populates canonical name, default category, closes dropdown, and shows "Befintlig butik vald"
        cut.Find("#expense-merchant-autocomplete-list button.finance-autocomplete-item").Click();
        cut.FindAll("#expense-merchant-autocomplete-list").Should().BeEmpty();
        cut.Find("#expense-merchant-input").GetAttribute("value").Should().Be("Willys");
        cut.Find("#expense-category-select").GetAttribute("value").Should().Be("2");
        cut.Find("#expense-merchant-confirmed-hint").TextContent.Should().Contain("Befintlig butik vald");

        // Editing merchant manually clears "Befintlig butik vald"
        cut.Find("#expense-merchant-input").Input("Willys X");
        cut.FindAll("#expense-merchant-confirmed-hint").Should().BeEmpty();

        // Typing a registered alias auto-populates the merchant's default category and hides the hint
        cut.Find("#expense-merchant-input").Input("ikea malmö");
        cut.FindAll("#expense-new-merchant-hint").Should().BeEmpty();
        cut.Find("#expense-category-select").GetAttribute("value").Should().Be("1");

        // User can override the category explicitly and submit
        cut.Find("#expense-amount-input").Input("189");
        cut.Find("#expense-category-select").Change("8");
        cut.Find("#expense-form-body").Submit();

        submitted.Should().NotBeNull();
        submitted!.CategoryId.Should().Be(8);
    }

    [Fact]
    public void FinanceMerchantsPage_ShouldHideArchivedByDefaultRemoveAliasUiAndEnforceDeleteRestriction()
    {
        var categories = new List<ExpenseCategoryDto>
        {
            new() { Id = 2, Key = "groceries", Name = "Mat & livsmedel", IconKey = "cart", ColorHex = "#2a9d8f" }
        };
        var merchants = new List<MerchantDto>
        {
            new() { Id = 1, Name = "Willys", DefaultCategoryId = 2, DefaultCategoryName = "Mat & livsmedel", DefaultCategoryIconKey = "cart", DefaultCategoryColorHex = "#2a9d8f", ExpenseCount = 4, IsArchived = false },
            new() { Id = 2, Name = "Ny Butik", DefaultCategoryId = 2, DefaultCategoryName = "Mat & livsmedel", DefaultCategoryIconKey = "cart", DefaultCategoryColorHex = "#2a9d8f", ExpenseCount = 0, IsArchived = false },
            new() { Id = 3, Name = "Gammal Butik", DefaultCategoryId = 2, DefaultCategoryName = "Mat & livsmedel", DefaultCategoryIconKey = "cart", DefaultCategoryColorHex = "#2a9d8f", ExpenseCount = 1, IsArchived = true }
        };

        var handler = new StubHttpMessageHandler(req =>
        {
            var path = req.RequestUri?.PathAndQuery ?? "";
            if (path.StartsWith("/api/v1/finance/merchants/manage", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(merchants) };
            if (path.StartsWith("/api/v1/finance/categories", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(categories) };
            return new HttpResponseMessage(HttpStatusCode.OK);
        });

        RegisterFinanceServices(handler);
        var cut = RenderComponent<FinanceMerchantsPage>();

        cut.WaitForAssertion(() =>
        {
            cut.FindAll("button.finance-expense-row").Should().HaveCount(2);
            cut.Markup.Should().NotContain("Gammal Butik");
            cut.Find("#merchant-search-input").GetAttribute("placeholder").Should().Be("Sök butik eller mottagare...");
        });

        // Toggle show archived -> shows Gammal Butik
        cut.Find("#merchant-show-archived").Change(true);
        cut.FindAll("button.finance-expense-row").Should().HaveCount(3);

        // Open merchant with linked expenses -> no alias UI, delete button disabled with explanation
        cut.FindAll("button.finance-expense-row").First(b => b.TextContent.Contains("Willys")).Click();
        cut.FindAll("#merchant-alias-input").Should().BeEmpty();
        cut.Find("#merchant-delete-btn").HasAttribute("disabled").Should().BeTrue();
        cut.Find("#merchant-delete-restriction-hint").TextContent.Should().Contain("4 kopplade utgifter");

        // Close and open merchant with 0 expenses -> delete button enabled
        cut.Find(".finance-modal-close-btn").Click();
        cut.FindAll("button.finance-expense-row").First(b => b.TextContent.Contains("Ny Butik")).Click();
        cut.Find("#merchant-delete-btn").HasAttribute("disabled").Should().BeFalse();

        // Searchable merge selector: excludes current merchant ("Ny Butik"), disabled until explicit selection, clearable
        cut.Find("#merchant-merge-btn").HasAttribute("disabled").Should().BeTrue();
        cut.Find("#merchant-merge-search-input").Input("ny");
        cut.FindAll("#merchant-merge-autocomplete-list button.finance-autocomplete-item").Should().BeEmpty();

        cut.Find("#merchant-merge-search-input").Input("will");
        cut.FindAll("#merchant-merge-autocomplete-list button.finance-autocomplete-item")
            .Should().ContainSingle(b => b.TextContent.Contains("Willys"));
        cut.Find("#merchant-merge-btn").HasAttribute("disabled").Should().BeTrue();

        cut.Find("#merchant-merge-autocomplete-list button.finance-autocomplete-item").Click();
        cut.FindAll("#merchant-merge-autocomplete-list").Should().BeEmpty();
        cut.Find("#merchant-merge-search-input").GetAttribute("value").Should().Be("Willys");
        cut.Find("#merchant-merge-btn").HasAttribute("disabled").Should().BeFalse();

        cut.Find("#merchant-merge-clear-btn").Click();
        cut.Find("#merchant-merge-search-input").GetAttribute("value").Should().BeEmpty();
        cut.Find("#merchant-merge-btn").HasAttribute("disabled").Should().BeTrue();
    }

    [Fact]
    public void FinanceCategoriesPage_ShouldHideArchivedByDefaultAndOmitRepetitiveSystemLabel()
    {
        var categories = new List<ExpenseCategoryDto>
        {
            new() { Id = 1, Key = "housing", Name = "Boende", IconKey = "home", ColorHex = "#397b4d", IsSystem = true, IsArchived = false },
            new() { Id = 99, Key = "old", Name = "Arkiverad Kategori", IconKey = "more", ColorHex = "#7f8c8d", IsSystem = false, IsArchived = true }
        };

        var handler = new StubHttpMessageHandler(_ =>
            new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(categories) });

        RegisterFinanceServices(handler);
        var cut = RenderComponent<FinanceCategoriesPage>();

        cut.WaitForAssertion(() =>
        {
            cut.FindAll("button.finance-expense-row").Should().ContainSingle();
            cut.Markup.Should().NotContain("Standardkategori");
            cut.Markup.Should().NotContain("Arkiverad Kategori");
        });

        cut.Find("#finance-category-show-archived").Change(true);
        cut.FindAll("button.finance-expense-row").Should().HaveCount(2);

        // Open create modal -> 32 icons available, custom color picker enabled and updates live preview
        cut.Find("#finance-category-new-btn").Click();
        cut.FindAll(".finance-icon-picker button.finance-icon-option").Should().HaveCount(32);
        cut.FindAll(".finance-icon-picker button.finance-icon-option").Skip(12).First().Click();
        cut.Find(".finance-icon-picker button.finance-icon-option.is-selected").Should().NotBeNull();

        var customColorInput = cut.Find("input.category-color-custom-input");
        customColorInput.Change("#12ab34");
        cut.Find(".finance-category-preview .finance-cat-icon-badge")
            .GetAttribute("style").Should().Contain("#12ab34");
    }

    [Fact]
    public void ExpenseFormModal_UnresolvedSimilarMerchant_ShouldRequireConfirmAndPreserveFormOnCancel()
    {
        ExpenseDraft? submitted = null;
        var categories = new List<ExpenseCategoryDto>
        {
            new() { Id = 2, Key = "groceries", Name = "Mat & livsmedel", IconKey = "cart" }
        };
        var activeMerchants = new List<MerchantSuggestionDto>
        {
            new() { Id = 11, Name = "Coop", DefaultCategoryId = 2, DefaultCategoryName = "Mat & livsmedel" }
        };

        var cut = RenderComponent<ExpenseFormModal>(parameters => parameters
            .Add(p => p.IsVisible, true)
            .Add(p => p.IsEditMode, false)
            .Add(p => p.InitialDraft, ExpenseDraft.CreateDefault(new DateOnly(2026, 12, 18), defaultCategoryId: null))
            .Add(p => p.Categories, categories)
            .Add(p => p.ActiveMerchants, activeMerchants)
            .Add(p => p.OnSubmit, draft =>
            {
                submitted = draft;
                return Task.CompletedTask;
            }));

        cut.Find("#expense-amount-input").Input("125");
        cut.Find("#expense-merchant-input").Input("Co");
        cut.Find("#expense-category-select").Change("2");
        cut.Find("#expense-notes-input").Input("Fika");

        // Submit with unresolved "Co" when "Coop" is suggested -> requires confirmation
        cut.Find("#expense-form-body").Submit();
        submitted.Should().BeNull();
        cut.Markup.Should().Contain("Skapa ny butik?");
        cut.Markup.Should().Contain("Det finns liknande butiker. Vill du skapa en ny butik med namnet Co?");

        // Cancel confirmation -> preserves all entered values
        cut.FindAll("button.btn-secondary-custom").Last(b => b.TextContent.Contains("Avbryt")).Click();
        cut.Markup.Should().NotContain("Skapa ny butik?");
        cut.Find("#expense-amount-input").GetAttribute("value").Should().Be("125");
        cut.Find("#expense-merchant-input").GetAttribute("value").Should().Be("Co");
        cut.Find("#expense-category-select").GetAttribute("value").Should().Be("2");
        cut.Find("#expense-notes-input").GetAttribute("value").Should().Be("Fika");

        // Submit again and confirm -> saves expense
        cut.Find("#expense-form-body").Submit();
        cut.FindAll("button.btn-primary-custom").First(b => b.TextContent.Contains("Skapa ny butik")).Click();
        submitted.Should().NotBeNull();
        submitted!.Merchant.Should().Be("Co");
    }

    [Theory]
    [InlineData("home")]
    [InlineData("cart")]
    [InlineData("more")]
    [InlineData("paw")]
    [InlineData("electricity")]
    [InlineData("water")]
    [InlineData("phone")]
    [InlineData("wifi")]
    [InlineData("savings")]
    public void ExpenseCategoryIcon_ShouldRenderSvgForExistingAndNewIcons(string iconKey)
    {
        var cut = RenderComponent<ExpenseCategoryIcon>(p => p.Add(x => x.IconKey, iconKey));
        cut.Find("svg").Should().NotBeNull();
    }

    [Fact]
    public void FinancePage_OverflowMenu_ShouldLinkToMerchantsAndCategoriesManagement()
    {
        var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(CreateSampleOverview(expenseCount: 1))
        });

        RegisterFinanceServices(handler);
        var cut = RenderComponent<FinancePage>();

        cut.WaitForElement("#finance-more-menu-btn").Click();
        var links = cut.FindAll("#finance-more-menu a").Select(a => a.GetAttribute("href")).ToList();
        links.Should().Contain("/finances/merchants");
        links.Should().Contain("/finances/categories");
    }

    private AppNotificationService RegisterFinanceServices(HttpMessageHandler handler)
    {
        var http = new HttpClient(handler) { BaseAddress = new Uri("http://localhost") };
        var connectivity = new ConnectivityService();
        var notifications = new AppNotificationService();

        Services.AddSingleton<ILocalDateProvider>(new FixedLocalDateProvider(new DateOnly(2026, 12, 18)));
        Services.AddSingleton(connectivity);
        Services.AddSingleton(notifications);
        Services.AddSingleton(new RealtimeEventService(JSInterop.JSRuntime, connectivity));
        Services.AddSingleton(new FinanceClient(http, JSInterop.JSRuntime, connectivity));
        return notifications;
    }

    private static FinanceOverviewDto CreateSampleOverview(int expenseCount)
    {
        var categories = new List<ExpenseCategoryDto>
        {
            new() { Id = 1, Key = "housing", Name = "Boende", IconKey = "home", ColorHex = "#397b4d" },
            new() { Id = 2, Key = "groceries", Name = "Mat & livsmedel", IconKey = "cart", ColorHex = "#2a9d8f" }
        };

        var expenses = new List<ExpenseDto>();
        for (int i = 0; i < expenseCount; i++)
        {
            var isFirst = i == 0;
            var isSecondNoMerchant = i == 1;
            var isThirdLongLarge = i == 2;
            expenses.Add(new ExpenseDto
            {
                Id = 10 + i,
                Amount = isFirst ? 842.50m : (isThirdLongLarge ? 125450.75m : 408.00m),
                Date = new DateOnly(2026, 12, Math.Max(1, 28 - (i % 28))),
                Merchant = isSecondNoMerchant
                    ? null
                    : (isThirdLongLarge
                        ? "Mycket Långt Butiksnamn Med Extra Information För Overflow Test AB"
                        : "ICA Maxi"),
                CategoryId = isThirdLongLarge ? 1 : 2,
                CategoryKey = isThirdLongLarge ? "housing" : "groceries",
                CategoryName = isThirdLongLarge ? "Boende" : "Mat & livsmedel",
                CategoryIconKey = isThirdLongLarge ? "home" : "cart",
                CategoryColorHex = isThirdLongLarge ? "#397b4d" : "#2a9d8f",
                Notes = isFirst ? "Veckohandling" : null
            });
        }

        return new FinanceOverviewDto
        {
            Year = 2026,
            Month = 12,
            MonthTotalAmount = expenseCount == 2 ? 1250.50m : expenses.Sum(e => e.Amount),
            MonthExpenseCount = expenseCount,
            FilteredTotalAmount = expenseCount == 2 ? 1250.50m : expenses.Sum(e => e.Amount),
            FilteredExpenseCount = expenseCount,
            Categories = categories,
            CategoryBreakdown = new List<CategorySpendingDto>
            {
                new()
                {
                    CategoryId = 2,
                    CategoryKey = "groceries",
                    CategoryName = "Mat & livsmedel",
                    CategoryIconKey = "cart",
                    CategoryColorHex = "#2a9d8f",
                    TotalAmount = 1250.50m,
                    ExpenseCount = 2,
                    SharePercent = 100m
                }
            },
            Expenses = expenses,
            RecentMerchants = new List<string> { "ICA Maxi" }
        };
    }

    private sealed class FixedLocalDateProvider(DateOnly today) : ILocalDateProvider
    {
        public DateOnly GetLocalToday() => today;
        public void SetClientLocalDate(DateOnly clientDate) { }
    }

    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(responder(request));
    }
}
