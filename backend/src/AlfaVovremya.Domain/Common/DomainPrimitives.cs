namespace AlfaVovremya.Domain.Common;

/// <summary>Нарушение бизнес-правила. API превращает его в 409/422, а не в 500.</summary>
public class DomainException(string message) : Exception(message);

/// <summary>Действие над устаревшей версией: данные изменились после того, как человек их открыл. API отвечает 409.</summary>
public sealed class StaleVersionException(string message) : DomainException(message);

public interface IDomainEvent
{
    DateTimeOffset OccurredAt { get; }
}

/// <summary>Корень агрегата копит доменные события; инфраструктура забирает их при сохранении (outbox).</summary>
public abstract class AggregateRoot
{
    private readonly List<IDomainEvent> _domainEvents = [];

    public IReadOnlyList<IDomainEvent> DomainEvents => _domainEvents;

    protected void Raise(IDomainEvent domainEvent) => _domainEvents.Add(domainEvent);

    public void ClearDomainEvents() => _domainEvents.Clear();
}
