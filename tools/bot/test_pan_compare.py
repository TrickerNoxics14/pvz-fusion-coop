import os
import sys
import unittest

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
import pan_compare as pc  # noqa: E402


def ramp(t0, t1, x0, x1, start=0, stop=None, step=16):
    """A camera that stands at x0, moves to x1 between t0 and t1 (linear), then stands: (ms, x) samples."""
    stop = stop if stop is not None else t1 + 500
    out = []
    t = start
    while t <= stop:
        f = 0.0 if t <= t0 else 1.0 if t >= t1 else (t - t0) / (t1 - t0)
        out.append([t, x0 + (x1 - x0) * f])
        t += step
    return out


class PanCompareTests(unittest.TestCase):
    def test_x_at_interpolates_and_clamps(self):
        tr = [[0, 0.0], [100, 10.0]]
        self.assertAlmostEqual(pc.x_at(tr, 50), 5.0)
        self.assertAlmostEqual(pc.x_at(tr, -5), 0.0)
        self.assertAlmostEqual(pc.x_at(tr, 500), 10.0)

    def test_two_pans_at_the_same_moment_agree(self):
        a = ramp(1000, 2000, 0.5, 5.0)
        b = ramp(1030, 2030, 0.5, 5.0)
        r = pc.compare(a, b, 1000, 1030, 2000, 2030)
        self.assertLess(r["max_diff"], 0.2)
        self.assertGreater(r["samples"], 10)
        self.assertAlmostEqual(r["travel_a"], 4.5, places=1)

    def test_a_pan_that_starts_a_second_later_disagrees(self):
        a = ramp(1000, 2000, 0.5, 5.0)
        b = ramp(2000, 3000, 0.5, 5.0, stop=3500)
        r = pc.compare(a, b, 1000, 2000, 2000, 3000)
        self.assertEqual(r["samples"], 0)   # no common moving time: the caller fails on the starts anyway

    def test_overlapping_but_shifted_pans_show_a_big_difference(self):
        a = ramp(1000, 2000, 0.5, 5.0)
        b = ramp(1400, 2400, 0.5, 5.0)
        r = pc.compare(a, b, 1000, 1400, 2000, 2400)
        self.assertGreater(r["max_diff"], 1.0)

    def test_tolerance_is_a_share_of_the_travel_with_a_floor(self):
        self.assertAlmostEqual(pc.tolerance(10.0), 0.4)
        self.assertAlmostEqual(pc.tolerance(1.0), 0.15)

    def test_missing_marks_are_named(self):
        m = {"pan_hold": 1, "pan_release": 2}
        self.assertEqual(pc.missing(m), ["pan_move_hold", "pan_move_release", "pan_move", "pan_end"])
        self.assertEqual(pc.missing({"pan_hold": 1, "pan_release": 2, "pan_move_hold": 3, "pan_move_release": 4, "pan_move": 5, "pan_end": 6}), [])


if __name__ == "__main__":
    unittest.main()
