"""Unit + property tests for the prop-firm risk engine. Run: python -m unittest discover -s research/tests"""
import os
import sys
import unittest

sys.path.insert(0, os.path.join(os.path.dirname(__file__), ".."))

from propguardian import Config, INSTRUMENTS, DrawdownTracker, compute_quantity, max_contracts_allowed  # noqa: E402
from propguardian import Market, compute_signals, Simulator  # noqa: E402
from propguardian.data import synthetic_bars  # noqa: E402


class TrailingDrawdownTests(unittest.TestCase):
    def setUp(self):
        self.cfg = Config(starting_balance=25000, max_drawdown=1000, trail_lock_offset=100)

    def test_initial_threshold(self):
        t = DrawdownTracker(self.cfg, 25000)
        self.assertEqual(t.threshold, 24000)

    def test_unrealized_peak_raises_threshold(self):
        t = DrawdownTracker(self.cfg, 25000)
        # open trade peaks at +600 then comes back to +100: Apex-style HWM keeps the +600
        t.update(25000, unr_best=600, unr_worst=100)
        self.assertEqual(t.hwm, 25600)
        self.assertEqual(t.threshold, 24600)
        self.assertAlmostEqual(t.cushion(25000, 100), 500)

    def test_hwm_closed_only_mode(self):
        cfg = Config(hwm_includes_unrealized=False)
        t = DrawdownTracker(cfg, 25000)
        t.update(25000, unr_best=600, unr_worst=0)
        self.assertEqual(t.threshold, 24000)

    def test_threshold_never_moves_down(self):
        t = DrawdownTracker(self.cfg, 25000)
        t.update(25300, 0, 0)
        t.update(25000, 0, 0)
        self.assertEqual(t.threshold, 24300)

    def test_lock_at_start_plus_offset(self):
        t = DrawdownTracker(self.cfg, 25000)
        t.update(26500, 0, 0)  # HWM - DD = 25500 >= 25100 -> locks at 25100
        self.assertTrue(t.locked)
        self.assertEqual(t.threshold, 25100)
        t.update(28000, 0, 0)
        self.assertEqual(t.threshold, 25100)

    def test_never_lock(self):
        cfg = Config(lock_mode="NeverLock")
        t = DrawdownTracker(cfg, 25000)
        t.update(28000, 0, 0)
        self.assertEqual(t.threshold, 27000)

    def test_static(self):
        cfg = Config(trail_mode="Static")
        t = DrawdownTracker(cfg, 25000)
        t.update(28000, 500, 0)
        self.assertEqual(t.threshold, 24000)

    def test_end_of_day_mode(self):
        cfg = Config(trail_mode="EndOfDay")
        t = DrawdownTracker(cfg, 25000)
        t.update(25500, 300, 0)
        self.assertEqual(t.threshold, 24000)  # no intraday trailing
        t.end_of_day(25400, 25400)
        self.assertEqual(t.threshold, 24400)

    def test_breach_open_equity_vs_closed(self):
        t = DrawdownTracker(self.cfg, 25000)
        self.assertTrue(t.update(25000, 0, -1000))
        cfg = Config(breach_on_open_equity=False)
        t2 = DrawdownTracker(cfg, 25000)
        self.assertFalse(t2.update(25000, 0, -1000))


