namespace AlfaVovremya.Infrastructure.Persistence;

/// <summary>
/// Пароль кабинета компании, которую клиент зарегистрировал сам (онбординг). Хранится только хэш (PBKDF2, PasswordHasher).
/// Один ИНН — одна запись: повторная регистрация того же ИНН невозможна (первичный ключ).
/// </summary>
public sealed class ClientCredential
{
    public string Inn { get; set; } = "";
    public string PasswordHash { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
}
