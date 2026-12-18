using Phew.Core.Models;

namespace Phew.Core.Services;

public enum ExpenseFormField
{
    Amount,
    Date,
    CategoryId,
    Merchant,
    Notes
}

public sealed class ExpenseValidationResult
{
    private readonly Dictionary<ExpenseFormField, string> _errors = new();

    public IReadOnlyDictionary<ExpenseFormField, string> Errors => _errors;
    public bool IsValid => _errors.Count == 0;

    public void AddError(ExpenseFormField field, string message)
    {
        _errors.TryAdd(field, message);
    }

    public void SetError(ExpenseFormField field, string? message)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            _errors.Remove(field);
        }
        else
        {
            _errors[field] = message;
        }
    }

    public void ClearError(ExpenseFormField field) => _errors.Remove(field);

    public string? GetError(ExpenseFormField field)
        => _errors.TryGetValue(field, out var msg) ? msg : null;

    public string FirstErrorMessage
        => _errors.Values.FirstOrDefault() ?? string.Empty;
}

/// <summary>
/// Pure domain validation shared by both the Blazor client form and the server API/service.
/// </summary>
public static class ExpenseValidator
{
    public static readonly DateOnly MinSupportedDate = new(2000, 1, 1);
    public static readonly DateOnly MaxSupportedDate = new(2100, 12, 31);

    public static ExpenseValidationResult Validate(ExpenseDraft? draft)
    {
        var result = new ExpenseValidationResult();
        if (draft == null)
        {
            result.AddError(ExpenseFormField.Amount, "Utgiftsdata saknas.");
            return result;
        }

        if (!draft.Amount.HasValue)
        {
            result.AddError(ExpenseFormField.Amount, "Ange ett belopp.");
        }
        else if (draft.Amount.Value <= 0m)
        {
            result.AddError(ExpenseFormField.Amount, "Beloppet måste vara större än 0 kr.");
        }
        else if (draft.Amount.Value > Expense.MaxAmount)
        {
            result.AddError(ExpenseFormField.Amount, "Beloppet är för stort.");
        }
        else if (decimal.Round(draft.Amount.Value, 2) != draft.Amount.Value)
        {
            result.AddError(ExpenseFormField.Amount, "Beloppet får innehålla högst två decimaler.");
        }

        if (!draft.Date.HasValue)
        {
            result.AddError(ExpenseFormField.Date, "Ange ett giltigt datum.");
        }
        else if (draft.Date.Value < MinSupportedDate || draft.Date.Value > MaxSupportedDate)
        {
            result.AddError(ExpenseFormField.Date, $"Datumet måste vara mellan {MinSupportedDate:yyyy-MM-dd} och {MaxSupportedDate:yyyy-MM-dd}.");
        }

        if (!draft.CategoryId.HasValue || draft.CategoryId.Value <= 0)
        {
            result.AddError(ExpenseFormField.CategoryId, "Välj en kategori.");
        }

        var normalizedMerchant = NormalizeOptionalText(draft.Merchant);
        if (normalizedMerchant != null && normalizedMerchant.Length > Expense.MaxMerchantLength)
        {
            result.AddError(ExpenseFormField.Merchant, $"Butik / betalningsmottagare får vara högst {Expense.MaxMerchantLength} tecken.");
        }

        var normalizedNotes = NormalizeOptionalText(draft.Notes);
        if (normalizedNotes != null && normalizedNotes.Length > Expense.MaxNotesLength)
        {
            result.AddError(ExpenseFormField.Notes, $"Anteckningar får vara högst {Expense.MaxNotesLength} tecken.");
        }

        return result;
    }

    public static string? NormalizeOptionalText(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return value.Trim();
    }
}
