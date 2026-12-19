using Phew.Core.Models;

namespace Phew.Core.Services;

public enum RecurringRuleFormField
{
    Name,
    ExpectedAmount,
    CategoryId,
    Merchant,
    StartDate,
    EndDate,
    Interval,
    PreferredDayOfMonth,
    Notes
}

public sealed class RecurringRuleValidationResult
{
    private readonly Dictionary<RecurringRuleFormField, string> _errors = new();

    public IReadOnlyDictionary<RecurringRuleFormField, string> Errors => _errors;
    public bool IsValid => _errors.Count == 0;

    public void AddError(RecurringRuleFormField field, string message) => _errors.TryAdd(field, message);
    public void ClearError(RecurringRuleFormField field) => _errors.Remove(field);
    public string? GetError(RecurringRuleFormField field) => _errors.TryGetValue(field, out var msg) ? msg : null;
    public string FirstErrorMessage => _errors.Values.FirstOrDefault() ?? string.Empty;
}

public static class RecurringExpenseValidator
{
    public static RecurringRuleValidationResult ValidateRule(SaveRecurringExpenseRuleRequest? request)
    {
        var result = new RecurringRuleValidationResult();
        if (request == null)
        {
            result.AddError(RecurringRuleFormField.Name, "Regeldata saknas.");
            return result;
        }

        var name = ExpenseValidator.NormalizeOptionalText(request.Name);
        if (string.IsNullOrWhiteSpace(name))
        {
            result.AddError(RecurringRuleFormField.Name, "Ange ett namn för den återkommande utgiften.");
        }
        else if (name.Length > RecurringExpenseRule.MaxNameLength)
        {
            result.AddError(RecurringRuleFormField.Name, $"Namnet får vara högst {RecurringExpenseRule.MaxNameLength} tecken.");
        }

        if (!request.ExpectedAmount.HasValue)
        {
            result.AddError(RecurringRuleFormField.ExpectedAmount, "Ange ett förväntat belopp.");
        }
        else if (request.ExpectedAmount.Value <= 0m)
        {
            result.AddError(RecurringRuleFormField.ExpectedAmount, "Beloppet måste vara större än 0 kr.");
        }
        else if (request.ExpectedAmount.Value > Expense.MaxAmount)
        {
            result.AddError(RecurringRuleFormField.ExpectedAmount, "Beloppet är för stort.");
        }
        else if (decimal.Round(request.ExpectedAmount.Value, 2) != request.ExpectedAmount.Value)
        {
            result.AddError(RecurringRuleFormField.ExpectedAmount, "Beloppet får innehålla högst två decimaler.");
        }

        if (!request.CategoryId.HasValue || request.CategoryId.Value <= 0)
        {
            result.AddError(RecurringRuleFormField.CategoryId, "Välj en kategori.");
        }

        if (!request.StartDate.HasValue)
        {
            result.AddError(RecurringRuleFormField.StartDate, "Ange ett startdatum.");
        }
        else if (request.StartDate.Value < ExpenseValidator.MinSupportedDate ||
                 request.StartDate.Value > ExpenseValidator.MaxSupportedDate)
        {
            result.AddError(RecurringRuleFormField.StartDate,
                $"Startdatumet måste vara mellan {ExpenseValidator.MinSupportedDate:yyyy-MM-dd} och {ExpenseValidator.MaxSupportedDate:yyyy-MM-dd}.");
        }

        if (request.EndDate.HasValue)
        {
            if (request.EndDate.Value < ExpenseValidator.MinSupportedDate ||
                request.EndDate.Value > ExpenseValidator.MaxSupportedDate)
            {
                result.AddError(RecurringRuleFormField.EndDate,
                    $"Slutdatumet måste vara mellan {ExpenseValidator.MinSupportedDate:yyyy-MM-dd} och {ExpenseValidator.MaxSupportedDate:yyyy-MM-dd}.");
            }
            else if (request.StartDate.HasValue && request.EndDate.Value < request.StartDate.Value)
            {
                result.AddError(RecurringRuleFormField.EndDate, "Slutdatumet får inte vara före startdatumet.");
            }
        }

        if (request.Interval < 1 || request.Interval > RecurringExpenseRule.MaxInterval)
        {
            result.AddError(RecurringRuleFormField.Interval, $"Intervallet måste vara mellan 1 och {RecurringExpenseRule.MaxInterval}.");
        }

        if (request.PreferredDayOfMonth.HasValue &&
            (request.PreferredDayOfMonth.Value < 1 || request.PreferredDayOfMonth.Value > 31))
        {
            result.AddError(RecurringRuleFormField.PreferredDayOfMonth, "Dag i månaden måste vara mellan 1 och 31.");
        }

        var merchant = ExpenseValidator.NormalizeOptionalText(request.Merchant);
        if (merchant != null && merchant.Length > Expense.MaxMerchantLength)
        {
            result.AddError(RecurringRuleFormField.Merchant, $"Butik / mottagare får vara högst {Expense.MaxMerchantLength} tecken.");
        }

        var notes = ExpenseValidator.NormalizeOptionalText(request.Notes);
        if (notes != null && notes.Length > Expense.MaxNotesLength)
        {
            result.AddError(RecurringRuleFormField.Notes, $"Anteckningar får vara högst {Expense.MaxNotesLength} tecken.");
        }

        return result;
    }
}
