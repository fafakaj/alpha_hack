using AlfaVovremya.Domain.Common;

namespace AlfaVovremya.Application.Notifications;

public enum RecipientRole
{
    Client,
    Agent,
    Bank,
}

/// <summary>
/// Встроенное уведомление: только внутри продукта, без почты и СМС. Пишется в одной транзакции с событием, о котором сообщает.
/// RecipientId — ИНН клиента или ID агента; у банка — null: очередь общая, прочитал один — прочитали все.
/// </summary>
public sealed class Notification
{
    private Notification() => Title = Text = string.Empty; // для EF Core

    public Notification(RecipientRole role, string? recipientId, string title, string text, DateTimeOffset at, Guid? applicationId = null, Guid? mandateId = null, Guid? loanId = null)
    {
        Id = Guid.CreateVersion7(at);
        Role = role;
        RecipientId = recipientId;
        Title = Cut(title, 160);
        Text = Cut(text, 500);
        CreatedAt = at;
        ApplicationId = applicationId;
        MandateId = mandateId;
        LoanId = loanId;
    }

    public Guid Id { get; private set; }
    public RecipientRole Role { get; private set; }
    public string? RecipientId { get; private set; }
    public string Title { get; private set; }
    public string Text { get; private set; }
    public Guid? ApplicationId { get; private set; }
    public Guid? MandateId { get; private set; }
    public Guid? LoanId { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset? ReadAt { get; private set; }

    public void MarkRead(DateTimeOffset now) => ReadAt ??= now;

    private static string Cut(string value, int max) => value.Length > max ? value[..(max - 1)] + "…" : value;
}

/// <summary>Кому адресован список: клиент видит только свои, агент — только свои, банк — общую очередь.</summary>
public sealed record Recipient(RecipientRole Role, string? Id)
{
    public static Recipient Client(string inn) => new(RecipientRole.Client, new Inn(inn).Value);
    public static Recipient Agent(string agentId) => new(RecipientRole.Agent, agentId);
    public static readonly Recipient Bank = new(RecipientRole.Bank, null);
}

public interface INotificationRepository
{
    Task<IReadOnlyList<Notification>> ListAsync(Recipient recipient, bool unreadOnly, int limit, CancellationToken ct);
    Task<int> CountUnreadAsync(Recipient recipient, CancellationToken ct);
    Task<Notification?> FindAsync(Guid id, CancellationToken ct);
    Task SaveChangesAsync(CancellationToken ct);
    Task MarkAllReadAsync(Recipient recipient, DateTimeOffset now, CancellationToken ct);
}

public sealed record NotificationList(int Unread, IReadOnlyList<Notification> Items);

public sealed class NotificationService(INotificationRepository repository, TimeProvider clock)
{
    public const int MaxItems = 50;

    public async Task<NotificationList> ListAsync(Recipient recipient, bool unreadOnly, CancellationToken ct) =>
        new(await repository.CountUnreadAsync(recipient, ct), await repository.ListAsync(recipient, unreadOnly, MaxItems, ct));

    /// <summary>Чужое уведомление неотличимо от несуществующего (404).</summary>
    public async Task MarkReadAsync(Recipient recipient, Guid id, CancellationToken ct)
    {
        var notification = await repository.FindAsync(id, ct);
        if (notification is null || notification.Role != recipient.Role || notification.RecipientId != recipient.Id)
            throw new NotFoundException($"Уведомление {id} не найдено");
        notification.MarkRead(clock.GetUtcNow());
        await repository.SaveChangesAsync(ct);
    }

    public Task MarkAllReadAsync(Recipient recipient, CancellationToken ct) => repository.MarkAllReadAsync(recipient, clock.GetUtcNow(), ct);
}
