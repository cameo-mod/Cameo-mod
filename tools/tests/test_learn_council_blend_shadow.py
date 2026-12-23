"""Offline arithmetic cases for the council's shadow blend (design 02, section 8)."""
import sys
import unittest
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "ai"))

import learn_council_bc as bc  # noqa: E402


class CouncilBlendShadowTest(unittest.TestCase):
    def unseen(self):
        self.fail("predictor must not be evaluated")

    def test_zero_authority_and_zero_weights_skip_predictions(self):
        blend = bc.shadow_blend
        self.assertEqual(blend(1234, (0, 500, 500), 0, self.unseen, self.unseen), 1234)
        self.assertEqual(blend(1234, (1000, 0, 0), 1000, self.unseen, self.unseen), 1234)
        self.assertEqual(blend(1234, (0, 0, 1000), 1000, self.unseen, lambda: 1700), 1700)

    def test_rounded_mix_then_signed_authority_step(self):
        blend = bc.shadow_blend
        self.assertEqual(blend(1000, (200, 300, 500), 1000, lambda: 1250, lambda: 1500), 1325)
        self.assertEqual(blend(1000, (500, 500, 0), 500, lambda: 1001, self.unseen), 1001)
        self.assertEqual(blend(1000, (500, 500, 0), 500, lambda: 997, self.unseen), 999)

    def test_missing_abstaining_or_invalid_positive_expert_returns_exact_a(self):
        blend = bc.shadow_blend
        for c in (None, lambda: None, lambda: True, lambda: 49, lambda: 20001):
            with self.subTest(predict_c=c):
                self.assertEqual(blend(1234, (200, 300, 500), 1000, lambda: 1800, c), 1234)

    def test_invalid_authority_or_weights_do_not_call_prediction(self):
        blend = bc.shadow_blend
        for authority in (None, True, -1, 1001):
            self.assertEqual(blend(1234, (0, 500, 500), authority, self.unseen, self.unseen), 1234)
        for weights in (None, (0, 500), (0, 500, 499), (0, -1, 1001), (False, 500, 500)):
            self.assertEqual(blend(1234, weights, 1000, self.unseen, self.unseen), 1234)


if __name__ == "__main__":
    unittest.main()
