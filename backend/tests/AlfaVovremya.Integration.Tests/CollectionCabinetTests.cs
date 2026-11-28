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

namespace AlfaVovremya.Integration.Tests;

public sealed class CollectionCabinetTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private const string InnA = "7704301663";
    private const string Base = "/api/v1/companies/" + InnA + "/collection";
    private const string Queue = "/api/v1/agent/collection";

    // The document reader has its own extraction corpus. This boundary fake supplies page-grounded synthetic evidence.
    private sealed class Reader : IPilotDocumentReader
    {
        public int Reads;
        public Task<PilotDocumentReadResult> ReadAsync(string fileName, string contentType, ReadOnlyMemory<byte> content,
            string tenantInn, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref Reads);
            var invoice = Encoding.UTF8.GetString(content.Span) == "invoice";
            var kind = invoice ? PilotDocumentRole.Invoice : PilotDocumentRole.Contract;
            var facts = new List<PilotDocumentFact>();
            var text = new StringBuilder();
            void Fact(string label, string field, string value)
            {
                var quote = label + " " + value;
                facts.Add(new(field, value, 1, text.Length, quote));
                text.AppendLine(quote);
            }
            Fact("ИНН поставщика", PilotDocumentFields.SellerInn, "7710140679");
            Fact("Покупатель", PilotDocumentFields.BuyerInn, tenantInn);
            Fact("Предмет", PilotDocumentFields.Item, "станок СТ-4");
            Fact("Валюта", PilotDocumentFields.Currency, "RUB");
            Fact("Итого, коп.", invoice ? PilotDocumentFields.InvoiceTotal : PilotDocumentFields.ContractPrice, "420000000");
            return Task.FromResult(new PilotDocumentReadResult(PilotReadStatus.Complete, Convert.ToHexStringLower(SHA256.HashData(content.Span)),
                [new(1, 1, kind, PilotPageMethod.TextLayer, text.ToString(), facts, null)], null));
        }
    }

    [Fact]
    public async Task Ordinary_cabinets_confirm_return_replace_replay_and_revoke_current_sources()
    {
        var dir = Directory.CreateTempSubdirectory("collection-http-");
        try
        {
            var connection = $"Data Source={Path.Combine(dir.FullName, "state.sqlite")};Pooling=False";
            var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;
            var pipeline = Options.Create(new PipelineOptions());
            var directory = new Reader();
            await using var factory = new ApiFactory("Host=unused;Database=unused", new Dictionary<string, string?>
            {
                ["Database:MigrateOnStartup"] = "false", ["Collection:Enabled"] = "true",
                ["Host:Surfaces"] = "client,agent", ["PilotModelRouting:PaidEnabled"] = "false"
            });
            var mandate = AgentMandate.Request(new("agent-1", "Агент", "Учебная"), new Inn(InnA),
                MandateRights.All, 10, factory.Clock.Now);
            mandate.Confirm("Демо-клиент", factory.Clock.Now);
            await using (var db = new AppDbContext(options, pipeline))
            {
                await db.Database.EnsureCreatedAsync(Ct);
                await db.Database.ExecuteSqlRawAsync("CREATE TABLE login_windows(subject TEXT PRIMARY KEY, hits INTEGER NOT NULL, expires_at INTEGER NOT NULL)", Ct);
                db.AgentMandates.Add(mandate);
                await db.SaveChangesAsync(Ct);
            }
            await using var app = factory.WithWebHostBuilder(b => b.ConfigureServices(services =>
            {
                services.Replace(ServiceDescriptor.Scoped(_ => new AppDbContext(options, pipeline)));
                services.Replace(ServiceDescriptor.Singleton<IPilotDocumentReader>(directory));
            }));
            using var anonymous = app.CreateClient();
            Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(Base, Ct)).StatusCode);
            using var client = app.CreateClient();
            using var agent = app.CreateClient();
            using var foreign = app.CreateClient();
            await Login(client, "/api/v1/companies/" + InnA + "/session", new { password = ApiFactory.DemoPassword });
            await Login(agent, "/api/v1/agent/login", new { login = "sokolova", password = "alfa-demo" });
            await Login(foreign, "/api/v1/companies/6316159084/session", new { password = ApiFactory.DemoPassword });
            Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(Queue, Ct)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await agent.GetAsync(Base, Ct)).StatusCode);
            var start = await Json(await Post(client, Base, new { mandateId = mandate.Id }, "start"));
            var id = start.GetProperty("id").GetGuid();
            var path = Base + "/" + id;
            var agentPath = Queue + "/" + id;
            Assert.Equal(id, (await Json(await Post(client, Base, new { mandateId = mandate.Id }, "start"))).GetProperty("id").GetGuid());
            Assert.Equal(HttpStatusCode.NotFound, (await foreign.GetAsync("/api/v1/companies/6316159084/collection/" + id, Ct)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await agent.GetAsync(agentPath, Ct)).StatusCode);
            await using (var db = new AppDbContext(options, pipeline))
            {
                var active = new Dictionary<Guid, long> { [Guid.NewGuid()] = factory.Clock.Now.AddSeconds(2).ToUnixTimeMilliseconds() };
                db.Set<CollectionUploadWindow>().Add(new() { CompanyInn = "parse/" + id.ToString("N"), Active = JsonSerializer.Serialize(active) });
                await db.SaveChangesAsync(Ct);
            }
            using var busy = await Message(client, path, 1, "simultaneous", "invoice");
            Assert.Equal(HttpStatusCode.TooManyRequests, busy.StatusCode);
            Assert.Equal(0, directory.Reads);
            factory.Clock.Now = factory.Clock.Now.AddSeconds(3);
            var m1 = await Json(await Message(client, path, 1, "m1", "invoice", ("text","Нужны 4 млн на станок. Счёт прикрепил, договор завтра пришлю.")));
            Assert.Equal(4_200_000m, m1.GetProperty("price").GetDecimal());
            Assert.Equal(200_000m, m1.GetProperty("difference").GetDecimal());
            var question = Assert.Single(m1.GetProperty("inbox").EnumerateArray()).GetProperty("text").GetString()!;
            Assert.Contains("месяц", question);
            Assert.Contains("200000", question);
            Assert.DoesNotContain("договор", question);
            Assert.Equal(0, (await Json(await agent.GetAsync(Queue, Ct))).GetArrayLength());
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await Post(client, path + "/confirm", new { version = 2, shareWithAgent = true }, "early")).StatusCode);
            var partial = await Json(await Message(client, path, 2, "term", null, ("text","На 36 месяцев")));
            Assert.Equal(36, partial.GetProperty("termMonths").GetInt32());
            Assert.DoesNotContain("месяц", partial.GetProperty("inbox")[1].GetProperty("text").GetString()!);
            var m3 = await Json(await Message(client, path, 3, "m3", "contract", ("contributionAmount","200000")));
            Assert.Equal("awaitingConfirmation", m3.GetProperty("status").GetString());
            var retry = await Json(await Message(client, path, 3, "m3", "contract", ("contributionAmount","200000")));
            Assert.Equal(4, retry.GetProperty("version").GetInt32());
            Assert.Equal(2, directory.Reads);
            Assert.Equal(HttpStatusCode.Conflict, (await Message(client, path, 3, "m3", null, ("termMonths","24"))).StatusCode);

            var confirmed = await Json(await Post(client, path + "/confirm", new { version = 4, shareWithAgent = true }, "confirm"));
            Assert.Equal("queued", confirmed.GetProperty("status").GetString());
            Assert.Equal(1, (await Json(await agent.GetAsync(Queue, Ct))).GetArrayLength());
            var source = m3.GetProperty("documents")[1].GetProperty("sourceId").GetGuid();
            Assert.Equal("contract", await agent.GetStringAsync(agentPath + "/sources/" + source, Ct));
            var receipt = await Json(await Message(client, path, 5, "same-contract", "contract"));
            Assert.Equal(5, receipt.GetProperty("version").GetInt32());
            Assert.Equal(2, directory.Reads);
            var returned = await Json(await Post(agent, agentPath + "/decisions", new { version = 5, decision = "return", question = "Уточните срок?" }, "return"));
            Assert.Equal("returned", returned.GetProperty("status").GetString());
            Assert.Equal(HttpStatusCode.Conflict, (await Post(agent, agentPath + "/decisions", new { version = 5, decision = "accept" }, "other")).StatusCode);
            Assert.Equal(0, (await Json(await agent.GetAsync(Queue, Ct))).GetArrayLength());
            await Json(await Message(client, path, 6, "reply", "new-contract", ("termMonths","24")));
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(path + "/sources/" + source, Ct)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await agent.GetAsync(agentPath, Ct)).StatusCode);
            await Json(await Post(client, path + "/confirm", new { version = 7, shareWithAgent = true }, "reconfirm"));
            Assert.Equal(HttpStatusCode.Conflict, (await Post(agent, agentPath + "/decisions",
                new { version = 5, decision = "return", question = "Уточните срок?" }, "return")).StatusCode);
            var decisions = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ =>
                Post(agent, agentPath + "/decisions", new { version = 8, decision = "accept" }, "accept")));
            foreach (var r in decisions) Assert.Equal(9, (await Json(r)).GetProperty("version").GetInt32());
            Assert.Equal(0, (await Json(await agent.GetAsync(Queue, Ct))).GetArrayLength());
            await using (var db = new AppDbContext(options, pipeline))
            {
                Assert.Equal(10, await db.Set<CollectionRevision>().CountAsync(Ct));
                Assert.Empty(await db.Applications.ToListAsync(Ct));
            }

            var second = await Json(await Post(client, Base, new { mandateId = mandate.Id }, "next-case"));
            var next = Base + "/" + second.GetProperty("id").GetGuid();
            var config = app.Services.GetRequiredService<IConfiguration>();
            config["Collection:AutoQuestions"] = "false";
            var silent = await Json(await Message(client, next, 1, "silent", "invoice", ("requestedAmount","4000000"), ("promiseContractOn","2026-10-21")));
            Assert.Equal(0, silent.GetProperty("inbox").GetArrayLength());
            using var reminders = ActivatorUtilities.CreateInstance<CollectionReminders>(app.Services);
            factory.Clock.Now = factory.Clock.Now.AddDays(1);
            config["Collection:AutoQuestions"] = "true";
            await reminders.TickAsync(Ct);
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(next, Ct)).StatusCode);
            await Login(client, "/api/v1/companies/" + InnA + "/session", new { password = ApiFactory.DemoPassword });
            Assert.Equal(0, (await Json(await client.GetAsync(next, Ct))).GetProperty("inbox").GetArrayLength());
            factory.Clock.Now = factory.Clock.Now.AddDays(1);
            await Login(client, "/api/v1/companies/" + InnA + "/session", new { password = ApiFactory.DemoPassword });
            await Login(agent, "/api/v1/agent/login", new { login = "sokolova", password = "alfa-demo" });
            await reminders.TickAsync(Ct);
            await reminders.TickAsync(Ct);
            Assert.Equal(1, (await Json(await client.GetAsync(next, Ct))).GetProperty("inbox").GetArrayLength());
            config["Collection:Enabled"] = "false";
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await Message(client, next, 3, "off", null, ("termMonths","24"))).StatusCode);
            Assert.Equal(3, (await Json(await client.GetAsync(next, Ct))).GetProperty("version").GetInt32());
            config["Collection:Enabled"] = "true";
            await Json(await Message(client, next, 3, "complete-next", "contract", ("termMonths","36"), ("contributionAmount","200000")));
            await Json(await Post(client, next + "/confirm", new { version = 4, shareWithAgent = true }, "share-next"));
            Assert.Equal(1, (await Json(await agent.GetAsync(Queue, Ct))).GetArrayLength());
            await Json(await Post(client, next + "/withdraw", new { version = 5 }, "withdraw-next"));
            Assert.Equal(0, (await Json(await agent.GetAsync(Queue, Ct))).GetArrayLength());
            var withdrawn = Queue + "/" + second.GetProperty("id").GetGuid();
            Assert.Equal(HttpStatusCode.NotFound, (await agent.GetAsync(withdrawn, Ct)).StatusCode);

            await using (var db = new AppDbContext(options, pipeline))
            {
                var owned = await db.AgentMandates.SingleAsync(Ct);
                owned.Revoke("Клиент", factory.Clock.Now);
                await db.SaveChangesAsync(Ct);
            }
            Assert.Equal(HttpStatusCode.NotFound, (await agent.GetAsync(agentPath, Ct)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await agent.GetAsync(agentPath + "/sources/" + m1.GetProperty("documents")[0].GetProperty("sourceId"), Ct)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await Post(agent, agentPath + "/decisions", new { version = 8, decision = "accept" }, "accept")).StatusCode);
        }
        finally { dir.Delete(true); }
    }

    internal static async Task Login(HttpClient client, string path, object body)
    {
        var login = await Json(await client.PostAsJsonAsync(path, body, Ct));
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", login.GetProperty("accessToken").GetString());
    }

    internal static async Task<JsonElement> Json(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.IsSuccessStatusCode, $"{response.RequestMessage?.RequestUri} {response.StatusCode} {body}");
        return JsonDocument.Parse(body).RootElement.Clone();
    }

    internal static Task<HttpResponseMessage> Post(HttpClient http, string path, object body, string key) =>
        Send(http, path, JsonContent.Create(body), key);

    internal static async Task<HttpResponseMessage> Send(HttpClient http, string path, HttpContent content, string key)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = content };
        request.Headers.Add("Idempotency-Key", key);
        return await http.SendAsync(request, Ct);
    }

    internal static Task<HttpResponseMessage> Message(HttpClient http, string path, int version, string key, string? file,
        params (string Name, string Value)[] fields)
    {
        if (file == null)
        {
            var values = fields.ToDictionary(p => p.Name, p => p.Value);
            values["version"] = version.ToString();
            return Send(http, path + "/messages", new FormUrlEncodedContent(values), key);
        }
        var form = new MultipartFormDataContent { { new StringContent(version.ToString()), "version" } };
        foreach (var (name, value) in fields) form.Add(new StringContent(value), name);
        if (file != null)
        {
            var blob = new ByteArrayContent(Encoding.UTF8.GetBytes(file));
            blob.Headers.ContentType = new("application/pdf");
            form.Add(blob, "file", file + ".pdf");
        }
        return Send(http, path + "/messages", form, key);
    }
}