class SizingTests(unittest.TestCase):
    def test_hard_caps_never_exceeded(self):
        cfg = Config(risk_per_trade=1e9, risk_pct_of_cushion=0, safety_buffer=0, daily_loss_limit=0,
                     enable_scaling=False, max_micro_contracts=999, max_mini_contracts=999)
        cfg.validate()
        q_micro, _ = compute_quantity(cfg, INSTRUMENTS["MES"], 0.25, 1e9, 0, 0, 0, False)
        q_mini, _ = compute_quantity(cfg, INSTRUMENTS["ES"], 0.25, 1e9, 0, 0, 0, False)
        self.assertEqual(q_micro, 40)
        self.assertEqual(q_mini, 4)

    def test_risk_based_size(self):
        cfg = Config(risk_per_trade=120, risk_pct_of_cushion=0)
        # MES 5-pt stop + 1 tick slip = 5.25 * $5 + $1.24 = $27.49 / contract -> 4 contracts
        q, risk = compute_quantity(cfg, INSTRUMENTS["MES"], 5.0, 1000, 0, 0, 0, False)
        self.assertEqual(q, 4)
        self.assertLessEqual(risk, 120)

    def test_mini_too_expensive_gives_zero(self):
        cfg = Config(risk_per_trade=120)
        q, _ = compute_quantity(cfg, INSTRUMENTS["ES"], 5.0, 1000, 0, 0, 0, False)
        self.assertEqual(q, 0)

    def test_reduction_when_cushion_low_and_after_losses(self):
        cfg = Config(risk_per_trade=120, risk_pct_of_cushion=0, safety_buffer=0)
        full, _ = compute_quantity(cfg, INSTRUMENTS["MES"], 1.0, 1000, 0, 0, 0, False)
        low, _ = compute_quantity(cfg, INSTRUMENTS["MES"], 1.0, 500, 0, 0, 0, False)
        streak, _ = compute_quantity(cfg, INSTRUMENTS["MES"], 1.0, 1000, 0, 2, 0, False)
        self.assertLess(low, full)
        self.assertLess(streak, full)

    def test_scaling_tiers_and_pa_half(self):
        cfg = Config()
        mes = INSTRUMENTS["MES"]
        self.assertEqual(max_contracts_allowed(cfg, mes, 0, 1000, 0, False), 20)
        self.assertEqual(max_contracts_allowed(cfg, mes, 600, 1000, 0, False), 30)
        self.assertEqual(max_contracts_allowed(cfg, mes, 1200, 1000, 0, False), 40)
        # scale-up refused when cushion unhealthy or on a loss streak
        self.assertEqual(max_contracts_allowed(cfg, mes, 1200, 500, 0, False), 20)
        self.assertEqual(max_contracts_allowed(cfg, mes, 1200, 1000, 1, False), 20)
        pa = Config(phase="PerformanceAccount", enable_scaling=False)
        self.assertEqual(max_contracts_allowed(pa, mes, 0, 1000, 0, False), 20)
        self.assertEqual(max_contracts_allowed(pa, mes, 0, 1000, 0, True), 40)

    def test_safety_buffer_and_daily_budget_limit_risk(self):
        cfg = Config(risk_per_trade=500, risk_pct_of_cushion=0, safety_buffer=200, daily_loss_limit=300)
        q, risk = compute_quantity(cfg, INSTRUMENTS["MES"], 2.0, 1000, -250, 0, 0, False)
        self.assertLessEqual(risk, 50 + 1e-9)


class SimulatorPropertyTests(unittest.TestCase):
    """On several random synthetic paths: no account breach, caps respected, locks respected."""

    @classmethod
    def setUpClass(cls):
        cls.runs = []
        for seed, sym in ((1, "MES"), (2, "MNQ"), (3, "MES")):
            inst = INSTRUMENTS[sym]
            df, _ = synthetic_bars(days=45, seed=seed, start_price=5000 if sym == "MES" else 18000, tick=inst.tick_size)
            cfg = Config()
            m = Market.from_frame(df)
            sig = compute_signals(m, cfg, inst)
            cls.runs.append((cfg, inst, Simulator(m, sig, cfg, inst).run()))

    def test_no_breach(self):
        for cfg, inst, out in self.runs:
            self.assertFalse(any(a.outcome == "FAILED" for a in out.attempts))
            self.assertTrue(all(a.min_cushion > 0 for a in out.attempts))

    def test_contract_caps(self):
        for cfg, inst, out in self.runs:
            cap = 40 if inst.is_micro else 4
            self.assertTrue(all(1 <= t.qty <= cap for t in out.trades))

    def test_daily_trade_limit(self):
        for cfg, inst, out in self.runs:
            per_day = {}
            for t in out.trades:
                per_day[t.day] = per_day.get(t.day, 0) + 1
            self.assertTrue(all(v <= cfg.max_trades_per_day for v in per_day.values()))

    def test_trade_risk_within_budget(self):
        for cfg, inst, out in self.runs:
            self.assertTrue(all(t.risk_dollars <= cfg.risk_per_trade + 1e-6 for t in out.trades))


