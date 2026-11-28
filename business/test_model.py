import unittest
from dataclasses import replace

from business.finance import AUDIT, project, value
from business.model import AgentChannel, Assumptions, SCENARIOS, agent_breakeven, agent_channel, agent_commission, express_unit, npv, simulate


class AgentModelTests(unittest.TestCase):
    def test_commission_uses_cumulative_disbursement_per_application(self):
        self.assertEqual(agent_commission(.000001), .00000001)  # полкопейки округляется вверх
        self.assertEqual(2 * agent_commission(20), .2)          # две отдельные заявки
        first = agent_commission(20)
        second = agent_commission(40) - first
        self.assertAlmostEqual(second, .05)
        self.assertEqual(first + second, .15)
        self.assertEqual(agent_commission(60), .15)

    def test_breakeven_incrementality_gives_zero_npv(self):
        base = SCENARIOS["Базовый"]
        share = agent_breakeven(base)
        self.assertIsNotNone(share)
        self.assertGreater(share, AgentChannel().incrementality)  # в базе канал не окупается — порог выше допущения
        value = npv([r.net for r in agent_channel(base, replace(AgentChannel(), incrementality=share))], base.discount_rate)
        self.assertAlmostEqual(value, 0, places=6)
        self.assertIsNone(agent_breakeven(base, AgentChannel(agent_cac=10)))

    def test_fee_is_paid_on_all_issues_even_without_incremental_sales(self):
        a = Assumptions(years=1, rollout=(1,))
        channel = AgentChannel(active_agents=1, applications_per_agent=4, issued_share=.5,
                               disbursed_amount=40, incrementality=0)
        zero = agent_channel(a, channel)
        negative = agent_channel(a, replace(channel, incrementality=-.5))
        for rows in (zero, negative):
            self.assertEqual([r.commission for r in rows], [.3, 0, 0])
            self.assertEqual([r.issued for r in rows], [2, 0, 0])
        self.assertEqual((zero[0].additional, negative[0].additional), (0, -1))
        unit = express_unit(replace(a, avg_loan=40, avg_term_years=2))
        self.assertAlmostEqual(sum(r.net for r in negative) - sum(r.net for r in zero), -2 * unit.margin)

    def test_standalone_channel_is_independent_of_bank_offer_and_organic_volumes(self):
        base = Assumptions()
        rows = agent_channel(base)
        self.assertEqual(rows, agent_channel(replace(base, online_applications=0, offer_clients=100_000,
                                                     offer_application_lift=.3)))
        self.assertEqual(sum(r.issued for r in rows), 960)
        self.assertAlmostEqual(npv([r.net for r in rows], base.discount_rate), -1.16790125, places=6)


class ReportingModelTests(unittest.TestCase):
    def test_manual_review_saving_uses_submissions_in_each_period(self):
        a = Assumptions(years=1, rollout=(1,), online_applications=100, completion_asis=.4,
                        completion_uplift=.2, manual_share_asis=.5, manual_share_tobe=.25, manual_review_cost=.01)
        self.assertAlmostEqual(project(a, AUDIT)[0].ops_saving, (20 - 15) * .01)

    def test_auto_checks_include_additional_submissions_without_a_loan(self):
        a = Assumptions(years=1, rollout=(1,), online_applications=100, completion_uplift=.2,
                        approval_rate=.5, offer_acceptance=.4, sme_clients=0, auto_processing_cost=.001)
        without = project(a, replace(AUDIT, auto_extra=False))[0]
        self.assertAlmostEqual(project(a, AUDIT)[0].processing - without.processing, 16 * .001)

    def test_two_year_loan_earns_half_full_half_across_calendar_years(self):
        a = Assumptions(years=1, rollout=(1,), sme_clients=0, online_applications=100,
                        completion_uplift=.2, approval_rate=1, offer_acceptance=1, avg_term_years=2)
        rows = project(a, AUDIT)
        for year, fraction in zip(rows, (.5, 1, .5), strict=True):
            self.assertAlmostEqual(year.income, 20 * express_unit(a).income * fraction)
        self.assertEqual([(r.team, r.ops_saving, r.selling) for r in rows[1:]], [(0, 0, 0)] * 2)

    def test_published_reporting_scenarios(self):
        for name, expected in {"Пессимистичный": -79.7, "Базовый": 26.0, "Оптимистичный": 169.3}.items():
            with self.subTest(name=name):
                self.assertEqual(round(value(SCENARIOS[name], AUDIT), 1), expected)


class OfferModelTests(unittest.TestCase):
    def test_offer_effect_depends_on_incremental_applications(self):
        # verifies: J1-R18
        base = Assumptions(offer_clients=1000, rollout=(0.5, 1, 1), years=3,
                           approval_rate=0.5, offer_acceptance=0.8, avg_term_years=2)
        control = simulate(base)
        self.assertEqual([(r.offer_loans, r.offer_margin) for r in control], [(0, 0)] * 3)
        for lift in (0.1, -0.1):
            with self.subTest(lift=lift):
                results = simulate(replace(base, offer_application_lift=lift))
                sign = 1 if lift > 0 else -1
                self.assertEqual([r.offer_loans for r in results], [n * sign for n in (20, 40, 40)])
                for year, reference, outstanding in zip(results, control, (20, 60, 80), strict=True):
                    expected = outstanding * sign * express_unit(base).margin
                    self.assertAlmostEqual(year.offer_margin, expected)
                    self.assertAlmostEqual(year.net - reference.net, expected)
