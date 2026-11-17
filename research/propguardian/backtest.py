"""Bar-level prop-firm evaluation simulator mirroring PropGuardianEA's account logic.

Fill model (deliberately conservative):
  * Signals are evaluated on bar close; market entries fill at the NEXT bar's open +/- slippage.
  * Stops fill at the stop price -/+ slippage (or the open, if the bar gaps through it).
  * Targets are limit orders and need the price to trade THROUGH them (no fill-on-touch).
  * If a bar touches both stop and target, the stop is assumed to fill first.
  * Intrabar drawdown: the favourable extreme is assumed to print first (raising the trailing HWM),
    then the adverse extreme - the worst ordering for an intraday trailing drawdown.
  * Flatten / lock decisions taken at a bar close are executed at the next bar's open.
"""
from __future__ import annotations

from dataclasses import dataclass, field
from typing import Optional

import numpy as np

from .config import Config, InstrumentSpec
from .risk import DrawdownTracker, compute_quantity
from .signals import Market, Signals


@dataclass
class TradeRecord:
    entry_time: object
    exit_time: object
    direction: int
    qty: int
    entry: float
    exit: float
    stop0: float
    pnl: float
    risk_dollars: float
    setup: str
    exit_reason: str
    day: int

    @property
    def r_multiple(self) -> float:
        return self.pnl / self.risk_dollars if self.risk_dollars > 0 else 0.0


@dataclass
class AttemptResult:
    start_day: int
    end_day: Optional[int]
    outcome: str  # PASSED | FAILED | OPEN
    trading_days: int
    calendar_days: int
    final_profit: float
    min_cushion: float
    trades: int


@dataclass
class _Pos:
    d: int
    qty: int
    entry: float
    stop: float
    target: float
    init_risk_pts: float
    risk_dollars: float
    best: float
    setup: str
    entry_time: object
    stop0: float


@dataclass
class SimOutput:
    trades: list = field(default_factory=list)
    attempts: list = field(default_factory=list)
    equity_curve: list = field(default_factory=list)      # (ts, closed, equity, threshold)
    daily: dict = field(default_factory=dict)              # day -> pnl
    blocked: dict = field(default_factory=dict)            # reason -> count
    locks: dict = field(default_factory=dict)              # reason -> count


