"""Prop-firm risk engine: trailing-drawdown tracker and position sizing (mirrors PropGuardianEA.cs)."""
from __future__ import annotations

import math
from dataclasses import dataclass

from .config import Config, InstrumentSpec, FIRM_MAX_MINI, FIRM_MAX_MICRO, MICRO_PER_MINI


@dataclass
class DrawdownTracker:
    """High-water mark / threshold bookkeeping with configurable firm methodology.

    update() takes the closed balance plus best / worst / current unrealized P&L for the interval and
    returns True if the threshold was breached. For bar data the caller should pass the favourable
    extreme as `unr_best` and the adverse extreme as `unr_worst` - the tracker assumes the worst path
    (peak printed first, then trough), which is the conservative reading of an intraday trailing rule.
    """

    cfg: Config
    base: float  # starting balance of the attempt
    hwm: float = 0.0
    threshold: float = 0.0
    locked: bool = False
    failed: bool = False

    def __post_init__(self):
        self.hwm = self.base
        self.threshold = self.base - self.cfg.max_drawdown

    @property
    def lock_level(self) -> float:
        return self.base + self.cfg.trail_lock_offset

    def recompute(self) -> None:
        c = self.cfg
        if c.trail_mode == "Static":
            self.threshold = max(self.threshold, self.base - c.max_drawdown)
            return
        if self.locked:
            self.threshold = max(self.threshold, self.lock_level)
            return
        t = self.hwm - c.max_drawdown
        if c.lock_mode == "LockAtStartPlusOffset" and t >= self.lock_level:
            self.locked = True
            t = self.lock_level
        self.threshold = max(self.threshold, t)

    def update(self, closed: float, unr_best: float, unr_worst: float, extra_peak: float | None = None) -> bool:
        c = self.cfg
        if c.trail_mode == "IntradayRealTime":
            cand = closed + unr_best if c.hwm_includes_unrealized else closed
            if extra_peak is not None and c.hwm_includes_unrealized:
                cand = max(cand, extra_peak)
            self.hwm = max(self.hwm, cand)
        self.recompute()
        worst = closed + unr_worst if c.breach_on_open_equity else closed
        if worst <= self.threshold + 1e-9:
            self.failed = True
        return self.failed

    def end_of_day(self, closed: float, equity: float) -> None:
        if self.cfg.trail_mode == "EndOfDay":
            self.hwm = max(self.hwm, equity if self.cfg.hwm_includes_unrealized else closed)
            self.recompute()

    def cushion(self, closed: float, unr_now: float) -> float:
        basis = closed + unr_now if self.cfg.breach_on_open_equity else closed
        return basis - self.threshold


def max_contracts_allowed(cfg: Config, inst: InstrumentSpec, profit: float, cushion: float,
                          consecutive_losses: int, threshold_locked: bool) -> int:
    factor = MICRO_PER_MINI if inst.is_micro else 1.0
    firm_cap = min(cfg.max_micro_contracts, FIRM_MAX_MICRO) if inst.is_micro else min(cfg.max_mini_contracts, FIRM_MAX_MINI)
    cap = firm_cap
    if cfg.enable_scaling and cfg.scaling_tiers:
        tiers = sorted(cfg.scaling_tiers)
        cushion_pct = 100.0 * cushion / cfg.max_drawdown
        tier_mini = min(tiers[0][1], FIRM_MAX_MINI)
        for i, (p, mini) in enumerate(tiers):
            if profit < p:
                break
            if i > 0 and (cushion_pct < cfg.scale_up_min_cushion_pct or consecutive_losses > 0):
                break
            tier_mini = min(mini, FIRM_MAX_MINI)
        cap = min(cap, int(math.floor(tier_mini * factor)))
    if cfg.phase == "PerformanceAccount" and cfg.pa_half_contracts_until_locked and not threshold_locked:
        cap = min(cap, max(1, firm_cap // 2))
    return max(0, cap)


def compute_quantity(cfg: Config, inst: InstrumentSpec, stop_dist_points: float, cushion: float, daily_pnl: float,
                     consecutive_losses: int, profit: float, threshold_locked: bool) -> tuple[int, float]:
    """Return (contracts, total $ risk incl. slippage + commission). 0 contracts = skip the trade."""
    commission = cfg.commission_rt if cfg.commission_rt is not None else inst.commission_rt
    per_contract = (stop_dist_points + cfg.slippage_ticks * inst.tick_size) * inst.point_value + commission
    if per_contract <= 0:
        return 0, 0.0
    budget = cfg.risk_per_trade
    if cfg.risk_pct_of_cushion > 0:
        budget = min(budget, cushion * cfg.risk_pct_of_cushion / 100.0)
    if 100.0 * cushion / cfg.max_drawdown < cfg.reduce_risk_below_cushion_pct:
        budget *= cfg.reduced_risk_factor
    if consecutive_losses > 0:
        budget *= cfg.loss_streak_risk_factor ** consecutive_losses
    budget = min(budget, cushion - cfg.safety_buffer)
    if cfg.daily_loss_limit > 0:
        budget = min(budget, cfg.daily_loss_limit + daily_pnl)
    cap = max_contracts_allowed(cfg, inst, profit, cushion, consecutive_losses, threshold_locked)
    qty = int(math.floor(budget / per_contract)) if budget > 0 else 0
    qty = max(0, min(qty, cap))
    return qty, qty * per_contract
