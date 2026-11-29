namespace Nibras.Domain.Common;

/// <summary>
/// كائن قيمة للمبالغ (القسم 9.2). decimal فقط، العملة الافتراضية SAR،
/// وقاعدة التقريب الموحدة: خانتان عشريتان، MidpointRounding.AwayFromZero.
/// </summary>
public sealed record Money
{
    public const string Sar = "SAR";

    public decimal Amount { get; }
    public string Currency { get; }

    public Money(decimal amount, string currency = Sar)
    {
        if (string.IsNullOrWhiteSpace(currency))
            throw new ArgumentException("Currency is required.", nameof(currency));

        Amount = Round(amount);
        Currency = currency.Trim().ToUpperInvariant();
    }

    public static Money Zero(string currency = Sar) => new(0m, currency);

    public static decimal Round(decimal value) =>
        Math.Round(value, 2, MidpointRounding.AwayFromZero);

    public Money Add(Money other)
    {
        EnsureSameCurrency(other);
        return new Money(Amount + other.Amount, Currency);
    }

    public Money Subtract(Money other)
    {
        EnsureSameCurrency(other);
        return new Money(Amount - other.Amount, Currency);
    }

    /// <summary>نسبة من المبلغ؛ rate بصيغة كسرية (0.15 = 15%).</summary>
    public Money Percentage(decimal rate)
    {
        if (rate < 0m || rate > 1m)
            throw new ArgumentOutOfRangeException(nameof(rate), "Rate must be between 0 and 1.");

        return new Money(Amount * rate, Currency);
    }

    public static Money operator +(Money a, Money b) => a.Add(b);
    public static Money operator -(Money a, Money b) => a.Subtract(b);

    private void EnsureSameCurrency(Money other)
    {
        if (!string.Equals(Currency, other.Currency, StringComparison.Ordinal))
            throw new InvalidOperationException($"Currency mismatch: {Currency} vs {other.Currency}.");
    }
}
