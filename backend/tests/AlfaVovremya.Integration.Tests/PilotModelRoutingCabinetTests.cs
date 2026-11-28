using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AlfaVovremya.Application;
using AlfaVovremya.Api;
using AlfaVovremya.Application.Collection;
using AlfaVovremya.Domain.Agents;
using AlfaVovremya.Domain.Common;
using AlfaVovremya.Infrastructure.Persistence;
using AlfaVovremya.TestKit;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;

using AlfaVovremya.Infrastructure.Collection;
using static AlfaVovremya.Integration.Tests.CollectionCabinetTests;

namespace AlfaVovremya.Integration.Tests;

public sealed partial class PilotModelRoutingTests
{
    [Theory]
    [InlineData("ok", "RouterAi", 1, 0, 80, 0)]
    [InlineData("timeout", "LocalQwen", 1, 1, 0, 200)]
    [InlineData("budget", "LocalQwen", 0, 1, 0, 0)]
    [InlineData("both", "Rules", 1, 1, 0, 200)]
    public async Task Cabinets_charge_only_for_the_returned_term(string mode, string route, int posts,
        int local, int chargedKopecks, int pendingKopecks)
    {
        const string inn = "7704301663";
        const string basis = "/api/v1/companies/" + inn + "/collection";
        const string queue = "/api/v1/agent/collection";
        var cfg = _config.AsEnumerable().ToDictionary(p => p.Key, p => p.Value);
        cfg["Database:MigrateOnStartup"] = "false";
        cfg["Host:Surfaces"] = "client,agent";
        cfg["Collection:Enabled"] = "true";
        cfg["Collection:SyntheticCompanies"] = inn;
        cfg["Demo:Enabled"] = "true";
        await using var factory = new ApiFactory("Host=unused;Database=unused", cfg);
        _clock.Now = factory.Clock.Now;
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite($"Data Source={_path}.cabinet;Pooling=False").Options;
        var pipeline = Options.Create(new PipelineOptions());
        var mandate = AgentMandate.Request(new("agent-1", "Агент", "Учебная"), new Inn(inn), MandateRights.All, 10, _clock.Now);
        mandate.Confirm("Клиент", _clock.Now);
        await using (var db = new AppDbContext(options, pipeline))
        {
            await db.Database.EnsureCreatedAsync(Ct);
            await db.Database.ExecuteSqlRawAsync("CREATE TABLE login_windows(subject TEXT PRIMARY KEY,hits INTEGER NOT NULL,expires_at INTEGER NOT NULL)", Ct);
            db.AgentMandates.Add(mandate);
            await db.SaveChangesAsync(Ct);
        }
        await using var app = factory.WithWebHostBuilder(b => b.ConfigureServices(s =>
        {
            s.Replace(ServiceDescriptor.Scoped(_ => new AppDbContext(options, pipeline)));
            s.Replace(ServiceDescriptor.Singleton(new PilotModelProvider(new HttpClient(_receiver, false))));
        }));
        if (mode == "budget") await Spend(Replica(), "600");
        var before = _ledger.ReadBudget();
        var sent = _receiver.External.Count;
        _receiver.Mode = mode is "timeout" or "both" ? "timeout" : "ok";
        _receiver.LocalMode = mode == "both" ? "invalid_json" : "ok";

        using var client = app.CreateClient();
        using var agent = app.CreateClient();
        await Login(client, $"/api/v1/companies/{inn}/session", new { password = ApiFactory.DemoPassword });
        await Login(agent, "/api/v1/agent/login", new { login = "sokolova", password = "alfa-demo" });
        factory.Gateway.RegistryOffline = mode == "ok";
        var start = await Json(await Post(client, basis, new { mandateId = mandate.Id }, "start"));
        if (mode == "ok") Assert.Equal("unavailable", start.GetProperty("registryStatus").GetString());
        factory.Gateway.RegistryOffline = false;
        var id = start.GetProperty("id").GetGuid();
        var path = $"{basis}/{id}";
        var review = $"{queue}/{id}";

        if (mode == "ok")
        {
            var live = app.Services.GetRequiredService<IConfiguration>();
            live["Collection:UploadsPerMinute"] = "1";
            using var invalid = await Message(client, path, 1, "bad-pdf", "bad-signature",
                ("text", "Пожалуй, остановлюсь на полутора годах."), ("allowExternalTerm", "true"));
            Assert.Equal(HttpStatusCode.UnprocessableEntity, invalid.StatusCode);
            using var limited = await Message(client, path, 1, "too-fast", "bad-signature",
                ("text", "Пожалуй, остановлюсь на полутора годах."), ("allowExternalTerm", "true"));
            Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
            Assert.NotNull(limited.Headers.RetryAfter);
            Assert.Equal(1, (await Json(await client.GetAsync(path, Ct))).GetProperty("version").GetInt32());
            Assert.Equal(0L, Read("SELECT COUNT(*) FROM token_attempts"));
            Assert.Equal(sent, _receiver.External.Count);
            Assert.Equal(0, _receiver.Local);
            live["Collection:UploadsPerMinute"] = "10";
        }

        async Task<JsonElement> Attach(int version, string key, string msg, string title, string total)
        {
            var bytes = PilotDocumentReaderTests.Pdf([title, "Покупатель: ООО Северный цех", "ИНН покупателя: " + inn,
                "ИНН поставщика: 7710140679", "Предмет: станок СТ-4", total + ": 4 200 000,00 руб."]);
            using var form = new MultipartFormDataContent();
            form.Add(new StringContent(version.ToString()), "version");
            form.Add(new StringContent(msg), "text");
            var file = new ByteArrayContent(bytes);
            file.Headers.ContentType = new("application/pdf");
            form.Add(file, "file", key + ".pdf");
            return await Json(await Send(client, path + "/messages", form, key));
        }
        var first = await Attach(1, "m1", "Нужны 4 млн на станок. Счёт прикрепил, договор завтра пришлю.", "Счёт на оплату № 1", "Итого");
        Assert.Equal("found", first.GetProperty("registryStatus").GetString());
        Assert.Single(first.GetProperty("inbox").EnumerateArray());
        Assert.Equal(0, (await Json(await agent.GetAsync(queue, Ct))).GetArrayLength());
        var terms = await Attach(2, "m3", "На 36 месяцев, 200 тысяч добавим сами.", "Договор поставки № 2", "Цена договора");
        Assert.Equal(36, terms.GetProperty("termMonths").GetInt32());
        var version = terms.GetProperty("version").GetInt32();
        if (mode == "ok")
        {
            var delivery = await Json(await Message(client, path, version++, "delivery", null, ("text", "Срок поставки станка уточню завтра")));
            Assert.Equal(36, delivery.GetProperty("termMonths").GetInt32());
            var refusal = await Json(await Message(client, path, version++, "refuse-term", null,
                ("text", "Кредит на 36 месяцев нам больше не подходит из-за переноса поставки станка")));
            Assert.Equal(JsonValueKind.Null, refusal.GetProperty("termMonths").ValueKind);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await Post(client, path + "/confirm",
                new { version, shareWithAgent = true }, "empty-term")).StatusCode);
            Assert.Empty((await Json(await agent.GetAsync(queue, Ct))).EnumerateArray());
            await Json(await Message(client, path, version++, "set-term", null, ("termMonths", "36")));
        }
        await Json(await Post(client, path + "/confirm", new { version = version++, shareWithAgent = true }, "confirm"));
        Assert.Equal(1, (await Json(await agent.GetAsync(queue, Ct))).GetArrayLength());
        await Json(await Post(agent, review + "/decisions", new { version = version++, decision = "return", question = "Уточните срок?", field = "termMonths" }, "return"));
        Assert.Equal(sent, _receiver.External.Count);
        Assert.Equal(0, _receiver.Local);
        var neutral = await Json(await Message(client, path, version++, "neutral", null, ("text", "Спасибо, уточню")));
        Assert.Single(neutral.GetProperty("inbox").EnumerateArray(), q => q.GetProperty("text").GetString() == "Уточните срок?");
        Assert.Empty((await Json(await agent.GetAsync(queue, Ct))).EnumerateArray());
        for (var retry = 0; retry < 2; retry++)
        {
            var revised = await Json(await Message(client, path, version, "term", null, ("text", "Пожалуй, остановлюсь на полутора годах."), ("allowExternalTerm", "true")));
            Assert.Equal(route, revised.GetProperty("modelRoute").GetString());
            if (mode == "both") Assert.Equal(JsonValueKind.Null, revised.GetProperty("termMonths").ValueKind);
            else Assert.Equal(18, revised.GetProperty("termMonths").GetInt32());
        }
        var revision = version + 1;
        if (mode == "both") await Json(await Message(client, path, revision++, "form", null, ("termMonths", "18")));
        await Json(await Post(client, path + "/confirm", new { version = revision, shareWithAgent = true }, "again"));
        var accepted = await Json(await Post(agent, review + "/decisions", new { version = revision + 1, decision = "accept" }, "accept"));
        Assert.Equal("accepted", accepted.GetProperty("status").GetString());
        if (mode == "ok")
        {
            var v = accepted.GetProperty("version").GetInt32();
            var source = accepted.GetProperty("documents")[0].GetProperty("sourceId").GetGuid();
            using var original = await agent.GetAsync($"{review}/sources/{source}", Ct);
            Assert.Equal(HttpStatusCode.OK, original.StatusCode);
            var withdrawn = await Json(await Post(client, path + "/withdraw", new { version = v }, "stop-sharing"));
            Assert.Equal("accepted", withdrawn.GetProperty("status").GetString());
            Assert.Equal(accepted.GetProperty("confirmedVersion").GetInt32(), withdrawn.GetProperty("confirmedVersion").GetInt32());
            Assert.False(withdrawn.GetProperty("shared").GetBoolean());
            Assert.Equal(HttpStatusCode.NotFound, (await agent.GetAsync($"{review}/sources/{source}", Ct)).StatusCode);
            Assert.Empty((await Json(await agent.GetAsync(queue, Ct))).EnumerateArray());
        }
        Assert.Equal(sent + posts, _receiver.External.Count);
        Assert.Equal(local, _receiver.Local);
        var after = _ledger.ReadBudget();
        Assert.Equal(before.ChargedRub + chargedKopecks / 100m, after.ChargedRub);
        Assert.Equal(before.ReservedRub + pendingKopecks / 100m, after.ReservedRub);
    }

    private static PilotModelRequest SizedPacket(Guid deal, int input, bool local)
    {
        var request = Request() with { DealId = deal, ExternalPermission = !local };
        var fragment = request.Fragments.Single();
        var size = PilotTermPacket.InputUpperBound(new PilotTermPacket([fragment]).Encode(local));
        fragment = fragment with { Text = fragment.Text.PadRight(fragment.Text.Length + input - size) };
        Assert.Equal(input, PilotTermPacket.InputUpperBound(new PilotTermPacket([fragment]).Encode(local)));
        return request with { Fragments = [fragment] };
    }

    [Fact]
    public async Task Two_workers_race_for_the_last_2320_team_tokens()
    {
        _config["PilotModelRouting:DailyTokenLimit"] = "2320";
        _receiver.Wait = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<PilotModelResult> Send(IPilotModelRouter router)
        {
            await start.Task.WaitAsync(Ct);
            return await router.RouteAsync(SizedPacket(Guid.NewGuid(), 2000, false), Ct);
        }
        var a = Send(Replica());
        var b = Send(Replica());
        start.SetResult();
        try
        {
            await _receiver.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
            var loser = await (await Task.WhenAny(a, b).WaitAsync(TimeSpan.FromSeconds(10), Ct));
            Assert.Equal("daily_token_limit", loser.Reason);
            Assert.Single(_receiver.External);
            Assert.Equal(0, _receiver.Local);
            Assert.Equal(2320L, Read("SELECT SUM(reserved) FROM token_attempts WHERE used IS NULL"));
        }
        finally { _receiver.Wait.TrySetResult(); }
        Assert.Single(await Task.WhenAll(a, b), r => r.Route == PilotModelRoute.RouterAi);
        Assert.Equal(230L, Read("SELECT SUM(used) FROM token_attempts"));
        Assert.Equal(0.80m, _ledger.ReadBudget().ChargedRub);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(1)]
    public async Task Deal_token_ceiling_counts_paid_and_local_across_replicas(int excess)
    {
        const int ceiling = 13920;
        var deal = Guid.NewGuid();
        var router = Replica();
        Assert.Equal(PilotModelRoute.RouterAi, (await router.RouteAsync(Request() with { DealId = deal }, Ct)).Route);
        _receiver.LocalMode = "invalid_json";
        for (var i = 0; i < 4; i++) await router.RouteAsync(SizedPacket(deal, 2000, true), Ct);
        await router.RouteAsync(SizedPacket(deal, 1770 + excess, true), Ct);
        Assert.Equal(5, _receiver.Local);
        const string used = "SELECT SUM(coalesce(used,reserved)) FROM token_attempts";
        Assert.Equal(ceiling - 2320L + excess, Read(used));
        var result = await Replica().RouteAsync(SizedPacket(deal, 2000, true), Ct);
        Assert.Equal(excess > 0, result.Reason == "deal_token_limit");
        Assert.Equal(excess > 0 ? 5 : 6, _receiver.Local);
        Assert.Equal(excess > 0 ? ceiling - 2320L + excess : ceiling + (long)excess, Read(used));
        Assert.Equal(PilotModelRoute.RouterAi, (await Replica().RouteAsync(Request(), Ct)).Route);
    }

    [Fact]
    public async Task Unreported_usage_survives_restart_and_midnight_across_both_routes()
    {
        var request = Request();
        var input = PilotTermPacket.InputUpperBound(new PilotTermPacket(request.Fragments.ToArray()).Encode(false));
        var passage = request.Fragments[0];
        request = request with { Fragments = [passage with { Text = passage.Text.PadRight(passage.Text.Length + 2000 - input) }] };
        _config["PilotModelRouting:DailyTokenLimit"] = "2320";
        _receiver.Mode = "timeout";
        Assert.Equal(PilotModelRoute.Rules, (await Replica().RouteAsync(request, Ct)).Route);
        Assert.Single(_receiver.External);
        Assert.Equal(0, _receiver.Local);
        Assert.Equal(2320, Read("SELECT reserved FROM token_attempts WHERE used IS NULL"));
        _clock.Now = _clock.Now.AddDays(1);
        Assert.Equal("daily_token_limit", (await Replica().RouteAsync(Request(), Ct)).Reason);
        var id = Assert.Single(_receiver.External);
        Assert.True(_ledger.ReconcileTokensVerified(id, "paid", 175, 55));
        Assert.True(_ledger.ReconcileTokensVerified(id, "paid", 175, 55));
        Assert.False(_ledger.ReconcileTokensVerified(id, "paid", 175, 54));
        Assert.Equal(2m, _ledger.ReadBudget().ReservedRub);
        _receiver.Mode = "ok";
        Assert.Equal(PilotModelRoute.RouterAi, (await Replica().RouteAsync(Request(), Ct)).Route);
    }
}
