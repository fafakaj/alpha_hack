namespace AlfaVovremya.Domain.Common;

/// <summary>ИНН с проверкой контрольной суммы: 10 цифр — организация, 12 — ИП/физлицо.</summary>
public readonly record struct Inn
{
    private static readonly int[] K10 = [2, 4, 10, 3, 5, 9, 4, 6, 8];
    private static readonly int[] K11 = [7, 2, 4, 10, 3, 5, 9, 4, 6, 8];
    private static readonly int[] K12 = [3, 7, 2, 4, 10, 3, 5, 9, 4, 6, 8];

    public string Value { get; }

    public Inn(string value)
    {
        if (!IsValid(value))
            throw new DomainException($"Некорректный ИНН: «{value}»");
        Value = value;
    }

    public bool IsIndividualEntrepreneur => Value.Length == 12;

    public static bool TryParse(string? value, out Inn inn)
    {
        inn = default;
        if (!IsValid(value)) return false;
        inn = new Inn(value!);
        return true;
    }

    public static bool IsValid(string? value)
    {
        if (value is null || (value.Length != 10 && value.Length != 12) || !value.All(char.IsAsciiDigit))
            return false;
        return value.Length == 10
            ? ControlDigit(value, K10) == Digit(value, 9)
            : ControlDigit(value, K11) == Digit(value, 10) && ControlDigit(value, K12) == Digit(value, 11);
    }

    private static int ControlDigit(string value, int[] weights)
    {
        var sum = 0;
        for (var i = 0; i < weights.Length; i++) sum += weights[i] * Digit(value, i);
        return sum % 11 % 10;
    }

    private static int Digit(string value, int index) => value[index] - '0';

    public override string ToString() => Value;
}
