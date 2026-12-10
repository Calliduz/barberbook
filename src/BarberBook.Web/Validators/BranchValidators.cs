using System.Globalization;
using BarberBook.Web.Models.Admin;
using FluentValidation;

namespace BarberBook.Web.Validators;

internal static class BranchValidationRules
{
    public static void ApplyCommonRules<T>(
        AbstractValidator<T> validator,
        System.Linq.Expressions.Expression<Func<T, string>> nameExpr,
        System.Linq.Expressions.Expression<Func<T, string>> addressExpr,
        System.Linq.Expressions.Expression<Func<T, string?>> phoneExpr,
        System.Linq.Expressions.Expression<Func<T, string>> openExpr,
        System.Linq.Expressions.Expression<Func<T, string>> closeExpr,
        Func<T, string> getOpen,
        Func<T, string> getClose)
    {
        validator.RuleFor(nameExpr)
            .NotEmpty().WithMessage("Branch name is required.")
            .MaximumLength(150).WithMessage("Branch name must not exceed 150 characters.");

        validator.RuleFor(addressExpr)
            .NotEmpty().WithMessage("Branch address is required.")
            .MaximumLength(300).WithMessage("Address must not exceed 300 characters.");

        validator.RuleFor(phoneExpr)
            .MaximumLength(30).WithMessage("Phone number must not exceed 30 characters.")
            .Matches(@"^[0-9+\-\s()]*$").WithMessage("Phone number contains invalid characters.")
            .When(x => !string.IsNullOrWhiteSpace(phoneExpr.Compile()(x)));

        validator.RuleFor(openExpr)
            .NotEmpty().WithMessage("Opening time is required.")
            .Must(BeValidTime).WithMessage("Opening time must be in HH:mm format (e.g., 09:00).");

        validator.RuleFor(closeExpr)
            .NotEmpty().WithMessage("Closing time is required.")
            .Must(BeValidTime).WithMessage("Closing time must be in HH:mm format (e.g., 18:00).");

        validator.RuleFor(x => x)
            .Must(x =>
            {
                if (!TryParseTime(getOpen(x), out var open) || !TryParseTime(getClose(x), out var close))
                    return true;
                return close > open;
            })
            .WithMessage("Closing time must be after opening time.");
    }

    private static bool BeValidTime(string? time) => TryParseTime(time, out _);

    private static bool TryParseTime(string? time, out TimeSpan result)
    {
        result = default;
        if (string.IsNullOrWhiteSpace(time)) return false;
        return (TimeSpan.TryParseExact(time.Trim(), "hh\\:mm", CultureInfo.InvariantCulture, out result) ||
                TimeSpan.TryParseExact(time.Trim(), "h\\:mm", CultureInfo.InvariantCulture, out result))
               && result >= TimeSpan.Zero && result < TimeSpan.FromHours(24);
    }
}

public class CreateBranchRequestValidator : AbstractValidator<CreateBranchRequest>
{
    public CreateBranchRequestValidator()
    {
        BranchValidationRules.ApplyCommonRules(
            this,
            x => x.Name,
            x => x.Address,
            x => x.PhoneNumber,
            x => x.OpeningTime,
            x => x.ClosingTime,
            x => x.OpeningTime,
            x => x.ClosingTime);
    }
}

public class UpdateBranchRequestValidator : AbstractValidator<UpdateBranchRequest>
{
    public UpdateBranchRequestValidator()
    {
        BranchValidationRules.ApplyCommonRules(
            this,
            x => x.Name,
            x => x.Address,
            x => x.PhoneNumber,
            x => x.OpeningTime,
            x => x.ClosingTime,
            x => x.OpeningTime,
            x => x.ClosingTime);
    }
}
