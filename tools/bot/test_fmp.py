import os
import sys
import unittest

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import fmp


class Fake:
    id = "P9"

    def __init__(self, iso):
        self.iso = iso

    def call(self, cmd, **a):
        return {"isolation": self.iso}


class AssertIsolated(unittest.TestCase):
    def test_ok(self):
        fmp.assert_isolated(Fake({"applied": True, "dataPath": "x", "alarms": 0}))

    def test_not_applied(self):
        with self.assertRaises(RuntimeError):
            fmp.assert_isolated(Fake({"applied": False, "dataPath": "x", "alarms": 0}))

    def test_missing(self):
        with self.assertRaises(RuntimeError):
            fmp.assert_isolated(Fake(None))

    def test_alarm(self):
        with self.assertRaises(RuntimeError):
            fmp.assert_isolated(Fake({"applied": True, "dataPath": "x", "alarms": 2}))


if __name__ == "__main__":
    unittest.main()