class StressTests(unittest.TestCase):
    def test_dd_aware_stop_caps_giveback(self):
        """Hand-built path: long trade runs far into profit then collapses. The account must not breach."""
        import numpy as np
        import pandas as pd
        from propguardian.signals import Signals
        cfg = Config(use_trailing=False, use_breakeven=False, reward_risk=50, window2=(0, 0), news_times_daily=())
        inst = INSTRUMENTS["MES"]
        idx = pd.date_range("2025-03-03 09:40", periods=60, freq="5min", tz="America/New_York")
        up = np.linspace(5000, 5060, 30)
        down = np.linspace(5060, 4900, 30)
        c = np.concatenate([up, down])
        df = pd.DataFrame({"open": c, "high": c + 0.5, "low": c - 0.5, "close": c, "volume": 1000}, index=idx)
        m = Market.from_frame(df)
        n = len(m)
        direction = np.zeros(n, dtype=int)
        direction[0] = 1
        stops = np.full(n, np.nan)
        stops[0] = 4995.0
        setup = np.array([""] * n, dtype=object)
        sig = Signals(direction, stops, setup, np.full(n, 2.0), c.copy())
        cfg.bars_required = 0
        cfg.min_bars_between_trades = 0
        out = Simulator(m, sig, cfg, inst).run()
        self.assertEqual(len(out.trades), 1)
        self.assertFalse(any(a.outcome == "FAILED" for a in out.attempts))
        self.assertGreater(out.attempts[-1].min_cushion, 0)

    def test_random_entries_never_breach_with_default_guards(self):
        """No-edge coin-flip entries: the account may lose money but the guards must prevent a breach."""
        import numpy as np
        from propguardian.signals import Signals
        inst = INSTRUMENTS["MES"]
        df, _ = synthetic_bars(days=60, seed=5, tick=0.25)
        m = Market.from_frame(df)
        n = len(m)
        rng = np.random.default_rng(0)
        d = rng.choice([-1, 0, 0, 0, 1], size=n)
        sig = Signals(d, m.c - d * 4.0, np.array(["rand"] * n, dtype=object), np.full(n, 3.0), m.c.copy())
        cfg = Config()
        cfg.bars_required = 0
        out = Simulator(m, sig, cfg, inst).run()
        self.assertGreater(len(out.trades), 20)
        self.assertFalse(any(a.outcome == "FAILED" for a in out.attempts))

    def test_gap_through_stop_fails_account_and_resets(self):
        """A gap far beyond the stop is the one thing stops cannot prevent: it must be detected as a
        breach, the attempt marked FAILED, and a fresh attempt started next session."""
        import numpy as np
        import pandas as pd
        from propguardian.signals import Signals
        inst = INSTRUMENTS["MES"]
        cfg = Config(window2=(0, 0), news_times_daily=())
        cfg.bars_required = 0
        cfg.min_bars_between_trades = 0
        day1 = pd.date_range("2025-03-03 09:40", periods=20, freq="5min", tz="America/New_York")
        day2 = pd.date_range("2025-03-04 09:40", periods=5, freq="5min", tz="America/New_York")
        idx = day1.append(day2)
        c = np.full(len(idx), 5000.0)
        c[3:20] = 4900.0          # 100-point gap down while long 20 MES ($10,000 > $1,000 DD)
        o = c.copy()
        df = pd.DataFrame({"open": o, "high": c + 0.25, "low": c - 0.25, "close": c, "volume": 1000}, index=idx)
        m = Market.from_frame(df)
        n = len(m)
        direction = np.zeros(n, dtype=int)
        direction[1] = 1
        stops = np.full(n, np.nan)
        stops[1] = 4999.0
        sig = Signals(direction, stops, np.array([""] * n, dtype=object), np.full(n, 2.0), c.copy())
        out = Simulator(m, sig, cfg, inst).run()
        self.assertEqual(out.attempts[0].outcome, "FAILED")
        self.assertEqual(len(out.attempts), 2)          # new attempt opened on day 2
        self.assertEqual(out.attempts[1].outcome, "OPEN")


if __name__ == "__main__":
    unittest.main()
