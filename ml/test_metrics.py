import unittest

from train import ks


class ScorecardMetricsTests(unittest.TestCase):
    def test_equal_predictions_have_identical_empirical_distributions(self):
        self.assertEqual(ks([0, 1], [.5, .5]), 0)
        self.assertEqual(ks([0, 1], [0, 1]), 1)
