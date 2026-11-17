"""Configuration mirroring the NinjaTrader PropGuardianEA inputs (same names, same defaults)."""
from __future__ import annotations

from dataclasses import dataclass, field, asdict

FIRM_MAX_MINI = 4
FIRM_MAX_MICRO = 40
MICRO_PER_MINI = 10.0


@dataclass(frozen=True)
class InstrumentSpec:
    symbol: str
    tick_size: float
    point_value: float
    is_micro: bool
    commission_rt: float  # per contract, round turn, all-in estimate (adjust to your firm's fee schedule)

    @property
    def tick_value(self) -> float:
        return self.tick_size * self.point_value


INSTRUMENTS = {
    "MES": InstrumentSpec("MES", 0.25, 5.0, True, 1.24),
    "ES": InstrumentSpec("ES", 0.25, 50.0, False, 4.50),
    "MNQ": InstrumentSpec("MNQ", 0.25, 2.0, True, 1.24),
    "NQ": InstrumentSpec("NQ", 0.25, 20.0, False, 4.50),
    "MGC": InstrumentSpec("MGC", 0.10, 10.0, True, 1.74),
    "GC": InstrumentSpec("GC", 0.10, 100.0, False, 4.90),
    "MCL": InstrumentSpec("MCL", 0.01, 100.0, True, 1.74),
    "CL": InstrumentSpec("CL", 0.01, 1000.0, False, 4.90),
}


@dataclass
class Config:
    # --- 01 Account rules
    starting_balance: float = 25000.0
    profit_target: float = 1500.0
    max_drawdown: float = 1000.0
    max_mini_contracts: int = 4
    max_micro_contracts: int = 40
    min_trading_days: int = 1
    phase: str = "Evaluation"  # or "PerformanceAccount"

    # --- 02 Drawdown methodology
    trail_mode: str = "IntradayRealTime"  # IntradayRealTime | EndOfDay | Static
    hwm_includes_unrealized: bool = True
    breach_on_open_equity: bool = True
    lock_mode: str = "LockAtStartPlusOffset"  # or NeverLock
    trail_lock_offset: float = 100.0

    # --- 03 Risk management
    risk_per_trade: float = 120.0
    risk_pct_of_cushion: float = 15.0
    safety_buffer: float = 200.0
    emergency_flatten_buffer: float = 75.0
    daily_loss_limit: float = 300.0
    daily_profit_cap: float = 0.0
    max_consecutive_losses: int = 3
    max_trades_per_day: int = 4
    min_bars_between_trades: int = 3
    cooldown_bars_after_loss: int = 6
    commission_rt: float | None = None  # None -> instrument default
    slippage_ticks: int = 1  # applied to market/stop fills in the simulator AND to sizing
    target_buffer: float = 25.0
    close_trade_at_target: bool = True

    # --- 04 Trade management
    reward_risk: float = 2.0
    stop_buffer_ticks: int = 2
    min_stop_atr: float = 0.5
    max_stop_atr: float = 2.5
    use_breakeven: bool = True
    breakeven_trigger_r: float = 1.0
    breakeven_offset_ticks: int = 2
    use_trailing: bool = True
    trail_start_r: float = 1.5
    trail_atr_mult: float = 1.5
    use_dd_aware_stop: bool = True
    min_stop_distance_ticks: int = 2

    # --- 05 Strategy
    ema_fast: int = 50
    ema_slow: int = 200
    rsi_period: int = 14
    rsi_long_min: float = 50
    rsi_long_max: float = 70
    rsi_short_min: float = 30
    rsi_short_max: float = 50
    atr_period: int = 14
    adx_period: int = 14
    min_adx: float = 18
    chop_lookback: int = 30
    max_ema_crosses: int = 3
    min_atr_ticks: int = 4
    volume_period: int = 20
    min_relative_volume: float = 0.7
    breakout_volume_mult: float = 1.2
    swing_strength: int = 3
    level_lookback_bars: int = 120
    breakout_lookback_bars: int = 10
    retest_tolerance_ticks: int = 4
    break_buffer_ticks: int = 1
    sweep_min_ticks: int = 2
    min_room_r: float = 1.0
    enable_breakout_retest: bool = True
    enable_liquidity_sweep: bool = True
    require_vwap_alignment: bool = True
    bars_required: int = 210

    # --- 06 Sessions & news (HHMM, America/New_York)
    window1: tuple = (935, 1130)
    window2: tuple = (1330, 1545)
    flatten_time: int = 1555
    news_times_daily: tuple = (830, 1000)
    news_minutes_before: int = 10
    news_minutes_after: int = 15
    flatten_before_news: bool = True

    # --- 07 Scaling
    enable_scaling: bool = True
    scaling_tiers: tuple = ((0, 2), (500, 3), (1000, 4))  # (profit, mini-equivalent cap)
    scale_up_min_cushion_pct: float = 80
    reduce_risk_below_cushion_pct: float = 60
    reduced_risk_factor: float = 0.5
    loss_streak_risk_factor: float = 0.75
    pa_half_contracts_until_locked: bool = True

    def to_dict(self) -> dict:
        return asdict(self)

    def validate(self) -> None:
        self.max_mini_contracts = min(self.max_mini_contracts, FIRM_MAX_MINI)
        self.max_micro_contracts = min(self.max_micro_contracts, FIRM_MAX_MICRO)
        if self.emergency_flatten_buffer >= self.safety_buffer:
            self.emergency_flatten_buffer = max(0.0, self.safety_buffer * 0.5)


# Recommended per-market session windows (America/New_York). GC/CL trade best in their own pits' hours.
SESSION_PRESETS = {
    "MES": dict(window1=(935, 1130), window2=(1330, 1545), flatten_time=1555, news_times_daily=(830, 1000)),
    "ES": dict(window1=(935, 1130), window2=(1330, 1545), flatten_time=1555, news_times_daily=(830, 1000)),
    "MNQ": dict(window1=(935, 1130), window2=(1330, 1545), flatten_time=1555, news_times_daily=(830, 1000)),
    "NQ": dict(window1=(935, 1130), window2=(1330, 1545), flatten_time=1555, news_times_daily=(830, 1000)),
    "MGC": dict(window1=(835, 1130), window2=(0, 0), flatten_time=1325, news_times_daily=(830, 1000)),
    "GC": dict(window1=(835, 1130), window2=(0, 0), flatten_time=1325, news_times_daily=(830, 1000)),
    "MCL": dict(window1=(905, 1130), window2=(1145, 1415), flatten_time=1425, news_times_daily=(830, 1000, 1030)),
    "CL": dict(window1=(905, 1130), window2=(1145, 1415), flatten_time=1425, news_times_daily=(830, 1000, 1030)),
}
