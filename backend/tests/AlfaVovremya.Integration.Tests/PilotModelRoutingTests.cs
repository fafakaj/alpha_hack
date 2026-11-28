using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using AlfaVovremya.Application.Collection;
using AlfaVovremya.Infrastructure;
using AlfaVovremya.Infrastructure.Collection;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace AlfaVovremya.Integration.Tests;

public sealed partial class PilotModelRoutingTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"pilot-router-{Guid.NewGuid():N}.sqlite");
    private string WitnessPath => _path + ".witness";
    private readonly Clock _clock = new();
    private readonly Recorder _receiver = new();
    private readonly IConfigurationRoot _config;
    private readonly List<ServiceProvider> _replicas = [];
    private readonly PilotModelLedger _ledger;
    private CancellationToken Ct => TestContext.Current.CancellationToken;

    public PilotModelRoutingTests()
    {
        _config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["PilotModelRouting:LedgerPath"] = _path, ["PilotModelRouting:PaidEnabled"] = "true",
            ["PilotModelRouting:WitnessPath"] = WitnessPath,
            ["PilotModelRouting:ApiKey"] = "synthetic", ["PilotModelRouting:PaidModel"] = "openai/gpt-4o-mini",
            ["PilotModelRouting:Currency"] = "RUB", ["PilotModelRouting:TariffVersion"] = "synthetic-v1",
            ["PilotModelRouting:TariffValidUntil"] = "2031-01-01T00:00:00Z",
            ["PilotModelRouting:InputRubPerMillion"] = "1", ["PilotModelRouting:OutputRubPerMillion"] = "2",
            ["PilotModelRouting:BillingUnitRub"] = "0.000001", ["PilotModelRouting:MinimumRub"] = "2",
            ["PilotModelRouting:LocalBaseUrl"] = "http://localhost:11434/"
        }).Build();
        _ledger = new(_path, _clock, WitnessPath);
        _ledger.Initialize();
    }

    private IPilotModelRouter Replica()
    {
        var services = new ServiceCollection();
        services.AddSingleton<TimeProvider>(_clock);
        services.AddSingleton(new PilotModelProvider(new HttpClient(_receiver, disposeHandler: false)));
        services.AddPilotModelRouting(_config);
        var sp = services.BuildServiceProvider();
        _replicas.Add(sp);
        return sp.GetRequiredService<IPilotModelRouter>();
    }

    private static PilotModelRequest Request(string text = "Пожалуй, остановлюсь на полутора годах.") => new(Guid.NewGuid(), 1, Guid.NewGuid(),
        PilotModelTask.InterpretTerm, [new(Guid.NewGuid(), text)], ExternalPermission: true);

    [Theory]
    [InlineData("598.01", 0)]
    [InlineData("598.00", 1)]
    [InlineData("597.99", 1)]
    public async Task Last_two_rubles_are_reserved_before_post(string spent, int sends)
    {
        var router = Replica();
        await Spend(router, spent);
        var r = await router.RouteAsync(Request(), Ct);
        Assert.Equal(1 + sends, _receiver.External.Count);
        Assert.Equal(sends == 0 ? PilotModelRoute.LocalQwen : PilotModelRoute.RouterAi, r.Route);
        Assert.Equal(sends + 1, Read("SELECT COUNT(*) FROM charges"));
    }

    private async Task Spend(IPilotModelRouter router, string amount)
    {
        _config["PilotModelRouting:MinimumRub"] = amount;
        _receiver.Cost = decimal.Parse(amount, System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal(PilotModelRoute.RouterAi, (await router.RouteAsync(Request(), Ct)).Route);
        _config["PilotModelRouting:MinimumRub"] = "2";
        _receiver.Cost = 0.8m;
    }

    [Fact]
    public async Task Two_processes_compete_for_the_last_two_rubles()
    {
        const string env = "ALFA_TEST_PILOT_MODEL_RACE";
        if (Environment.GetEnvironmentVariable(env) is { } shared)
        {
            _config["PilotModelRouting:LedgerPath"] = Path.Combine(shared, "ledger.db");
            _config["PilotModelRouting:WitnessPath"] = Path.Combine(shared, "witness.db");
            _receiver.ReceiptDirectory = shared;
            var router = Replica();
            File.WriteAllText(Path.Combine(shared, Environment.ProcessId + ".ready"), "");
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(Ct);
            deadline.CancelAfter(TimeSpan.FromSeconds(45));
            while (!File.Exists(Path.Combine(shared, "start"))) await Task.Delay(20, deadline.Token);
            await router.RouteAsync(Request(), deadline.Token);
            return;
        }

        var dir = Directory.CreateTempSubdirectory("pilot-race-");
        try
        {
            var path = Path.Combine(dir.FullName, "ledger.db");
            var witness = Path.Combine(dir.FullName, "witness.db");
            new PilotModelLedger(path, _clock, witness).Initialize();
            _config["PilotModelRouting:LedgerPath"] = path;
            _config["PilotModelRouting:WitnessPath"] = witness;
            await Spend(Replica(), "598");
            var assembly = typeof(PilotModelRoutingTests).Assembly;
            var apphost = Path.Combine(AppContext.BaseDirectory, assembly.GetName().Name! + (OperatingSystem.IsWindows() ? ".exe" : ""));
            var start = new ProcessStartInfo(apphost) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            start.ArgumentList.Add("-method");
            start.ArgumentList.Add(typeof(PilotModelRoutingTests).FullName + "." + nameof(Two_processes_compete_for_the_last_two_rubles));
            start.Environment[env] = dir.FullName;
            using var first = Process.Start(start)!;
            using var second = Process.Start(start)!;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(60));
            try
            {
                while (dir.GetFiles("*.ready").Length < 2 && !first.HasExited && !second.HasExited)
                    await Task.Delay(20, timeout.Token);
                File.WriteAllText(Path.Combine(dir.FullName, "start"), "");
                await Task.WhenAll(first.WaitForExitAsync(timeout.Token), second.WaitForExitAsync(timeout.Token));
                foreach (var p in new[] { first, second })
                    Assert.True(p.ExitCode == 0, await p.StandardOutput.ReadToEndAsync(Ct) + await p.StandardError.ReadToEndAsync(Ct));
                Assert.Single(dir.GetFiles("*.post"));
                Assert.Equal(2, Read("SELECT COUNT(*) FROM charges", path));
                Assert.Equal(598_800_000, Read("SELECT SUM(charged) FROM charges", path));
            }
            finally
            {
                if (!first.HasExited) first.Kill(entireProcessTree: true);
                if (!second.HasExited) second.Kill(entireProcessTree: true);
            }
        }
        finally { dir.Delete(recursive: true); }
    }

    [Fact]
    public async Task Independent_replicas_compete_for_final_reserve_and_replay_once()
    {
        var a = Replica();
        var b = Replica();
        await Spend(a, "598");
        _receiver.Wait = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var req = Request();
        var sending = a.RouteAsync(req, Ct);
        await _receiver.Entered.Task.WaitAsync(Ct);
        Assert.Equal("budget", (await b.RouteAsync(Request(), Ct)).Reason);
        Assert.Equal("operation_pending", (await b.RouteAsync(req, Ct)).Reason);
        Assert.Equal(2, _receiver.External.Count);
        Assert.Equal(2_000_000, Read("SELECT SUM(reserved) FROM charges WHERE charged IS NULL"));
        _receiver.Wait.SetResult();
        var first = await sending;
        Assert.Equal(first, await Replica().RouteAsync(req, Ct));
        Assert.Equal("operation_conflict", (await b.RouteAsync(req with { Revision = 2 }, Ct)).Reason);
        Assert.Equal(2, _receiver.External.Count);
        Assert.Equal(598_800_000, Read("SELECT SUM(charged) FROM charges"));
    }

    [Fact]
    public async Task Restored_valid_ledger_cannot_replay_money_or_reinitialize_the_witness()
    {
        var old = File.ReadAllBytes(_path);
        await Spend(Replica(), "598");
        var latest = File.ReadAllBytes(_path);
        File.WriteAllBytes(_path, old); // Offline restore. All connections are closed after each call.
        var replica = Replica();
        Assert.Equal("ledger_witness_mismatch_restore_verified_ledger", (await replica.RouteAsync(Request(), Ct)).Reason);
        Assert.Throws<PilotLedgerMismatchException>(() => _ledger.ReadBudget());
        Assert.Throws<PilotLedgerMismatchException>(() => _ledger.Initialize());
        Assert.Throws<PilotLedgerMismatchException>(() => _ledger.ReconcileVerified(_receiver.External.Single(), "old", 0));
        Assert.Single(_receiver.External);
        File.WriteAllBytes(_path, latest);
        Assert.Equal(2m, _ledger.ReadBudget().AvailableRub);
        _ledger.Initialize(); // Checking an existing valid pair is idempotent.
        Assert.Equal(2m, _ledger.ReadBudget().AvailableRub);
    }

    [Fact]
    public async Task Missing_witness_cannot_be_recreated_from_existing_ledger()
    {
        File.Delete(WitnessPath);
        Assert.Equal("ledger_unavailable", (await Replica().RouteAsync(Request(), Ct)).Reason);
        Assert.Throws<SqliteException>(() => _ledger.Initialize());
        Assert.False(File.Exists(WitnessPath));
        Assert.Empty(_receiver.External);
    }

    [Fact]
    public async Task Witness_write_failure_rolls_back_admission_and_keeps_an_already_sent_hold()
    {
        const string fail = "CREATE TRIGGER fail BEFORE UPDATE ON witness_head BEGIN SELECT RAISE(ABORT,'synthetic storage failure'); END";
        var router = Replica();
        Read(fail, WitnessPath);
        Assert.Equal("ledger_unavailable", (await router.RouteAsync(Request(), Ct)).Reason);
        Assert.Empty(_receiver.External);
        Assert.Equal(0, Read("SELECT seq FROM ledger_head"));
        Assert.Equal(0, Read("SELECT COUNT(*) FROM charges"));
        Read("DROP TRIGGER fail", WitnessPath);
        Read("CREATE TRIGGER fail BEFORE INSERT ON charges BEGIN SELECT RAISE(ABORT,'synthetic ledger failure'); END");
        Assert.Equal("ledger_unavailable", (await router.RouteAsync(Request(), Ct)).Reason);
        Assert.Empty(_receiver.External);
        Assert.Equal(0, Read("SELECT seq FROM witness_head", WitnessPath));
        Read("DROP TRIGGER fail");
        _receiver.Wait = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = router.RouteAsync(Request(), Ct);
        await _receiver.Entered.Task.WaitAsync(Ct);
        Read(fail, WitnessPath);
        _receiver.Wait.SetResult();
        Assert.Equal("ledger_unavailable", (await pending).Reason);
        Assert.Equal(2m, _ledger.ReadBudget().ReservedRub);
        Assert.Equal(0m, _ledger.ReadBudget().ChargedRub);
        Read("DROP TRIGGER fail", WitnessPath);
        Assert.True(_ledger.ReconcileVerified(_receiver.External.Single(), "verified", 0.8m));
        Assert.Equal(599.2m, _ledger.ReadBudget().AvailableRub);
    }

    [Theory]
    [InlineData("timeout")]
    [InlineData("timeout_after_headers")]
    public async Task Two_timeouts_release_slots_at_pinned_guarantee_but_keep_both_liabilities(string mode)
    {
        _config["PilotModelRouting:GuaranteedGenerationLifetimeSeconds"] = "120";
        _receiver.Mode = mode;
        var router = Replica();
        for (var i = 0; i < 2; i++)
            Assert.Equal("provider_timeout", (await router.RouteAsync(Request(), Ct)).Reason);
        Assert.Equal(2, Read("SELECT SUM(active) FROM charges"));
        _config["PilotModelRouting:GuaranteedGenerationLifetimeSeconds"] = "1"; // Cannot shorten earlier guarantees.
        _clock.Now = _clock.Now.AddSeconds(119);
        _clock.WallCorrection = TimeSpan.FromHours(1);
        Assert.Equal("slot_held_until_provider_deadline", (await Replica().RouteAsync(Request(), Ct)).Reason);
        Assert.Equal(2, _receiver.External.Count);
        _clock.Now = _clock.Now.AddSeconds(1);
        _receiver.Mode = "ok";
        Assert.Equal(PilotModelRoute.RouterAi, (await Replica().RouteAsync(Request(), Ct)).Route);
        Assert.Equal(3, _receiver.External.Count);
        Assert.Equal(4m, _ledger.ReadBudget().ReservedRub);
        Assert.Equal(0, Read("SELECT SUM(active) FROM charges"));
    }

    [Fact]
    public async Task No_guarantee_keeps_slots_until_verified_end_and_only_matching_receipt_releases_money()
    {
        _receiver.Mode = "timeout";
        var router = Replica();
        await router.RouteAsync(Request(), Ct);
        await router.RouteAsync(Request(), Ct);
        _clock.Now = _clock.Now.AddDays(1);
        _config["PilotModelRouting:GuaranteedGenerationLifetimeSeconds"] = "1";
        Assert.Equal("slot_held_verify_provider_end_or_final_receipt", (await Replica().RouteAsync(Request(), Ct)).Reason);
        var id = _receiver.External.First();
        Assert.False(_ledger.ConfirmGenerationEndedVerified(Guid.NewGuid(), "unknown"));
        Assert.True(_ledger.ConfirmGenerationEndedVerified(id, "terminal-1"));
        Assert.False(_ledger.ConfirmGenerationEndedVerified(_receiver.External.Last(), "terminal-1"));
        Assert.Equal(4m, _ledger.ReadBudget().ReservedRub);
        _receiver.Mode = "ok";
        Assert.Equal(PilotModelRoute.RouterAi, (await router.RouteAsync(Request(), Ct)).Route);
        Assert.False(_ledger.ReconcileVerified(id, "different", 0));
        Assert.Equal(4m, _ledger.ReadBudget().ReservedRub);
        Assert.True(_ledger.ReconcileVerified(id, "terminal-1", 0.8m));
        Assert.Equal(2m, _ledger.ReadBudget().ReservedRub);
    }

    [Fact]
    public async Task Timeout_holds_across_midnight_and_verified_report_settles_once()
    {
        var a = Replica();
        await Spend(a, "596");
        _config["PilotModelRouting:MinimumRub"] = "4";
        _receiver.Mode = "timeout";
        var req = Request();
        var first = await a.RouteAsync(req, Ct);
        var id = _receiver.External.Last();
        Assert.Equal(PilotModelRoute.LocalQwen, first.Route);
        Assert.Equal("provider_timeout", first.Reason);
        Assert.Equal(4_000_000, Read("SELECT SUM(reserved) FROM charges WHERE charged IS NULL"));
        _clock.Now = _clock.Now.AddSeconds(2);
        _receiver.Mode = "ok";
        _config["PilotModelRouting:MinimumRub"] = "597";
        Assert.Equal("budget", (await Replica().RouteAsync(Request(), Ct)).Reason);
        Assert.False(_ledger.ReconcileVerified(Guid.NewGuid(), "unknown", 0));
        Assert.True(_ledger.ReconcileVerified(id, "verified-receipt", 0.8m));
        Assert.True(_ledger.ReconcileVerified(id, "verified-receipt", 0.8m));
        Assert.Equal(596_800_000, Read("SELECT SUM(charged) FROM charges WHERE day='2030-01-01'"));
        Assert.Equal(first, await a.RouteAsync(req, Ct));
        Assert.Equal(2, _receiver.External.Count);
    }

    [Theory]
    [InlineData("invalid_json", false)]
    [InlineData("invalid_candidate", true)]
    [InlineData("wrong_source", true)]
    [InlineData("wrong_months", true)]
    [InlineData("extra_field", true)]
    [InlineData("truncated", true)]
    [InlineData("missing_usage", false)]
    [InlineData("negative_cost", false)]
    [InlineData("partial_usage", false)]
    public async Task Quality_and_billing_are_independent(string mode, bool charged)
    {
        _receiver.Mode = mode;
        var r = await Replica().RouteAsync(Request(), Ct);
        Assert.Equal(18, r.Candidate?.Months);
        Assert.Single(_receiver.External);
        var validCandidate = mode is "missing_usage" or "negative_cost" or "partial_usage";
        Assert.Equal(validCandidate ? PilotModelRoute.RouterAi : PilotModelRoute.LocalQwen, r.Route);
        Assert.Equal(charged ? 1 : 0, Read("SELECT COUNT(charged) FROM charges"));
        Assert.Equal(validCandidate ? 0 : 1, _receiver.Local);
    }

    [Fact]
    public async Task Charge_over_reservation_stops_all_replicas()
    {
        _receiver.Cost = 3;
        await Replica().RouteAsync(Request(), Ct);
        Assert.Equal(3_000_000, Read("SELECT SUM(charged) FROM charges"));
        Assert.Equal("billing_discrepancy", (await Replica().RouteAsync(Request(), Ct)).Reason);
        Assert.Single(_receiver.External);
    }

    [Fact]
    public async Task Abandoned_unsent_claim_expires_but_dispatched_claim_survives_restart()
    {
        var held = _ledger.Claim(Request(), "synthetic", 600_000_000, 500, "synthetic-v1", "", Ct);
        Assert.True(held.Paid);
        Assert.False(_ledger.ReconcileVerified(Guid.Parse(held.Attempt), "not-sent", 0));
        _clock.Now = _clock.Now.AddMinutes(1);
        Assert.Equal(PilotModelRoute.RouterAi, (await Replica().RouteAsync(Request(), Ct)).Route);
        Assert.False(_ledger.MarkDispatch(held.Attempt, Ct));
        Assert.Single(_receiver.External);
        var second = _ledger.Claim(Request(), "another", 599_000_000, 500, "synthetic-v1", "", Ct);
        Assert.True(_ledger.MarkDispatch(second.Attempt, Ct));
        _clock.Now = _clock.Now.AddHours(1);
        Assert.Equal("budget", (await Replica().RouteAsync(Request(), Ct)).Reason);
        Assert.Equal(599_000_000, Read("SELECT reserved FROM charges WHERE charged IS NULL"));
    }

    [Fact]
    public async Task Late_owner_returns_the_published_result_and_settles_billing()
    {
        var req = Request();
        var a = Replica();
        _receiver.Wait = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var delayed = a.RouteAsync(req, Ct);
        await _receiver.Entered.Task.WaitAsync(Ct);
        _clock.Now = _clock.Now.AddMinutes(2);
        var recovered = await Replica().RouteAsync(req, Ct);
        Assert.Equal("interrupted", recovered.Reason);
        Assert.Equal(2_000_000, Read("SELECT reserved FROM charges WHERE charged IS NULL"));
        _receiver.Wait.SetResult();
        Assert.Equal(recovered, await delayed);
        Assert.Equal(800_000, Read("SELECT charged FROM charges"));
        Assert.Single(_receiver.External);
        Assert.Equal(0, _receiver.Local);
    }

    [Fact]
    public async Task Cancellation_after_dispatch_preserves_accounting_and_prevents_local_retry()
    {
        var a = Replica();
        var req = Request();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        _receiver.Wait = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = a.RouteAsync(req, stop.Token);
        await _receiver.Entered.Task.WaitAsync(Ct);
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        Assert.Equal("canceled", (await a.RouteAsync(req, Ct)).Reason);
        Assert.Single(_receiver.External);
        Assert.Equal(0, _receiver.Local);
        Assert.Equal(2_000_000, Read("SELECT reserved FROM charges WHERE charged IS NULL"));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => a.RouteAsync(Request(), stop.Token));
        Assert.Equal(1, Read("SELECT COUNT(*) FROM operations"));
    }

    [Fact]
    public async Task Human_phrase_is_grounded_and_ambiguous_or_negated_term_stays_open()
    {
        var a = Replica();
        var req = Request("Пожалуй, остановлюсь на полутора годах.");
        var accepted = await a.RouteAsync(req, Ct);
        Assert.Equal(PilotModelRoute.RouterAi, accepted.Route);
        Assert.Equal(new PilotTermCandidate(18, req.Fragments[0].Id, req.Fragments[0].Text), accepted.Candidate);
        var previousPosts = _receiver.External.Count;
        var known = await a.RouteAsync(Request("на полтора года"), Ct);
        Assert.Equal(PilotModelRoute.Rules, known.Route);
        Assert.Equal(18, known.Candidate?.Months);
        Assert.Equal(previousPosts, _receiver.External.Count);
        foreach (var text in new[] { "не на полтора года", "до лета", "хотел на полтора года, теперь на три" })
        {
            var reply = await a.RouteAsync(Request(text), Ct);
            Assert.Null(reply.Candidate);
            Assert.Equal(PilotModelRoute.Rules, reply.Route);
        }
    }

    [Fact]
    public async Task One_external_error_one_local_error_then_rules()
    {
        _receiver.Mode = "invalid_json";
        _receiver.LocalMode = "invalid_json";
        var a = Replica();
        var req = Request();
        var reply = await a.RouteAsync(req, Ct);
        Assert.Equal(PilotModelRoute.Rules, reply.Route);
        Assert.Null(reply.Candidate);
        Assert.Equal(reply, await a.RouteAsync(req, Ct));
        Assert.Single(_receiver.External);
        Assert.Equal(1, _receiver.Local);
    }

    [Fact]
    public void Tiny_tariff_rounds_up_each_component_in_rubles()
    {
        _config["PilotModelRouting:MinimumRub"] = "0";
        _config["PilotModelRouting:InputRubPerMillion"] = "0.001";
        _config["PilotModelRouting:OutputRubPerMillion"] = "0.002";
        _config["PilotModelRouting:BillingUnitRub"] = "0.01";
        Assert.Equal(20_000, PilotRoutingSettings.Read(_config).UpperCost(2000, _clock.Now));
    }

    [Fact]
    public async Task Shared_breaker_allows_one_half_open_probe()
    {
        var a = Replica();
        _receiver.Mode = "unauthorized";
        Assert.Equal("provider_auth", (await a.RouteAsync(Request(), Ct)).Reason);
        Assert.Equal("circuit_open", (await Replica().RouteAsync(Request(), Ct)).Reason);
        _clock.Now = _clock.Now.AddMinutes(16);
        _receiver.Mode = "ok";
        _receiver.Wait = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var probe = a.RouteAsync(Request(), Ct);
        await _receiver.Entered.Task.WaitAsync(Ct);
        Assert.Equal("circuit_open", (await Replica().RouteAsync(Request(), Ct)).Reason);
        _receiver.Wait.SetResult();
        Assert.Equal(PilotModelRoute.RouterAi, (await probe).Route);
        Assert.Equal(PilotModelRoute.RouterAi, (await a.RouteAsync(Request(), Ct)).Route);
        Assert.Equal(3, _receiver.External.Count);
    }

    [Fact]
    public async Task Two_in_flight_per_team_and_six_attempts_per_deal()
    {
        var a = Replica();
        var b = Replica();
        _receiver.Wait = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var req = Request();
        var one = a.RouteAsync(req, Ct);
        var two = b.RouteAsync(Request() with { DealId = req.DealId }, Ct);
        Assert.Equal("external_busy", (await a.RouteAsync(Request(), Ct)).Reason);
        _receiver.Wait.SetResult();
        await Task.WhenAll(one, two);
        for (var i = 0; i < 4; i++)
            Assert.Equal(PilotModelRoute.RouterAi, (await b.RouteAsync(Request() with { DealId = req.DealId }, Ct)).Route);
        Assert.Equal("deal_limit", (await a.RouteAsync(Request() with { DealId = req.DealId }, Ct)).Reason);
        Assert.Equal(6, _receiver.External.Count);
    }

    [Theory]
    [InlineData("Currency", "USD")]
    [InlineData("PaidModel", "unknown")]
    [InlineData("BaseUrl", "https://unrelated.invalid/")]
    [InlineData("PaidEnabled", "false")]
    [InlineData("InputRubPerMillion", "0")]
    [InlineData("InputRubPerMillion", "not-a-number")]
    [InlineData("OutputRubPerMillion", "-1")]
    [InlineData("BillingUnitRub", "0")]
    [InlineData("TariffValidUntil", "2029-12-31")]
    [InlineData("ApiKey", "")]
    public async Task Unverified_tariff_or_key_goes_local(string name, string value)
    {
        _config["PilotModelRouting:" + name] = value;
        var r = await Replica().RouteAsync(Request(), Ct);
        Assert.Equal(PilotModelRoute.LocalQwen, r.Route);
        Assert.Empty(_receiver.External);
        Assert.Equal(0, Read("SELECT COUNT(*) FROM charges"));
    }

    [Fact]
    public async Task Permission_templates_explicit_terms_and_empty_input()
    {
        var a = Replica();
        var req = Request("36 месяцев");
        Assert.Equal(36, (await a.RouteAsync(req, Ct)).Candidate?.Months);
        foreach (var task in new[] { PilotModelTask.ClarifyingQuestion, PilotModelTask.Summary })
        {
            var r = await a.RouteAsync(Request() with { Task = task, TemplateText = "Срок — 36 месяцев." }, Ct);
            Assert.Equal(PilotModelRoute.Rules, r.Route);
            Assert.Equal("Срок — 36 месяцев.", r.TemplateText);
        }
        Assert.Equal("empty", (await a.RouteAsync(Request() with { Fragments = [] }, Ct)).Reason);
        Assert.Equal("invalid_fragment", (await a.RouteAsync(Request(" "), Ct)).Reason);
        Assert.Equal(0, _receiver.Local);
        Assert.Equal("external_permission", (await a.RouteAsync(Request() with { ExternalPermission = false }, Ct)).Reason);
        Assert.Empty(_receiver.External);
        Assert.Equal(1, _receiver.Local);
    }

    [Fact]
    public async Task Fragment_and_complete_packet_limits()
    {
        var a = Replica();
        var three = Enumerable.Range(0, 3).Select(_ => Request().Fragments[0]).ToArray();
        var accepted = await a.RouteAsync(Request() with { Fragments = three }, Ct);
        Assert.Equal(PilotModelRoute.RouterAi, accepted.Route);
        Assert.Equal("invalid_packet", (await a.RouteAsync(Request() with { Fragments = [.. three, Request().Fragments[0]] }, Ct)).Reason);
        var f = Request("x").Fragments[0];
        var overhead = PilotTermPacket.InputUpperBound(new PilotTermPacket([f]).Encode(false)) - 1;
        foreach (var n in new[] { 1999, 2000, 2001 })
        {
            var before = _receiver.External.Count;
            var input = f with { Text = new string('x', n - overhead) };
            Assert.Equal(n, PilotTermPacket.InputUpperBound(new PilotTermPacket([input]).Encode(false)));
            await a.RouteAsync(Request() with { Fragments = [input] }, Ct);
            Assert.Equal(before + (n <= 2000 ? 1 : 0), _receiver.External.Count);
        }
    }

    [Fact]
    public async Task Missing_ledger_and_untrusted_local_host_never_send()
    {
        var a = Replica();
        _config["PilotModelRouting:LocalBaseUrl"] = "https://unrelated.invalid/";
        var r = await a.RouteAsync(Request("до лета") with { ExternalPermission = false }, Ct);
        Assert.Null(r.Candidate);
        File.Delete(_path);
        Assert.Equal("ledger_unavailable", (await a.RouteAsync(Request(), Ct)).Reason);
        Assert.False(File.Exists(_path));
        Assert.Empty(_receiver.External);
        Assert.Equal(0, _receiver.Local);
    }

    private long Read(string sql, string? path = null)
    {
        using var db = new SqliteConnection($"Data Source={path ?? _path};Pooling=False");
        db.Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = sql;
        return Convert.ToInt64(cmd.ExecuteScalar());
    }

    public void Dispose()
    {
        foreach (var sp in _replicas) sp.Dispose();
        _receiver.Dispose();
        File.Delete(_path);
        File.Delete(_path + ".cabinet");
        File.Delete(WitnessPath);
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = new(2030, 1, 1, 20, 59, 59, TimeSpan.Zero);
        public TimeSpan WallCorrection;
        public override DateTimeOffset GetUtcNow() => Now + WallCorrection;
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => Now.ToUnixTimeMilliseconds();
    }

    private sealed class Recorder : HttpMessageHandler
    {
        public readonly ConcurrentQueue<Guid> External = new();
        public int Local;
        public decimal Cost = 0.8m;
        public string Mode = "ok";
        public string LocalMode = "ok";
        public string? ReceiptDirectory;
        public TaskCompletionSource? Wait;
        public readonly TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            Assert.Equal(HttpMethod.Post, req.Method);
            var local = req.RequestUri!.IsLoopback;
            var mode = local ? LocalMode : Mode;
            using var body = JsonDocument.Parse(await req.Content!.ReadAsByteArrayAsync(ct));
            var root = body.RootElement;
            if (local)
            {
                Interlocked.Increment(ref Local);
                Assert.Null(req.Headers.Authorization);
                Assert.Equal(320, root.GetProperty("options").GetProperty("num_predict").GetInt32());
            }
            else
            {
                Assert.Equal("https://routerai.ru/api/v1/chat/completions", req.RequestUri.AbsoluteUri);
                Assert.Equal("Bearer synthetic", req.Headers.Authorization?.ToString());
                Assert.Equal(320, root.GetProperty("max_tokens").GetInt32());
                Assert.False(root.TryGetProperty("tools", out _));
                var attempt = Guid.Parse(req.Headers.GetValues("X-Request-ID").Single());
                External.Enqueue(attempt);
                if (ReceiptDirectory != null) File.WriteAllText(Path.Combine(ReceiptDirectory, Guid.NewGuid() + ".post"), attempt.ToString());
                if (Wait != null) { Entered.TrySetResult(); await Wait.Task.WaitAsync(ct); }
            }
            if (mode == "unauthorized") return new(HttpStatusCode.Unauthorized);
            if (mode == "timeout") throw new TaskCanceledException();
            if (mode == "timeout_after_headers") return new(HttpStatusCode.OK) { Content = new TimedOutBody() };
            var fragmentText = root.GetProperty("messages")[1].GetProperty("content").GetString()!;
            using var fragments = JsonDocument.Parse(fragmentText);
            var f = fragments.RootElement[0];
            var match = new Dictionary<string, object?>
            {
                ["months"] = mode == "wrong_months" ? 19 : 18,
                ["quote"] = mode == "invalid_candidate" ? "unquoted" : f.GetProperty("text").GetString(),
                ["sourceId"] = mode == "wrong_source" ? Guid.NewGuid() : f.GetProperty("id").GetGuid()
            };
            if (mode == "extra_field") match.Add("extra", true);
            var message = new { role = "assistant", content = JsonSerializer.Serialize(match) };
            var usage = new Dictionary<string, object?> { ["cost"] = mode == "negative_cost" ? -1 : Cost, ["prompt_tokens"] = 175 };
            if (mode != "partial_usage") usage.Add("completion_tokens", 55);
            var json = mode == "invalid_json" ? "{" : local ? JsonSerializer.Serialize(new { model = PilotRoutingSettings.LocalModel, done = true, done_reason = "stop", prompt_eval_count = 130, eval_count = 22, message })
                : JsonSerializer.Serialize(new
                {
                    id = Guid.NewGuid().ToString(), model = PilotRoutingSettings.Model, usage = mode == "missing_usage" ? null : usage,
                    choices = new[] { new { finish_reason = mode == "truncated" ? "length" : "stop", message } }
                });
            return new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        }
    }

    private sealed class TimedOutBody : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            Task.FromException(new TaskCanceledException());
        protected override bool TryComputeLength(out long length) { length = 0; return false; }
    }
}
