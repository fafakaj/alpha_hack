import unittest
from dataclasses import replace

from business.model import Assumptions, express_unit, simulate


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
