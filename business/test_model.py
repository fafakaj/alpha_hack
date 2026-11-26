import unittest
from dataclasses import replace

from business.finance import AUDIT, project, value
from business.model import Assumptions, SCENARIOS, express_unit, simulate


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
