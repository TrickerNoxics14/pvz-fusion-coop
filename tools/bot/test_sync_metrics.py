import os
import sys
import unittest

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
import sync_metrics as sm  # noqa: E402


def ent(i, kind="Plant", x=0.0, y=0.0, rot=0.0, nt=0.0, h=11, flip=False, sx=1.0, sy=1.0, speed=1.0):
    return [i, kind, 0, x, y, rot, sx, sy, flip, h, nt, speed]


def frame(t, ents=(), cards=None, scroll=None, role="host", delay=0.0, period=100.0, synced=True):
    belt = None
    if cards is not None:
        belt = {"cards": cards, "scroll": scroll, "period": period if scroll is not None else None, "speed": -10}
    return {"role": role, "hostMs": t, "displayMs": t - delay, "ents": [list(e) for e in ents], "belt": belt, "clockSynced": synced}


class MetricsTests(unittest.TestCase):
    def test_percentile_is_nearest_rank(self):
        self.assertEqual(sm.percentile([1, 2, 3, 4], 50), 2)
        self.assertEqual(sm.percentile([1, 2, 3, 4], 95), 4)
        self.assertIsNone(sm.percentile([], 50))

    def test_position_error_against_host_interpolated_to_the_display_time(self):
        host = [frame(t, [ent(1, x=t / 100.0)]) for t in range(0, 1001, 50)]            # 1 unit per 100 ms
        guest = [frame(t + 100, [ent(1, x=t / 100.0 + 0.5)], role="guest", delay=100) for t in (200, 233, 417)]
        m = sm.analyze(host, guest)
        pos = m["kinds"]["Plant"]["pos"]
        self.assertAlmostEqual(pos["median"], 0.5, places=3)
        self.assertEqual(pos["n"], 3)

    def test_animation_phase_is_circular_and_state_mismatch_is_counted(self):
        host = [frame(t, [ent(1, nt=t / 1000.0)]) for t in range(0, 2001, 100)]
        g_ok = frame(1100, [ent(1, nt=1.0 + 0.02)], role="guest", delay=100)    # host at 1000 ms has nt 1.0 -> phase 0.0; guest 0.02
        g_wrap = frame(1100, [ent(1, nt=0.99)], role="guest", delay=100)       # 0.01 before the cycle ends is 0.01 from 1.0
        g_state = frame(1100, [ent(1, nt=1.0, h=22)], role="guest", delay=100)
        m = sm.analyze(host, [g_ok, g_wrap, g_state])
        k = m["kinds"]["Plant"]
        self.assertEqual(k["phase"]["n"], 2)
        self.assertAlmostEqual(k["phase"]["median"], 0.01, places=3)
        self.assertAlmostEqual(k["phase"]["max"], 0.02, places=3)
        self.assertAlmostEqual(k["stateSameRate"], 2 / 3, places=3)

    def test_a_gap_between_recording_windows_is_not_interpolated(self):
        host = [frame(t, [ent(1, x=t / 100.0)]) for t in list(range(0, 501, 50)) + list(range(5000, 5501, 50))]
        guest = [frame(2500, [ent(1, x=99.0)], role="guest")]
        m = sm.analyze(host, guest)
        self.assertEqual(m["kinds"]["Plant"]["unmatched"], 1)
        self.assertEqual(m["kinds"]["Plant"]["pos"]["n"], 0)

    def test_rotation_wraps_at_360_and_flip_counts(self):
        host = [frame(t, [ent(1, rot=359.0)]) for t in range(0, 501, 50)]
        guest = [frame(300, [ent(1, rot=1.0, flip=True)], role="guest")]
        k = sm.analyze(host, guest)["kinds"]["Zombie" if False else "Plant"]
        self.assertAlmostEqual(k["rot"]["median"], 2.0, places=3)
        self.assertEqual(k["flipMismatchRate"], 1.0)

    def test_belt_moving_and_rest_errors_are_told_apart(self):
        # card 1 slides from 200 at -20 units/s for a second, then rests at 180; card 2 rests at 50
        def hx(t):
            return max(180.0, 200.0 - 20.0 * t / 1000.0 * 1.0)
        host = [frame(t, cards=[[1, hx(t), 0, False], [2, 50.0, 1, False]]) for t in range(0, 3001, 50)]
        guest = [frame(t, cards=[[1, hx(t) + 3.0, 0, False], [2, 50.0, 1, False]], role="guest") for t in (500, 700, 2500, 2700)]
        b = sm.analyze(host, guest)["belt"]
        self.assertAlmostEqual(b["movingDx"]["median"], 3.0, places=2)   # card 1 while it slides (and 0 for card 2 at rest)
        self.assertEqual(b["movingDx"]["n"], 2)
        self.assertEqual(b["restDx"]["n"], 6)
        self.assertAlmostEqual(b["restDx"]["max"], 3.0, places=2)
        self.assertEqual(b["orderMismatchFrames"], 0)

    def test_belt_order_mismatch_and_one_sided_cards(self):
        host = [frame(t, cards=[[1, 10.0, 0, False], [2, 50.0, 1, False]]) for t in range(0, 3001, 100)]
        guest = [frame(t, cards=[[2, 50.0, 0, False], [1, 10.0, 1, False], [9, 5.0, 2, False]], role="guest") for t in range(500, 2000, 100)]
        b = sm.analyze(host, guest)["belt"]
        self.assertEqual(b["orderMismatchFrames"], b["orderFrames"])
        self.assertGreater(b["orderFrames"], 0)
        self.assertEqual(b["onlyGuest"], [9])
        bad = sm.belt_problems(sm.analyze(host, guest))
        self.assertTrue(any("order" in p for p in bad) and any("one side" in p for p in bad))

    def test_belt_scroll_is_compared_modulo_its_period(self):
        host = [frame(t, cards=[], scroll=((-10.0 * t / 1000.0) % 100.0) - 50.0) for t in range(0, 6001, 100)]
        guest = [frame(5000, cards=[], scroll=(-10.0 * 5.0 % 100.0) - 50.0 + 1.0, role="guest")]
        b = sm.analyze(host, guest)["belt"]
        self.assertAlmostEqual(b["scrollErr"]["median"], 1.0, places=2)

    def test_clean_belt_passes_the_assertion(self):
        host = [frame(t, cards=[[1, 100.0 - t / 100.0, 0, False], [2, 200.0, 1, False]]) for t in range(0, 2001, 50)]
        guest = [frame(t, cards=[[1, 100.0 - t / 100.0, 0, False], [2, 200.0, 1, False]], role="guest") for t in range(300, 1500, 40)]
        self.assertEqual(sm.belt_problems(sm.analyze(host, guest)), [])
        self.assertIn("belt card", sm.format_report(sm.analyze(host, guest)))

    def test_nothing_joined_fails_the_assertion(self):
        # the guest's clock is on another time base: no guest row falls inside the host's recording
        host = [frame(t, cards=[[1, 100.0, 0, False]]) for t in range(0, 2001, 50)]
        guest = [frame(t + 10_000_000, cards=[[1, 100.0, 0, False]], role="guest") for t in range(300, 1500, 40)]
        bad = sm.belt_problems(sm.analyze(host, guest))
        self.assertTrue(any("no joined" in p for p in bad), bad)
        self.assertEqual(sm.belt_problems({"belt": {"movingDx": sm.summary([]), "restDx": sm.summary([]), "orderFrames": 0,
                                                    "orderMismatchFrames": 0, "onlyGuest": [], "onlyHost": []}, "guestUnsynced": 0}) != [], True)

    def test_a_guest_clock_that_never_synced_fails_the_assertion(self):
        host = [frame(t, cards=[[1, 100.0 - t / 100.0, 0, False], [2, 200.0, 1, False]]) for t in range(0, 2001, 50)]
        guest = [frame(t, cards=[[1, 100.0 - t / 100.0, 0, False], [2, 200.0, 1, False]], role="guest", synced=(t > 600)) for t in range(300, 1500, 40)]
        m = sm.analyze(host, guest)
        self.assertGreater(m["guestUnsynced"], 0)
        self.assertTrue(any("clock" in p for p in sm.belt_problems(m)))
        old = [dict(g) for g in guest]
        for g in old:
            g.pop("clockSynced")   # a build without the flag cannot be trusted either
        self.assertEqual(sm.analyze(host, old)["guestUnsynced"], len(old))

    def test_report_prints_how_many_samples_joined(self):
        host = [frame(t, [ent(1)], cards=[[1, 100.0, 0, False]], scroll=10.0) for t in range(0, 2001, 50)]
        guest = [frame(t, [ent(1)], cards=[[1, 100.0, 0, False]], scroll=10.0, role="guest") for t in range(300, 1500, 100)]
        m = sm.analyze(host, guest)
        self.assertEqual(m["belt"]["joinedCards"], 12)
        self.assertEqual(m["belt"]["orderFrames"], 12)
        text = sm.format_report(m)
        self.assertIn("joined", text)
        self.assertIn("12 belt card", text)

    def test_a_card_only_the_guest_shows_at_the_edge_of_the_recording_is_not_one_sided(self):
        host = [frame(t, cards=[[1, 10.0, 0, False]]) for t in range(0, 3001, 100)]
        edge = [frame(t, cards=[[1, 10.0, 0, False], [9, 5.0, 1, False]], role="guest") for t in range(100, 300, 50)]
        middle = [frame(t, cards=[[1, 10.0, 0, False], [8, 5.0, 1, False]], role="guest") for t in range(1500, 1700, 50)]
        b = sm.analyze(host, edge + middle)["belt"]
        self.assertEqual(b["onlyGuest"], [8])