class Simulator:
    def __init__(self, m: Market, sig: Signals, cfg: Config, inst: InstrumentSpec):
        cfg.validate()
        self.m, self.sig, self.cfg, self.inst = m, sig, cfg, inst
        self.commission = cfg.commission_rt if cfg.commission_rt is not None else inst.commission_rt
        self.slip = cfg.slippage_ticks * inst.tick_size
        self.pv = inst.point_value

    # ------------------------------------------------------------------ helpers
    def _hhmm_news(self, hhmm: int) -> bool:
        cfg = self.cfg
        t = (hhmm // 100) * 60 + hhmm % 100
        for ev in cfg.news_times_daily:
            e = (ev // 100) * 60 + ev % 100
            if e - cfg.news_minutes_before <= t <= e + cfg.news_minutes_after:
                return True
        return False

    def _in_window(self, hhmm: int) -> bool:
        return any(a > 0 and a <= hhmm < b for (a, b) in (self.cfg.window1, self.cfg.window2))

    def _past_flatten(self, hhmm: int) -> bool:
        f = self.cfg.flatten_time
        return f > 0 and hhmm >= f and (f >= 1800 or hhmm < 1800)

    # ------------------------------------------------------------------ main
    def run(self, start: int = 0, stop_on_finish: bool = False, base_balance: Optional[float] = None) -> SimOutput:
        """Run from bar `start`. stop_on_finish=True ends at the first pass/fail (rolling-start studies);
        otherwise a new attempt starts on the next session after each pass/fail (like the NT backtest)."""
        m, sig, cfg, inst = self.m, self.sig, self.cfg, self.inst
        out = SimOutput()
        balance = base_balance if base_balance is not None else cfg.starting_balance
        dd = DrawdownTracker(cfg, balance)
        pos: Optional[_Pos] = None
        pend_entry = None           # (dir, qty, stop, risk$, setup)
        pend_exit: Optional[str] = None
        day = None
        day_start_eq = balance
        daily_trades = daily_wins = daily_losses = consec = 0
        day_locked = False
        trading_days = 0
        last_entry_bar = last_exit_bar = last_loss_bar = -10_000
        target_reached = False
        attempt_start_day = m.day[start]
        attempt_trades = 0
        min_cushion = cfg.max_drawdown
        pending_reset = False
        equity = balance

        def finish_attempt(outcome: str, i: int):
            nonlocal pending_reset
            out.attempts.append(AttemptResult(int(attempt_start_day), int(m.day[i]), outcome, trading_days,
                                              int(m.day[i] - attempt_start_day) + 1, balance - dd.base,
                                              min_cushion, attempt_trades))
            pending_reset = True

        def lock(reason: str):
            nonlocal day_locked
            if not day_locked:
                day_locked = True
                out.locks[reason] = out.locks.get(reason, 0) + 1

        def close_pos(i: int, px: float, reason: str):
            nonlocal pos, balance, daily_wins, daily_losses, consec, last_exit_bar, last_loss_bar, attempt_trades
            pnl = (px - pos.entry) * pos.d * pos.qty * self.pv - self.commission * pos.qty
            balance += pnl
            out.trades.append(TradeRecord(pos.entry_time, m.ts[i], pos.d, pos.qty, pos.entry, px, pos.stop0, pnl,
                                          pos.risk_dollars, pos.setup, reason, int(m.day[i])))
            attempt_trades += 1
            if pnl >= 0:
                daily_wins += 1
                consec = 0
            else:
                daily_losses += 1
                consec += 1
                last_loss_bar = i
                if cfg.max_consecutive_losses > 0 and consec >= cfg.max_consecutive_losses:
                    lock(f"{cfg.max_consecutive_losses} consecutive losses")
            last_exit_bar = i
            pos = None
            return pnl

        n = len(m)
        for i in range(start, n):
            o, h, l, c = m.o[i], m.h[i], m.l[i], m.c[i]

            # ---------------- session roll
            if m.day[i] != day:
                if day is not None:
                    dd.end_of_day(balance, equity)
                    out.daily[day] = out.daily.get(day, 0.0) + (equity - day_start_eq)
                    if pending_reset and pos is None:
                        if stop_on_finish:
                            return out
                        pending_reset = False
                        dd = DrawdownTracker(cfg, balance)
                        target_reached = False
                        trading_days = 0
                        attempt_start_day = m.day[i]
                        attempt_trades = 0
                        min_cushion = cfg.max_drawdown
                day = m.day[i]
                day_start_eq = equity
                daily_trades = daily_wins = daily_losses = consec = 0
                day_locked = False

            peak_extra = None
            # ---------------- queued market exit at the open
            if pend_exit and pos is not None:
                px = o - self.slip * pos.d
                close_pos(i, px, pend_exit)
            pend_exit = None

            # ---------------- queued entry at the open
            entered_now = False
            if pend_entry is not None:
                d, qty, stop, risk_d, setup = pend_entry
                stop = round(stop / inst.tick_size) * inst.tick_size   # same as RoundToTickSize in the EA
                pend_entry = None
                fill = o + self.slip * d
                if (d > 0 and fill <= stop) or (d < 0 and fill >= stop):
                    out.blocked["gapped through stop at entry"] = out.blocked.get("gapped through stop at entry", 0) + 1
                else:
                    risk_pts = abs(fill - stop)
                    target = fill + d * cfg.reward_risk * risk_pts
                    pos = _Pos(d, qty, fill, stop, target, risk_pts, risk_d, fill, setup, m.ts[i], stop)
                    daily_trades += 1
                    if daily_trades == 1:
                        trading_days += 1
                    last_entry_bar = i
                    entered_now = True

            # ---------------- intrabar stop / target
            if pos is not None:
                p = pos
                bal_before = balance
                if p.d > 0:
                    stop_hit, tgt_hit = l <= p.stop, h > p.target
                    if stop_hit:
                        px = min(o, p.stop) - self.slip
                        best_px = h
                        close_pos(i, px, "stop")
                    elif tgt_hit:
                        best_px = h
                        close_pos(i, p.target, "target")
                else:
                    stop_hit, tgt_hit = h >= p.stop, l < p.target
                    if stop_hit:
                        px = max(o, p.stop) + self.slip
                        best_px = l
                        close_pos(i, px, "stop")
                    elif tgt_hit:
                        best_px = l
                        close_pos(i, p.target, "target")
                if pos is None:  # closed this bar -> include its intrabar peak in the HWM (conservative)
                    peak_extra = bal_before + (best_px - p.entry) * p.d * p.qty * self.pv

            # ---------------- risk engine
            if pos is not None:
                fav, adv = (h, l) if pos.d > 0 else (l, h)
                unr_best = (fav - pos.entry) * pos.d * pos.qty * self.pv
                unr_worst = (adv - pos.entry) * pos.d * pos.qty * self.pv
                unr_now = (c - pos.entry) * pos.d * pos.qty * self.pv
            else:
                unr_best = unr_worst = unr_now = 0.0
            equity = balance + unr_now
            already_finished = pending_reset
            failed = dd.update(balance, unr_best, unr_worst, peak_extra) if not already_finished else False
            cushion = dd.cushion(balance, unr_now)
            worst_basis = balance + unr_worst if cfg.breach_on_open_equity else balance
            min_cushion = min(min_cushion, worst_basis - dd.threshold)
            out.equity_curve.append((m.ts[i], balance, equity, dd.threshold))

            if already_finished:
                if pos is not None:
                    pend_exit = "attempt finished"
                continue
            if failed:
                if pos is not None:
                    # breach happened intrabar; book the loss at the threshold-touching price
                    close_pos(i, c, "BREACH")
                finish_attempt("FAILED", i)
                continue

            daily_pnl = equity - day_start_eq
            worst_daily = balance + unr_worst - day_start_eq
            if pos is not None and worst_basis - dd.threshold <= cfg.emergency_flatten_buffer:
                pend_exit = "emergency buffer"
                lock("Emergency buffer reached")
            if cfg.daily_loss_limit > 0 and not day_locked and worst_daily <= -cfg.daily_loss_limit:
                if pos is not None:
                    pend_exit = "daily loss limit"
                lock("Daily loss limit")
            if cfg.daily_profit_cap > 0 and not day_locked and daily_pnl >= cfg.daily_profit_cap:
                if pos is not None:
                    pend_exit = "daily profit cap"
                lock("Daily profit cap")

            if cfg.phase == "Evaluation" and not target_reached:
                goal = dd.base + cfg.profit_target + cfg.target_buffer
                if balance >= goal and pos is None:
                    target_reached = True
                    finish_attempt("PASSED", i)
                    continue
                if cfg.close_trade_at_target and equity >= goal and pos is not None:
                    pend_exit = "target reached in open equity"

            # ---------------- manage open position (stop changes take effect next bar)
            hhmm = int(m.hhmm[i])
            if pos is not None and pend_exit is None:
                p = pos
                p.best = max(p.best, h) if p.d > 0 else min(p.best, l)
                move = (p.best - p.entry) * p.d
                ns = p.stop
                better = (lambda a, b: max(a, b)) if p.d > 0 else (lambda a, b: min(a, b))
                a = sig.atr[i]
                if cfg.use_breakeven and move >= cfg.breakeven_trigger_r * p.init_risk_pts:
                    ns = better(ns, p.entry + p.d * cfg.breakeven_offset_ticks * inst.tick_size)
                if cfg.use_trailing and move >= cfg.trail_start_r * p.init_risk_pts:
                    ns = better(ns, p.best - p.d * cfg.trail_atr_mult * a)
                if cfg.use_dd_aware_stop:
                    allowed = cushion - cfg.emergency_flatten_buffer
                    if allowed <= 0:
                        pend_exit = "dd-aware: no room"
                    else:
                        ns = better(ns, c - p.d * allowed / (p.qty * self.pv))
                ns = round(ns / inst.tick_size) * inst.tick_size
                min_gap = cfg.min_stop_distance_ticks * inst.tick_size
                if pend_exit is None and (ns - p.stop) * p.d > inst.tick_size * 0.5:
                    if (p.d > 0 and ns >= c - min_gap) or (p.d < 0 and ns <= c + min_gap):
                        pend_exit = "stop level reached intrabar"
                    else:
                        p.stop = ns
                if pend_exit is None and self._past_flatten(hhmm):
                    pend_exit = "session flatten"
                if pend_exit is None and cfg.flatten_before_news and self._hhmm_news(hhmm):
                    pend_exit = "news flatten"

            # ---------------- entry gate (mirror of CanOpenNewTrade)
            d = sig.direction[i]
            if d == 0:
                continue
            reason = None
            if target_reached and cfg.phase == "Evaluation":
                reason = "target reached"
            elif day_locked:
                reason = "day locked"
            elif cfg.max_consecutive_losses > 0 and consec >= cfg.max_consecutive_losses:
                reason = "max consecutive losses"
            elif daily_trades >= cfg.max_trades_per_day:
                reason = "max trades/day"
            elif pos is not None or pend_exit is not None:
                reason = "position open"
            elif i - last_entry_bar < cfg.min_bars_between_trades or i - last_exit_bar < cfg.min_bars_between_trades:
                reason = "min bars between trades"
            elif i - last_loss_bar < cfg.cooldown_bars_after_loss:
                reason = "cool-down after loss"
            elif not self._in_window(hhmm):
                reason = "outside session"
            elif self._hhmm_news(hhmm):
                reason = "news blackout"
            elif cushion - cfg.safety_buffer <= 0:
                reason = "cushion <= safety buffer"
            elif cfg.daily_loss_limit > 0 and cfg.daily_loss_limit + daily_pnl <= 0:
                reason = "daily loss budget used"
            if reason is None:
                stop = sig.stop[i]
                dist = (c - stop) * d
                if dist < cfg.min_stop_distance_ticks * inst.tick_size:
                    reason = "stop too close"
                else:
                    qty, risk_d = compute_quantity(cfg, inst, dist, cushion, daily_pnl, consec,
                                                   balance - dd.base, dd.locked)
                    if qty < 1:
                        reason = "size = 0 (risk budget too small for 1 contract)"
                    elif cushion - risk_d < cfg.safety_buffer:
                        reason = "trade risk would breach safety buffer"
                    else:
                        pend_entry = (d, qty, stop, risk_d, sig.setup[i])
            if reason:
                out.blocked[reason] = out.blocked.get(reason, 0) + 1

        # end of data
        if day is not None:
            out.daily[day] = out.daily.get(day, 0.0) + (equity - day_start_eq)
        if not pending_reset:
            out.attempts.append(AttemptResult(int(attempt_start_day), None, "OPEN", trading_days,
                                              int(m.day[n - 1] - attempt_start_day) + 1, balance - dd.base,
                                              min_cushion, attempt_trades))
        return out


def rolling_start_study(sim: Simulator, max_starts: Optional[int] = None) -> list:
    """Start an independent evaluation on each trading day (after indicator warm-up) and run it to pass/fail.
    Gives a distribution of outcomes instead of a single path-dependent result."""
    m, cfg = sim.m, sim.cfg
    starts = []
    for i in range(cfg.bars_required + 5, len(m)):
        if m.day[i] != m.day[i - 1]:
            starts.append(i)
    if max_starts:
        step = max(1, len(starts) // max_starts)
        starts = starts[::step]
    results = []
    for s in starts:
        res = sim.run(start=s, stop_on_finish=True)
        if res.attempts:
            results.append(res.attempts[0])
    return results
