namespace AlfaVovremya.Api;

/// <summary>
/// Что делает этот процесс (J7): один образ, роль задаёт <c>Host:Surfaces</c> — «api», «worker» или оба через запятую.
/// Не задано — оба, как в одном процессе: так запускают из IDE и в тестах. Проверка готовности и /metrics есть у каждого.
/// Разделить api на клиента, агента и банк — J7-R1, вместе с кабинетом агента.
/// </summary>
public sealed record HostSurfaces(bool Api, bool Worker)
{
    public static HostSurfaces From(IConfiguration config)
    {
        var value = config["Host:Surfaces"];
        if (string.IsNullOrWhiteSpace(value)) return new HostSurfaces(true, true);
        var names = value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        // Опечатка не должна молча поднять процесс, который ничего не делает
        if (names.FirstOrDefault(n => n is not ("api" or "worker")) is { } unknown)
            throw new InvalidOperationException($"Host:Surfaces: неизвестная роль «{unknown}», допустимы api и worker");
        return new HostSurfaces(names.Contains("api"), names.Contains("worker"));
    }
}
