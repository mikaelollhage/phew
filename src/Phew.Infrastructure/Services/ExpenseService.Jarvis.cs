using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Phew.Core.Models;
using Phew.Core.Services;
using Phew.Infrastructure.Data;

namespace Phew.Infrastructure.Services;

public sealed record QuickExpenseServiceResult(
    int StatusCode,
    QuickExpenseResponse? Response = null,
    QuickExpenseErrorResponse? Error = null);

public sealed partial class ExpenseService
{
    private static readonly JsonSerializerOptions QuickJsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<List<MerchantSuggestionDto>> GetActiveMerchantsForDiscoveryAsync(CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        return await QueryActiveMerchantSuggestionsInternalAsync(db, ct);
    }

    public async Task<QuickExpenseServiceResult> QuickRegisterExpenseAsync(
        QuickExpenseRequest? request,
        CancellationToken ct = default)
    {
        if (request == null)
        {
            return new QuickExpenseServiceResult(
                400,
                Error: new QuickExpenseErrorResponse
                {
                    Error = "invalid_request",
                    Message = "Request body is required."
                });
        }

        if (!request.Amount.HasValue ||
            request.Amount.Value <= 0m ||
            request.Amount.Value > Expense.MaxAmount ||
            decimal.Round(request.Amount.Value, 2) != request.Amount.Value)
        {
            return new QuickExpenseServiceResult(
                400,
                Error: new QuickExpenseErrorResponse
                {
                    Error = "invalid_amount",
                    Message = "Amount must be a positive decimal with at most 2 decimal places."
                });
        }

        var today = _localDateProvider?.GetLocalToday() ?? DateOnly.FromDateTime(_timeProvider.GetLocalNow().DateTime);
        var expenseDate = request.Date ?? today;
        if (expenseDate < ExpenseValidator.MinSupportedDate || expenseDate > ExpenseValidator.MaxSupportedDate)
        {
            return new QuickExpenseServiceResult(
                400,
                Error: new QuickExpenseErrorResponse
                {
                    Error = "invalid_date",
                    Message = $"Date must be between {ExpenseValidator.MinSupportedDate:yyyy-MM-dd} and {ExpenseValidator.MaxSupportedDate:yyyy-MM-dd}."
                });
        }

        var normalizedInputMerchant = MerchantNameNormalizer.Normalize(request.Merchant);
        var hasMerchantId = request.MerchantId.HasValue && request.MerchantId.Value > 0;
        var hasMerchantName = !string.IsNullOrEmpty(normalizedInputMerchant);

        if (request.MerchantId.HasValue && request.MerchantId.Value <= 0)
        {
            return new QuickExpenseServiceResult(
                422,
                Error: new QuickExpenseErrorResponse
                {
                    Error = "invalid_merchant_id",
                    Message = "Merchant ID must be a positive integer."
                });
        }

        if (!hasMerchantId && !hasMerchantName)
        {
            return new QuickExpenseServiceResult(
                400,
                Error: new QuickExpenseErrorResponse
                {
                    Error = "missing_merchant",
                    Message = "Either merchant or merchantId is required."
                });
        }

        var idempotencyKey = string.IsNullOrWhiteSpace(request.IdempotencyKey)
            ? null
            : request.IdempotencyKey.Trim();
        if (idempotencyKey != null && idempotencyKey.Length > FinanceQuickRegistrationReceipt.MaxIdempotencyKeyLength)
        {
            return new QuickExpenseServiceResult(
                400,
                Error: new QuickExpenseErrorResponse
                {
                    Error = "invalid_idempotency_key",
                    Message = $"IdempotencyKey cannot exceed {FinanceQuickRegistrationReceipt.MaxIdempotencyKeyLength} characters."
                });
        }

        var roundedAmount = decimal.Round(request.Amount.Value, 2, MidpointRounding.AwayFromZero);
        var payloadHash = ComputeQuickPayloadHash(roundedAmount, request.MerchantId, normalizedInputMerchant, expenseDate);

        await WriteLock.WaitAsync(ct);
        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync(ct);
            await using var tx = await db.Database.BeginTransactionAsync(ct);

            if (idempotencyKey != null)
            {
                var existingReceipt = await db.FinanceQuickRegistrationReceipts
                    .AsNoTracking()
                    .FirstOrDefaultAsync(r => r.IdempotencyKey == idempotencyKey, ct);
                if (existingReceipt != null)
                {
                    if (!string.Equals(existingReceipt.PayloadHash, payloadHash, StringComparison.Ordinal))
                    {
                        return new QuickExpenseServiceResult(
                            409,
                            Error: new QuickExpenseErrorResponse
                            {
                                Error = "idempotency_conflict",
                                Message = "IdempotencyKey was already used with a different expense payload."
                            });
                    }

                    var replay = JsonSerializer.Deserialize<QuickExpenseResponse>(existingReceipt.ResponseJson, QuickJsonOptions);
                    if (replay != null)
                    {
                        return new QuickExpenseServiceResult(201, Response: replay);
                    }
                }
            }

            Merchant? merchant = null;
            if (hasMerchantId)
            {
                merchant = await db.Merchants
                    .Include(m => m.DefaultCategory)
                    .Include(m => m.Aliases)
                    .FirstOrDefaultAsync(m => m.Id == request.MerchantId!.Value, ct);
                if (merchant == null)
                {
                    return new QuickExpenseServiceResult(
                        422,
                        Error: new QuickExpenseErrorResponse
                        {
                            Error = "invalid_merchant_id",
                            Message = "No merchant exists with the specified merchantId."
                        });
                }

                if (hasMerchantName &&
                    !string.Equals(merchant.NormalizedName, normalizedInputMerchant, StringComparison.Ordinal) &&
                    !merchant.Aliases.Any(a => string.Equals(a.NormalizedAlias, normalizedInputMerchant, StringComparison.Ordinal)))
                {
                    return new QuickExpenseServiceResult(
                        422,
                        Error: new QuickExpenseErrorResponse
                        {
                            Error = "conflicting_merchant",
                            Merchant = request.Merchant?.Trim(),
                            Message = "The provided merchant name does not match the specified merchantId."
                        });
                }
            }
            else
            {
                merchant = await db.Merchants
                    .Include(m => m.DefaultCategory)
                    .Include(m => m.Aliases)
                    .FirstOrDefaultAsync(m => m.NormalizedName == normalizedInputMerchant, ct);

                if (merchant == null)
                {
                    var aliasMatch = await db.MerchantAliases
                        .Include(a => a.Merchant)
                            .ThenInclude(m => m.DefaultCategory)
                        .Include(a => a.Merchant)
                            .ThenInclude(m => m.Aliases)
                        .FirstOrDefaultAsync(a => a.NormalizedAlias == normalizedInputMerchant, ct);
                    merchant = aliasMatch?.Merchant;
                }

                if (merchant == null)
                {
                    var activeCandidates = await db.Merchants
                        .AsNoTracking()
                        .Where(m => !m.IsArchived && !m.DefaultCategory.IsArchived)
                        .Include(m => m.Aliases)
                        .Select(m => new MerchantSuggestionMatcher.Candidate(
                            m.Id,
                            m.Name,
                            m.NormalizedName,
                            m.Aliases.Select(a => a.NormalizedAlias).ToList()))
                        .ToListAsync(ct);

                    var suggestions = MerchantSuggestionMatcher
                        .FindSuggestions(request.Merchant, activeCandidates, maxResults: 3)
                        .Select(s => new QuickExpenseSuggestionItem { Id = s.Id, Name = s.Name })
                        .ToList();

                    return new QuickExpenseServiceResult(
                        422,
                        Error: new QuickExpenseErrorResponse
                        {
                            Error = "merchant_not_found",
                            Merchant = request.Merchant?.Trim(),
                            Suggestions = suggestions
                        });
                }
            }

            if (merchant.IsArchived)
            {
                return new QuickExpenseServiceResult(
                    422,
                    Error: new QuickExpenseErrorResponse
                    {
                        Error = "merchant_archived",
                        Merchant = merchant.Name,
                        Message = "The specified merchant is archived."
                    });
            }

            if (merchant.DefaultCategory == null || merchant.DefaultCategory.IsArchived)
            {
                return new QuickExpenseServiceResult(
                    422,
                    Error: new QuickExpenseErrorResponse
                    {
                        Error = "invalid_default_category",
                        Merchant = merchant.Name,
                        Message = "The merchant's default category is missing or archived."
                    });
            }

            var now = _timeProvider.GetUtcNow();
            var expense = new Expense
            {
                Amount = roundedAmount,
                CurrencyCode = Expense.DefaultCurrencyCode,
                Date = expenseDate,
                Merchant = merchant.Name,
                MerchantId = merchant.Id,
                CategoryId = merchant.DefaultCategoryId,
                Source = ExpenseSource.Jarvis,
                IsRecurringInstance = false,
                CreatedAt = now,
                UpdatedAt = now
            };

            db.Expenses.Add(expense);
            await db.SaveChangesAsync(ct);

            var response = new QuickExpenseResponse
            {
                ExpenseId = expense.Id,
                Amount = expense.Amount,
                CurrencyCode = expense.CurrencyCode,
                MerchantId = merchant.Id,
                Merchant = merchant.Name,
                Category = new QuickExpenseCategoryDto
                {
                    Id = merchant.DefaultCategory.Id,
                    Name = merchant.DefaultCategory.Name
                },
                Date = expense.Date,
                Source = nameof(ExpenseSource.Jarvis)
            };

            if (idempotencyKey != null)
            {
                db.FinanceQuickRegistrationReceipts.Add(new FinanceQuickRegistrationReceipt
                {
                    IdempotencyKey = idempotencyKey,
                    PayloadHash = payloadHash,
                    ExpenseId = expense.Id,
                    ResponseJson = JsonSerializer.Serialize(response, QuickJsonOptions),
                    CreatedAt = now
                });
                await db.SaveChangesAsync(ct);
            }

            await tx.CommitAsync(ct);
            _notifier?.NotifyChanged();
            return new QuickExpenseServiceResult(201, Response: response);
        }
        finally
        {
            WriteLock.Release();
        }
    }

    private static string ComputeQuickPayloadHash(
        decimal amount,
        int? merchantId,
        string normalizedMerchant,
        DateOnly date)
    {
        var canonical = string.Create(
            CultureInfo.InvariantCulture,
            $"{amount:0.00}|{merchantId?.ToString(CultureInfo.InvariantCulture) ?? ""}|{normalizedMerchant}|{date:yyyy-MM-dd}");
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(canonical));
        return Convert.ToHexString(bytes);
    }
}
