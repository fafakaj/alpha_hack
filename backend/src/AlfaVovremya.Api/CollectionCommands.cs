using System.Globalization;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using AlfaVovremya.Application;
using AlfaVovremya.Application.Collection;
using AlfaVovremya.Domain.Common;

namespace AlfaVovremya.Api;

internal sealed record CollectionUpload(string Name, string Type, byte[] Bytes, string Hash);
internal sealed record CollectionSubmission(int Version, CollectionInput Input, CollectionUpload? Upload, bool AllowExternalTerm)
{
    private Task<PilotDocumentReadResult>? parsed;

    // A transaction retry may see a newer storage ETag. Reuse only the local result from this authorized request.
    internal Task<PilotDocumentReadResult> ReadOnceAsync(IPilotDocumentReader reader, Guid deal, Guid source, string inn, CancellationToken ct)
    {
        var file = Upload ?? throw new InvalidOperationException("Отсутствует файл для разбора");
        return parsed ??= reader.ReadVersionAsync(deal, source, Version, file.Name, file.Type, file.Bytes, inn, ct);
    }
    public object Fingerprint => new { Input, AllowExternalTerm, name = Upload?.Name, type = Upload?.Type, hash = Upload?.Hash };

    public static async Task<CollectionSubmission> ReadAsync(HttpRequest request, CancellationToken ct)
    {
        if (!request.HasFormContentType) throw new DomainException("Нужна форма сообщения");
        var form = await request.ReadFormAsync(ct);
        if (form.Any(p => p.Value.Count != 1) || form.Files.Count > 1) throw new DomainException("Повтор поля формы");
        string? Field(string name) => form[name].FirstOrDefault()?.Trim() is { Length: > 0 } s ? s : null;
        decimal? Money(string name) => Field(name) is not { } raw ? null :
            decimal.TryParse(raw, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n)
            && raw.Length <= 20 && (!raw.Contains('.') || raw.Length - raw.IndexOf('.') - 1 <= 2) ? n : throw new DomainException("Проверьте сумму");
        int? Integer(string name) => Field(name) is not { } raw ? null :
            int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : throw new DomainException("Проверьте целое число");
        DateOnly? promise = Field("promiseContractOn") is not { } rawDate ? null :
            DateOnly.TryParseExact(rawDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            && date.Year is >= 2000 and <= 2100 ? date : throw new DomainException("Проверьте дату обещания");
        var input = new CollectionInput(Field("text"), Money("requestedAmount"), Integer("termMonths"), Money("contributionAmount"), promise);
        var version = Integer("version") ?? throw new DomainException("Укажите версию");
        CollectionUpload? upload = null;
        if (form.Files.FirstOrDefault() is { } file)
        {
            if (file.Name != "file" || file.Length == 0 || file.FileName.Length > 255) throw new DomainException("Проверьте вложение");
            if (file.Length > 5 * 1024 * 1024) throw new BadHttpRequestException("Файл больше 5 МиБ", 413);
            var name = Path.GetFileName(file.FileName.Replace('\\', '/'));
            if (name.Length == 0 || name.Any(char.IsControl) || file.ContentType.Length > 100) throw new DomainException("Проверьте имя и тип файла");
            using var buffer = new MemoryStream((int)file.Length);
            await file.CopyToAsync(buffer, ct);
            var bytes = buffer.ToArray();
            upload = new(name, file.ContentType, bytes, Convert.ToHexStringLower(SHA256.HashData(bytes)));
        }
        if (upload == null && input == new CollectionInput(null, null, null, null, null))
            throw new DomainException("Добавьте сообщение или файл");
        return new(version, input, upload, Field("allowExternalTerm") == "true");
    }
}

internal sealed partial class CollectionCommands(IPilotDocumentReader reader, IPilotModelRouter router, IDocumentStore files,
    CollectionStore store, TimeProvider clock)
{
    public async Task MessageAsync(CollectionDossier d, CollectionSubmission request, string key, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        // Stable source and task IDs across object-state CAS retries.
        var ids = Convert.FromHexString(CollectionStore.Hash(new { d.Id, key }));
        var sourceId = new Guid(ids[..16]);
        var operationId = new Guid(ids[16..]);
        var input = request.Input;
        var allowsLanguageTask = true;
        CollectionAttachment? newAttachment = null;
        d.Apply(input, sourceId, now);
        if (request.Upload is { } upload)
        {
            // A retry with another filename is a receipt, not a second document or a new material change.
            if (d.Files.Any(f => f.Active && f.Hash == upload.Hash))
            {
                if (d.Changes.Count == 0)
                {
                    d.Changes.Add("Повторно получен тот же файл: " + upload.Name);
                    return;
                }
            }
            else
            {
                var today = MoscowDay(now);
                var batch = d.Files.Where(f => MoscowDay(f.At) == today).DistinctBy(f => f.Hash).ToList();
                if (batch.All(f => f.Hash != upload.Hash) && (batch.Count >= 10 || batch.Sum(f => f.Size) + upload.Bytes.Length > 25 * 1024 * 1024))
                    throw new DomainException("Дневной лимит вложений по досье исчерпан");
                var fileId = new Guid(Convert.FromHexString(CollectionStore.Hash(new { d.Id, request.Version, upload.Hash }))[..16]);
                var read = await request.ReadOnceAsync(reader, d.Id, fileId, d.CompanyInn, ct);
                allowsLanguageTask = read.AllowsLanguageTask;
                if (read.Issue == "parser_busy") throw new BadHttpRequestException("Разбор занят. Повторите загрузку через несколько секунд.", 429);
                var attachment = CollectionDocuments.FromReader(read, d.CompanyInn, upload.Hash, fileId, upload.Name, upload.Bytes.Length, now);
                attachment = attachment with { Document = attachment.Document with { Skill = read.Skill, NextStep = read.NextStep } };
                foreach (var role in new[] { "invoice", "contract" }.Where(role => attachment.ForRole(role) != null))
                    foreach (var old in d.Files.Where(f => f.Active && f.ForRole(role) != null)) old.Active = false;
                using var stream = new MemoryStream(upload.Bytes, writable: false);
                await files.AddAsync(d.Id, fileId, stream, upload.Type, ct);
                d.Files.Add(attachment);
                newAttachment = attachment;
                d.Changes.Add("Получен файл: " + upload.Name);
            }
        }
        if (allowsLanguageTask && input.Text is { } text && input.TermMonths == null && TermPassage().IsMatch(text))
        {
            var result = await router.RouteAsync(new(d.Id, request.Version, operationId, PilotModelTask.InterpretTerm,
                [new(sourceId, text)], request.AllowExternalTerm && store.PermitsExternalTerms(d.CompanyInn)), ct);
            if (result.Reason is "operation_pending" or "operation_conflict")
                throw new StaleVersionException("Уточнение этой редакции уже обрабатывается. Обновите досье и повторите команду.");
            d.ModelRoute = result.Route.ToString();
            if (result.Candidate is { Months: >= 1 and <= 600 } candidate && candidate.SourceId == sourceId && candidate.Quote == text)
            {
                d.TermMonths = candidate.Months;
                d.Statements.RemoveAll(e => e.Field == "termMonths");
                d.Statements.Add(new("termMonths", candidate.Months.ToString(CultureInfo.InvariantCulture), sourceId, null, text));
                d.Changes.Add($"Срок: {candidate.Months} мес.");
            }
        }
        if (d.ReturnQuestion != null && d.ReturnField is { } field &&
            (d.Statements.Any(s => s.SourceId == sourceId && s.Field == field) ||
             newAttachment?.ForRole(field)?.Document.Status == "complete"))
        {
            d.ReturnField = null;
            d.ReturnQuestion = null;
        }
        d.Evaluate(now, store.AutoQuestions);
    }

    // Only a single duration utterance from the synthetic deal may enter language routing.
    // Amounts, company identities, documents, other messages and client metadata stay outside the packet.
    [GeneratedRegex(@"\A(?:(?:пожалуй,? |я |остановлюсь |хочу взять |планирую взять |мне нужен срок |мне нужно |беру |на |срок |кредита |— |– |- )*(?:(?:[0-9]{1,3}|полтора|полутора|два|три|восемнадцать|двадцать четыре|тридцать шесть) (?:лет|год|года|годах|месяц|месяца|месяцев)))[.!]?\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex TermPassage();

    internal static DateOnly MoscowDay(DateTimeOffset now) => DateOnly.FromDateTime(now.ToOffset(TimeSpan.FromHours(3)).DateTime);

    internal static void Confirm(CollectionDossier d, bool share, DateTimeOffset now)
    {
        if (!share || d.Status != "awaitingConfirmation" || d.OpenItems.Count != 0)
            throw new DomainException("Закройте открытые пункты и подтвердите передачу агенту");
        d.Evaluate(now, false);
        if (d.Status != "awaitingConfirmation") return;
        d.ConfirmedVersion = d.Version - 1;
        d.Shared = true;
        d.Status = "queued";
        if (d.ChangesAfterReturn is { } changes) d.Changes = [.. changes];
        d.Changes.Add("Клиент подтвердил условия и передачу агенту");
    }

    internal static void Decision(CollectionDossier d, string? decision, string? question, DateTimeOffset now, string? field = null)
    {
        if (d.Status != "queued" || !d.Shared || d.ConfirmedVersion == null) throw CollectionStore.Stale();
        if (!d.RuleAppliesAt(now))
        {
            d.Evaluate(now, false);
            return;
        }
        switch (decision)
        {
            case "accept" when string.IsNullOrWhiteSpace(question):
                d.Status = "accepted";
                d.Changes.Add("Агент подтвердил комплект документов");
                break;
            case "return" when question?.Trim() is { Length: > 0 and <= 400 } q && !q.Any(char.IsControl) &&
                q.Count(c => c == '?') <= 1:
                d.Status = "returned";
                d.ReturnField = field ?? (q.Contains("срок", StringComparison.OrdinalIgnoreCase) ? "termMonths" : null);
                if (d.ReturnField is not ("termMonths" or "contributionAmount" or "requestedAmount" or "invoice" or "contract"))
                    throw new DomainException("Выберите поле или документ для уточнения");
                d.ChangesAfterReturn = [];
                d.ReturnQuestion = q;
                d.OpenItems = [q];
                d.Deliver(q, now);
                d.Changes.Add("Агент вернул досье с вопросом");
                break;
            default: throw new DomainException("Выберите подтверждение или возврат с одним вопросом");
        }
    }
}
