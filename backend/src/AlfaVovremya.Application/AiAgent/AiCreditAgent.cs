using System.Globalization;
using AlfaVovremya.Application.Ai;
using AlfaVovremya.Application.Applications;
using AlfaVovremya.Application.Companies;
using AlfaVovremya.Application.Recommendations;
using AlfaVovremya.Domain.Applications;
using AlfaVovremya.Domain.Borrowers;
using AlfaVovremya.Domain.Common;
using AlfaVovremya.Domain.Lending;
using AlfaVovremya.Domain.Products;
using AlfaVovremya.Domain.Scoring;
using Microsoft.Extensions.Options;

namespace AlfaVovremya.Application.AiAgent;

/// <summary>Акция ИИ-ассистента: банк не платит агенту-посреднику и отдаёт ту же долю клиенту. 0 — акция закончилась.</summary>
public sealed class AiAgentOptions
{
    public const string Section = "AiAgent";

    public decimal CashbackRate { get; set; } = CashbackPolicy.Rate;
}

public sealed record AiAgentFile(string FileName, string ContentType, byte[] Content);

/// <summary>Сообщение клиента ИИ-ассистенту: текст и/или файл. DraftId — досье, которое собирается (клиент создаёт id заранее, как в форме заявки).</summary>
public sealed record AiAgentTurn(Guid DraftId, string? Message, AiAgentFile? File);

/// <summary>Строка досье: значение и откуда оно. Missing — без этого банк заявку не рассмотрит.</summary>
public sealed record DossierField(string Key, string Label, string? Value, string Source, bool Missing);

/// <summary>Что ИИ-ассистент прочитал в файле.</summary>
public sealed record FileReading(string FileName, bool Statement, bool Attached, string Summary, string? Problem);

public sealed record AiCashbackTerms(decimal Rate, decimal MaxAmount, decimal? Expected);

public sealed record AiAgentReply(
    string Text,
    IReadOnlyList<string> Steps,
    IReadOnlyList<string> Questions,
    LoanApplication? Draft,
    IReadOnlyList<DossierField> Dossier,
    FileReading? File,
    bool Ready,
    AiCashbackTerms? Cashback,
    string Mode);