def lawn(plant_err=0.01, zombie_err=0.01, mower_err=0.01, bullet_err=0.02, mower=True, zombie=True):
    """A host lawn and a guest that shows it 100 ms late with the given phase (cycles) and bullet position errors."""
    def ents(t, off, bpos):
        rows = [ent(1, "Plant", nt=(t / 1000.0 + off[0]) % 1000, h=11), ent(4, "Bullet", x=t / 100.0 + bpos, h=0)]
        if zombie:
            rows.append(ent(2, "Zombie", nt=(t / 1000.0 + off[1]) % 1000, h=12))
        if mower:
            rows.append(ent(3, "Mower", nt=(t / 1000.0 + off[2]) % 1000, h=13))
        return rows
    host = [frame(t, ents(t, (0, 0, 0), 0.0)) for t in range(0, 4001, 50)]
    guest = [frame(t + 100, ents(t, (plant_err, zombie_err, mower_err), bullet_err), role="guest", delay=100) for t in range(300, 3000, 40)]
    return sm.analyze(host, guest)


class AnimAssertTests(unittest.TestCase):
    def test_a_lawn_in_step_passes(self):
        self.assertEqual(sm.anim_problems(lawn()), [])

    def test_a_phase_p95_over_0_04_fails_for_plants_zombies_and_mowers(self):
        for name, kw in (("Plant", dict(plant_err=0.08)), ("Zombie", dict(zombie_err=0.08)), ("Mower", dict(mower_err=0.3))):
            bad = sm.anim_problems(lawn(**kw))
            self.assertTrue(any(name in p and "phase" in p for p in bad), (name, bad))

    def test_the_limit_is_p95_so_one_bad_frame_does_not_fail(self):
        m = lawn()
        m["kinds"]["Plant"]["phase"]["p95"] = 0.04
        self.assertEqual(sm.anim_problems(m), [])
        m["kinds"]["Plant"]["phase"]["p95"] = 0.0401
        self.assertEqual(len(sm.anim_problems(m)), 1)

    def test_a_bullet_position_p95_over_0_1_fails(self):
        bad = sm.anim_problems(lawn(bullet_err=0.6))
        self.assertTrue(any("Bullet" in p and "position" in p for p in bad), bad)
        self.assertEqual(sm.anim_problems(lawn(bullet_err=0.09)), [])

    def test_limits_can_be_set(self):
        self.assertTrue(sm.anim_problems(lawn(plant_err=0.03), max_phase_p95=0.02))
        self.assertEqual(sm.anim_problems(lawn(bullet_err=0.3), max_bullet_pos_p95=0.5), [])

    def test_a_kind_that_was_never_compared_fails_but_a_missing_mower_does_not(self):
        bad = sm.anim_problems(lawn(zombie=False))
        self.assertTrue(any("Zombie" in p and "nothing was compared" in p for p in bad), bad)
        self.assertEqual(sm.anim_problems(lawn(mower=False)), [])

    def test_an_empty_comparison_fails(self):
        bad = sm.anim_problems(sm.analyze([frame(0)], [frame(100, role="guest", delay=100)]))
        self.assertTrue(any("Plant" in p for p in bad) and any("Bullet" in p for p in bad), bad)

    def test_a_guest_clock_that_never_synced_fails(self):
        m = lawn()
        m["guestUnsynced"] = 3
        self.assertTrue(any("clock" in p for p in sm.anim_problems(m)))


if __name__ == "__main__":
    unittest.main()
