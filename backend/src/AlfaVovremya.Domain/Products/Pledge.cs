using AlfaVovremya.Domain.Common;

namespace AlfaVovremya.Domain.Products;

public enum CollateralType
{
    RealEstate,
    Equipment,
}

/// <summary>
/// Залог: вид и оценочная стоимость. Под залог банк даёт не больше LTV × стоимость: недвижимость — 70%,
/// оборудование — 50% (оборудование быстрее дешевеет и труднее продаётся, дисконт при реализации больше).
/// </summary>
public sealed record Pledge(CollateralType Type, decimal Value)
{
    public const decimal MaxLtvRealEstate = 0.70m;
    public const decimal MaxLtvEquipment = 0.50m;

    /// <summary>Верхняя граница оценки — защита от опечатки в лишних нулях.</summary>
    public const decimal MaxValue = 10_000_000_000m;

    public decimal MaxLtv => Type == CollateralType.RealEstate ? MaxLtvRealEstate : MaxLtvEquipment;

    /// <summary>Сколько можно дать под этот залог.</summary>
    public decimal MaxLoan => Value * MaxLtv;

    /// <summary>Винительный падеж — «под недвижимость», «под оборудование» — для советов клиенту.</summary>
    public string NameAccusative => Type == CollateralType.RealEstate ? "недвижимость" : "оборудование";

    public static Pledge Create(CollateralType type, decimal value) =>
        value is >= 1 and <= MaxValue && decimal.Round(value, 2) == value
            ? new Pledge(type, value)
            : throw new DomainException($"Оценочная стоимость залога — от 1 ₽ до {MaxValue:N0} ₽ с точностью до копейки");
}