/// <summary>
/// ИИ-ассистент банка вместо агента-посредника: принимает от клиента сообщение и файл, разбирает их, находит пробелы,
/// задаёт уточняющие вопросы и собирает досье — клиентский черновик с источником <see cref="ApplicationSource.AiAgent"/>.
/// Ничего не решает и не отправляет: согласия даёт и заявку отправляет клиент, решение принимает банк.
/// Числа берутся из правил и движка решений; модель (если есть) только разбирает текст клиента в <see cref="NeedParser"/>.
/// </summary>
public sealed class AiCreditAgent(
    LoanApplicationService applications,
    NeedParser parser,
    ProductRecommender recommender,
    CompanyInsightsService companies,
    IOptions<AiAgentOptions> options,
    TimeProvider clock)
{
    public const int MaxMessageLength = AiAgentGuard.MaxMessageLength;
    private static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");
    private readonly StatementParser _statements = new();

    /// <summary>Условия акции для экрана: сколько вернём с суммы. null — акция закончилась.</summary>
    public AiCashbackTerms? Terms(decimal? amount = null) =>
        options.Value.CashbackRate is > 0 and var rate
            ? new AiCashbackTerms(rate, CashbackPolicy.MaxAmount, amount is { } a ? CashbackPolicy.Calculate(a, rate) : null)
            : null;

    public async Task<AiAgentReply> GetAsync(string inn, Guid draftId, CancellationToken ct)
    {
        var profile = await companies.GetProfileAsync(inn, ct);
        var draft = await FindDraftAsync(inn, draftId, ct);
        var decision = draft is null ? null : await SimulateAsync(inn, draft.Product, draft.Amount, draft.TermMonths, ct);
        var (dossier, missing) = Dossier(profile, draft, null, decision, Sources.Saved);
        return new AiAgentReply("", [], missing, draft, dossier, null, draft is not null && missing.Count == 0, CashbackOf(draft), "rules");
    }

    public async Task<AiAgentReply> TurnAsync(string inn, AiAgentTurn turn, string actor, CancellationToken ct)
    {
        var message = AiAgentGuard.Clean(turn.Message);
        if (message.Length == 0 && turn.File is null) throw new DomainException("Напишите, что нужно бизнесу, или приложите файл");
        if (turn.DraftId == Guid.Empty) throw new DomainException("Не указан черновик досье");

        // Тема: не о кредите или попытка поменять правила — в модель не отправляем и досье не трогаем.
        // С файлом текст просто не учитываем: выписку прочитаем как обычно
        var topic = message.Length == 0 ? AiAgentTopic.Credit : AiAgentGuard.Classify(message);
        if (topic != AiAgentTopic.Credit)
        {
            if (turn.File is null)
            {
                var current = await GetAsync(inn, turn.DraftId, ct);
                return current with { Text = topic == AiAgentTopic.Injection ? AiAgentGuard.InjectionReply : AiAgentGuard.OffTopicReply, Mode = "guard" };
            }
            message = "";
        }

        var profile = await companies.GetProfileAsync(inn, ct);
        var draft = await FindDraftAsync(inn, turn.DraftId, ct);
        var steps = new List<string>();
        var mode = "rules";

        // 1. Файл: читаем сразу — клиент видит, что в нём, ещё до того, как досье создано
        StatementSummary? statement = null;
        string? fileProblem = null;
        if (turn.File is { } file)
        {
            steps.Add($"Получил файл «{file.FileName}»");
            if (StatementParser.LooksLikeStatement(file.Content))
            {
                try
                {
                    statement = _statements.Parse(file.Content, profile.Registration.Inn, DateOnly.FromDateTime(clock.GetLocalNow().DateTime));
                    steps.Add("Прочитал выписку: обороты и платежи");
                }
                catch (DomainException ex) { fileProblem = ex.Message; }
            }
        }

        // 2. Сообщение: сумма, срок, цель. Явное в новом сообщении важнее того, что уже в досье
        ParsedNeed? need = null;
        if (message.Length > 0)
        {
            need = await parser.ParseAsync(message, ct);
            mode = need.Source;
            steps.Add("Разобрал сообщение");
        }
        var sources = draft is null ? Sources.None : Sources.Saved;
        var purposeEnum = need?.Purpose;
        var purpose = purposeEnum is { } p ? Capitalize(NeedParser.Title(p)) : draft?.Purpose;
        var amount = need?.Amount ?? draft?.Amount;
        var term = need?.TermMonths ?? draft?.TermMonths;
        if (need?.Purpose is not null) sources = sources with { Purpose = "из вашего сообщения" };
        if (need?.Amount is not null) sources = sources with { Amount = "из вашего сообщения" };
        if (need?.TermMonths is not null) sources = sources with { Term = "из вашего сообщения" };

        // 3. Продукт: подбираем, когда изменилась цель или сумма. Только продукты без обязательного залога — залог ИИ-ассистент не оценивает
        var product = draft is null ? (CreditProduct?)null : ProductCatalog.Get(draft.Product);
        var changed = need is { } n && (n.Purpose is not null || n.Amount is not null);
        string? nothingFits = null;
        if (purpose is not null && (changed || product is null) && (amount is not null || purposeEnum == LoanPurpose.CashGap))
        {
            var result = await recommender.RecommendAsync(inn, new NeedRequest(null, purposeEnum ?? Recognize(purpose), amount, term, null), ct);
            steps.Add("Подобрал продукт по цели и условиям банка");
            if (amount is null && result.Need.Amount is { } suggested)
            {
                amount = suggested;
                sources = sources with { Amount = "рассчитал по прогнозу денег на счёте" };
            }
            var choice = result.Products.FirstOrDefault(r => r.Eligible && ProductCatalog.Get(r.Product).Collateral != CollateralPolicy.Required);
            if (choice is null) nothingFits = result.NothingFits ?? "Под эту задачу нет продукта без залога. Залоговый кредит оформите в «Подобрать кредит».";
            else
            {
                product = ProductCatalog.Get(choice.Product);
                sources = sources with { Product = "подобрал ИИ-ассистент: подходит под цель, без залога" };
                if (term is null && choice.Offer?.TermMonths is { } offered)
                {
                    term = offered;
                    sources = sources with { Term = "предложил ИИ-ассистент — напишите, если нужен другой" };
                }
            }
        }
        if (product is not null && term is null)
        {
            term = product.MinTerm;
            sources = sources with { Term = "предложил ИИ-ассистент — напишите, если нужен другой" };
        }

        // 4. Досье = черновик. Создаём, когда известны продукт, сумма и цель; суммы вне продукта — вопрос клиенту, а не ошибка
        string? termsProblem = null;
        if (product is not null && amount is { } amt && term is { } t && purpose is not null && nothingFits is null)
        {
            var fixedAmount = Math.Clamp(Math.Round(amt, 2), product.MinAmount, product.MaxAmount);
            var fixedTerm = Math.Clamp(t, product.MinTerm, product.MaxTerm);
            if (fixedAmount != amt) termsProblem = $"По продукту «{product.Name}» сумма — от {Rub(product.MinAmount)} до {Rub(product.MaxAmount)}. Поставил {Rub(fixedAmount)} — поправьте, если нужно.";
            if (fixedTerm != t) termsProblem = (termsProblem is null ? "" : termsProblem + " ") + $"Срок по продукту — от {product.MinTerm} до {product.MaxTerm} мес., поставил {fixedTerm}.";
            var same = draft is not null && draft.Product == product.Code && draft.Amount == fixedAmount && draft.TermMonths == fixedTerm && draft.Purpose == purpose;
            if (!same)
            {
                var terms = new DraftTerms(product.Code, fixedAmount, fixedTerm, purpose.Length > 200 ? purpose[..200] : purpose, false, false);
                var rate = options.Value.CashbackRate > 0 ? options.Value.CashbackRate : (decimal?)null;
                draft = await applications.SaveClientDraftAsync(inn, turn.DraftId, draft?.DraftRevision ?? 0, terms, ApplicationSource.AiAgent, actor, ct, (true, rate));
                steps.Add(draft.DraftRevision == 1 ? "Создал досье" : "Обновил досье");
            }
        }

        // 5. Файл в досье: выписку разбирает тот же код, что у формы; другие файлы — как документ для банка
        var attached = false;
        if (turn.File is { } upload && draft is not null && fileProblem is null)
        {
            try
            {
                var kind = statement is not null ? DocumentKind.BankStatement : DocumentKind.Other;
                draft = await applications.UploadDocumentAsync(draft.Id, new UploadedFile(upload.FileName, upload.ContentType, upload.Content, kind), actor, ct);
                attached = true;
                steps.Add("Приложил файл к досье");
            }
            catch (DomainException ex) { fileProblem = ex.Message; }
        }

        var decision = draft is null ? null : await SimulateAsync(inn, draft.Product, draft.Amount, draft.TermMonths, ct);
        if (decision is not null) steps.Add("Посчитал платёж по правилам банка");
        var (dossier, missing) = Dossier(profile, draft, statement, decision, sources);
        var reading = turn.File is { } f ? Reading(f, statement, attached, fileProblem, decision) : null;
        var ready = draft is not null && missing.Count == 0;
        var text = Compose(draft, reading, decision, missing, ready, nothingFits, termsProblem);
        return new AiAgentReply(text, steps, missing, draft, dossier, reading, ready, CashbackOf(draft), mode);
    }

    private sealed record Sources(string Product, string Amount, string Term, string Purpose)
    {
        public static readonly Sources None = new("", "", "", "");
        public static readonly Sources Saved = new("в досье", "в досье", "в досье", "в досье");
    }

    private async Task<LoanApplication?> FindDraftAsync(string inn, Guid id, CancellationToken ct)
    {
        LoanApplication found;
        try { found = await applications.GetOwnedAsync(inn, id, ct); }
        catch (NotFoundException) { return null; }
        if (found.Channel != ApplicationChannel.Direct || found.Source != ApplicationSource.AiAgent) throw new NotFoundException("Досье не найдено");
        if (found.Status != ApplicationStatus.Draft) throw new DomainException($"Досье уже передано в банк — заявка A-{found.Number}. Начните новое.");
        return found;
    }

    private async Task<Decision?> SimulateAsync(string inn, ProductCode product, decimal amount, int term, CancellationToken ct)
    {
        try { return await companies.SimulateAsync(inn, new LoanRequest(product, amount, term, false, false), ct); }
        catch (DomainException) { return null; }
    }

    private AiCashbackTerms? CashbackOf(LoanApplication? draft) =>
        draft?.CashbackRate is { } rate
            ? new AiCashbackTerms(rate, CashbackPolicy.MaxAmount, CashbackPolicy.Calculate(draft.Amount, rate))
            : Terms(draft?.Amount);

    private static (IReadOnlyList<DossierField> Fields, IReadOnlyList<string> Missing) Dossier(
        CompanyProfile profile, LoanApplication? draft, StatementSummary? fresh, Decision? decision, Sources sources)
    {
        var fields = new List<DossierField>();
        var missing = new List<string>();
        var reg = profile.Registration;
        fields.Add(new("company", "Компания", $"{reg.Name}, ИНН {reg.Inn}", reg.Inn.Length == 12 ? "ЕГРИП" : "ЕГРЮЛ", false));
        if (draft is null)
        {
            fields.Add(new("purpose", "Цель", null, "", true));
            fields.Add(new("amount", "Сумма", null, "", true));
            missing.Add("На что нужны деньги и сколько? Например: «2 млн на оборудование на 24 месяца».");
        }
        else
        {
            var product = ProductCatalog.Get(draft.Product);
            fields.Add(new("product", "Продукт", product.Name, Or(sources.Product, "в досье"), false));
            fields.Add(new("amount", "Сумма", Rub(draft.Amount), Or(sources.Amount, "в досье"), false));
            fields.Add(new("term", "Срок", $"{draft.TermMonths} мес.", Or(sources.Term, "в досье"), false));
            fields.Add(new("purpose", "Цель", draft.Purpose, Or(sources.Purpose, "в досье"), false));
        }

        var statement = draft?.Documents.LastOrDefault(d => d.Statement is not null)?.Statement ?? fresh;
        if (profile.BankSeesTurnover)
            fields.Add(new("turnover", "Обороты", $"{Rub(profile.AverageMonthlyTurnover)} в месяц", "счёт в банке — выписка не нужна", false));
        else if (statement is not null)
            fields.Add(new("turnover", "Обороты", $"{Rub(statement.AvgMonthlyInflow)} в месяц", $"выписка {statement.From:dd.MM.yyyy}–{statement.To:dd.MM.yyyy}", false));
        else
        {
            fields.Add(new("turnover", "Выписка", null, "счёт в другом банке — нужна выписка за 3–6 месяцев", true));
            missing.Add("Приложите выписку по счёту из другого банка за последние 3–6 месяцев — выгрузку 1С (.txt) или CSV из банк-клиента.");
        }

        if (decision?.Offer is { } offer && draft is not null)
        {
            var payment = offer.Revolving is not null
                ? $"плата за лимит {Rub(offer.LimitFeePerMonth)} в месяц, проценты — только за выбранное"
                : $"{Rub(offer.MonthlyPayment)} в месяц под {offer.Rate.ToString("P1", Ru)}"
                  // Расчёт урезал сумму — платёж за неё, а не за запрошенную: так и пишем
                  + (offer.Amount < draft.Amount ? $" — за {Rub(offer.Amount)}, столько банк предварительно готов дать" : "");
            fields.Add(new("payment", "Платёж", payment, decision.NeedsStatement ? "предварительно, уточнит выписка" : "предварительный расчёт банка", false));
        }
        return (fields, missing);
    }

    private static FileReading Reading(AiAgentFile file, StatementSummary? statement, bool attached, string? problem, Decision? decision)
    {
        if (problem is not null) return new(file.FileName, statement is not null, false, "Файл не принят.", problem);
        if (statement is null)
            return new(file.FileName, false, attached,
                attached ? "Приложил к досье — его посмотрит банк. Автоматически я читаю только выписки 1С и CSV."
                         : "Это не выписка — сам прочитать не смогу. Приложу к досье, как только оно будет создано.", null);
        var summary = $"Выписка за {statement.From:dd.MM.yyyy}–{statement.To:dd.MM.yyyy}, {statement.Operations} операций. " +
                      $"Поступления в среднем {Rub(statement.AvgMonthlyInflow)} в месяц, списания — {Rub(statement.AvgMonthlyOutflow)}.";
        if (statement.DebtServiceOutflow > 0) summary += $" Платежи по другим кредитам за период — {Rub(statement.DebtServiceOutflow)}.";
        if (decision?.Offer is { Revolving: null } offer && statement.AvgMonthlyInflow > 0)
            summary += $" Платёж {Rub(offer.MonthlyPayment)} — {(offer.MonthlyPayment / statement.AvgMonthlyInflow).ToString("P0", Ru)} среднемесячных поступлений.";
        if (statement.Days < StatementSummary.MinDays) summary += $" Период короче {StatementSummary.MinDays} дней — банк может попросить выписку за больший срок.";
        if (!attached) summary += " Приложу её к досье, как только узнаю сумму и цель.";
        return new(file.FileName, true, attached, summary, null);
    }

    private static string Compose(LoanApplication? draft, FileReading? file, Decision? decision, IReadOnlyList<string> missing, bool ready, string? nothingFits, string? termsProblem)
    {
        var parts = new List<string>();
        if (file is not null) parts.Add(file.Problem is { } p ? $"Файл «{file.FileName}» не принят: {p}" : $"Файл «{file.FileName}» получил. {file.Summary}");
        if (nothingFits is not null) parts.Add(nothingFits);
        if (draft is not null)
        {
            var product = ProductCatalog.Get(draft.Product);
            parts.Add($"В досье: {product.Name}, {Rub(draft.Amount)} на {draft.TermMonths} мес., цель — {draft.Purpose.ToLower(Ru)}.");
            if (decision?.Offer is { Revolving: null } o)
                parts.Add(o.Amount < draft.Amount
                    ? $"Предварительно банк готов дать меньше — {Rub(o.Amount)}, платёж {Rub(o.MonthlyPayment)} в месяц. Можно отправить как есть — банк предложит свои условия — или уменьшить сумму."
                    : $"Предварительно платёж {Rub(o.MonthlyPayment)} в месяц — точные условия после решения банка.");
            else if (decision is { Offer: null, NeedsStatement: false }) parts.Add("Предварительный расчёт на этих условиях не проходит — банк может предложить меньшую сумму или срок длиннее.");
        }
        if (termsProblem is not null) parts.Add(termsProblem);
        if (missing.Count > 0) parts.Add("Чтобы передать досье в банк, не хватает: " + string.Join(" ", missing));
        if (ready) parts.Add("Досье полное. Проверьте его справа: если всё верно — отметьте согласия и нажмите «Отправить в банк». Я ничего не отправляю без вас.");
        return string.Join(" ", parts);
    }

    /// <summary>Цель из сохранённого текста досье — чтобы подбор не терял её на следующих сообщениях.</summary>
    private static LoanPurpose? Recognize(string purpose) => NeedParser.ParseWithRules(purpose).Purpose;

    private static string Or(string value, string fallback) => string.IsNullOrEmpty(value) ? fallback : value;

    private static string Capitalize(string s) => s.Length == 0 ? s : char.ToUpper(s[0], Ru) + s[1..];

    private static string Rub(decimal value) => value.ToString("#,0.##", Ru) + " ₽";
}
