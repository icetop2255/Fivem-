"""Signal engine - a line-by-line port of PropGuardianEA.FindSetup() and its helpers.

Signals depend only on market data (not on account state), so they are precomputed once per dataset and
re-used by every simulated evaluation attempt.
"""
from __future__ import annotations

from dataclasses import dataclass

import numpy as np
import pandas as pd

from .config import Config, InstrumentSpec
from . import indicators as ind


@dataclass
class Market:
    """Arrays for one instrument. Timestamps are bar CLOSE times in America/New_York (NinjaTrader convention)."""
    ts: pd.DatetimeIndex
    o: np.ndarray
    h: np.ndarray
    l: np.ndarray
    c: np.ndarray
    v: np.ndarray
    hhmm: np.ndarray
    day: np.ndarray  # trading-day ordinal (CME day starts 18:00 ET)

    @classmethod
    def from_frame(cls, df: pd.DataFrame) -> "Market":
        ts = df.index
        hhmm = (ts.hour * 100 + ts.minute).to_numpy()
        # CME Globex trading day: bars stamped after 18:00 ET belong to the next day.
        shifted = ts + pd.Timedelta(hours=6)
        day = np.array([d.toordinal() for d in shifted.date])
        return cls(ts, df["open"].to_numpy(float), df["high"].to_numpy(float), df["low"].to_numpy(float),
                   df["close"].to_numpy(float), df["volume"].to_numpy(float), hhmm, day)

    def __len__(self):
        return len(self.c)


@dataclass
class Signals:
    direction: np.ndarray  # +1 long, -1 short, 0 none (evaluated on bar close)
    stop: np.ndarray
    setup: np.ndarray      # "Breakout-Retest" / "Liquidity-Sweep" / ""
    atr: np.ndarray
    vwap: np.ndarray


def compute_signals(m: Market, cfg: Config, inst: InstrumentSpec) -> Signals:
    n = len(m)
    tick = inst.tick_size
    o, h, l, c, v = m.o, m.h, m.l, m.c, m.v
    ema_f = ind.ema(c, cfg.ema_fast)
    ema_s = ind.ema(c, cfg.ema_slow)
    rsi = ind.rsi(c, cfg.rsi_period)
    atr = ind.atr(h, l, c, cfg.atr_period)
    adx = ind.adx(h, l, c, cfg.adx_period)
    vol_sma = ind.sma(v, cfg.volume_period)
    vol_sma_long = ind.sma(v, cfg.volume_period * 5)

    direction = np.zeros(n, dtype=int)
    stops = np.full(n, np.nan)
    setups = np.empty(n, dtype=object)
    setups[:] = ""
    vwap_arr = np.full(n, np.nan)

    swing_hi: list[tuple[int, float]] = []
    swing_lo: list[tuple[int, float]] = []
    pv = vol = 0.0
    cur_hi, cur_lo = -np.inf, np.inf
    pd_hi = pd_lo = np.nan
    s = cfg.swing_strength

    def levels(resistance: bool, before_bar: int, cur: int) -> list[float]:
        src = swing_hi if resistance else swing_lo
        res = [p for (b, p) in src if b < before_bar and cur - b <= cfg.level_lookback_bars]
        pdl = pd_hi if resistance else pd_lo
        if not np.isnan(pdl):
            res.append(pdl)
        return res

    def structure_bias() -> int:
        if len(swing_hi) < 2 or len(swing_lo) < 2:
            return 0
        h1, h0 = swing_hi[-1][1], swing_hi[-2][1]
        l1, l0 = swing_lo[-1][1], swing_lo[-2][1]
        if h1 > h0 and l1 > l0:
            return 1
        if h1 < h0 and l1 < l0:
            return -1
        return 0

    def price_action(i: int, d: int) -> bool:
        rng = h[i] - l[i]
        if rng <= 0:
            return False
        body = abs(c[i] - o[i])
        if d > 0:
            strong = c[i] > o[i] and (c[i] - l[i]) / rng >= 0.6
            engulf = c[i] > o[i] and c[i - 1] < o[i - 1] and c[i] >= o[i - 1] and o[i] <= c[i - 1]
            pin = (min(o[i], c[i]) - l[i]) >= 2 * body and (c[i] - l[i]) / rng >= 0.5
        else:
            strong = c[i] < o[i] and (h[i] - c[i]) / rng >= 0.6
            engulf = c[i] < o[i] and c[i - 1] > o[i - 1] and c[i] <= o[i - 1] and o[i] >= c[i - 1]
            pin = (h[i] - max(o[i], c[i])) >= 2 * body and (h[i] - c[i]) / rng >= 0.5
        return strong or engulf or pin

    def ema_crosses(i: int) -> int:
        mx = min(cfg.chop_lookback, i - 1)
        cnt = 0
        for k in range(i, i - mx, -1):
            if (c[k] - ema_f[k]) * (c[k - 1] - ema_f[k - 1]) < 0:
                cnt += 1
        return cnt

    def breakout_retest(i: int, d: int):
        tol, buf = cfg.retest_tolerance_ticks * tick, cfg.break_buffer_ticks * tick
        max_k = min(cfg.breakout_lookback_bars, i - 2)
        for k in range(1, max_k + 1):
            b = i - k
            for lvl in levels(d > 0, b, i):
                broke = (c[b] > lvl + buf and c[b - 1] <= lvl) if d > 0 else (c[b] < lvl - buf and c[b - 1] >= lvl)
                if not broke or v[b] < cfg.breakout_volume_mult * vol_sma[b]:
                    continue
                held = True
                extreme = np.inf if d > 0 else -np.inf
                for j in range(b + 1, i + 1):
                    if d > 0 and c[j] < lvl - tol:
                        held = False
                        break
                    if d < 0 and c[j] > lvl + tol:
                        held = False
                        break
                    extreme = min(extreme, l[j]) if d > 0 else max(extreme, h[j])
                if not held:
                    continue
                retest = (l[i] <= lvl + tol and c[i] > lvl) if d > 0 else (h[i] >= lvl - tol and c[i] < lvl)
                if not retest:
                    continue
                return (min(extreme, lvl) - cfg.stop_buffer_ticks * tick) if d > 0 else (max(extreme, lvl) + cfg.stop_buffer_ticks * tick)
        return None

    def liquidity_sweep(i: int, d: int):
        pen = cfg.sweep_min_ticks * tick
        for lvl in levels(d < 0, i - s, i):
            swept = (l[i] < lvl - pen and c[i] > lvl) if d > 0 else (h[i] > lvl + pen and c[i] < lvl)
            if not swept:
                continue
            extreme = True
            for j in range(i - 1, max(i - 6, 0), -1):
                if (l[j] <= l[i]) if d > 0 else (h[j] >= h[i]):
                    extreme = False
                    break
            if not extreme:
                continue
            return (l[i] - cfg.stop_buffer_ticks * tick) if d > 0 else (h[i] + cfg.stop_buffer_ticks * tick)
        return None

    def nearest_opposing(entry: float, d: int, i: int):
        best = np.nan
        for lvl in levels(d > 0, i + 1, i):
            if d > 0 and lvl > entry + 2 * tick and (np.isnan(best) or lvl < best):
                best = lvl
            if d < 0 and lvl < entry - 2 * tick and (np.isnan(best) or lvl > best):
                best = lvl
        return best

    in_window = np.zeros(n, dtype=bool)
    for (a, b) in (cfg.window1, cfg.window2):
        if a > 0 and b > a:
            in_window |= (m.hhmm >= a) & (m.hhmm < b)

    for i in range(n):
        # --- session roll (before processing the first bar of the new session)
        if i > 0 and m.day[i] != m.day[i - 1]:
            if cur_hi > -np.inf:
                pd_hi, pd_lo = cur_hi, cur_lo
            cur_hi, cur_lo = -np.inf, np.inf
            pv = vol = 0.0
        # --- ProcessClosedBar
        typical = (h[i] + l[i] + c[i]) / 3.0
        pv += typical * v[i]
        vol += v[i]
        vwap = pv / vol if vol > 0 else c[i]
        vwap_arr[i] = vwap
        cur_hi, cur_lo = max(cur_hi, h[i]), min(cur_lo, l[i])
        if i >= 2 * s:
            p = i - s
            is_h = all(h[p] > h[p + k] and h[p] >= h[p - k] for k in range(1, s + 1))
            is_l = all(l[p] < l[p + k] and l[p] <= l[p - k] for k in range(1, s + 1))
            if is_h:
                swing_hi.append((p, h[p]))
                del swing_hi[:-40]
            if is_l:
                swing_lo.append((p, l[p]))
                del swing_lo[:-40]

        # --- FindSetup (only where an entry could actually be taken - saves time, same result)
        if i < cfg.bars_required + 5 or not in_window[i]:
            continue
        a = atr[i]
        if a <= 0 or adx[i] < cfg.min_adx or a < cfg.min_atr_ticks * tick:
            continue
        if ema_crosses(i) > cfg.max_ema_crosses:
            continue
        if vol_sma_long[i] > 0 and vol_sma[i] < cfg.min_relative_volume * vol_sma_long[i]:
            continue
        for d in (1, -1):
            L = d > 0
            trend = (c[i] > ema_s[i] and ema_f[i] > ema_s[i] and ema_f[i] > ema_f[i - 3]) if L else \
                    (c[i] < ema_s[i] and ema_f[i] < ema_s[i] and ema_f[i] < ema_f[i - 3])
            if not trend:
                continue
            if cfg.require_vwap_alignment and (c[i] <= vwap if L else c[i] >= vwap):
                continue
            if structure_bias() != d:
                continue
            r = rsi[i]
            if (r < cfg.rsi_long_min or r > cfg.rsi_long_max) if L else (r < cfg.rsi_short_min or r > cfg.rsi_short_max):
                continue
            if not price_action(i, d):
                continue
            stop = breakout_retest(i, d) if cfg.enable_breakout_retest else None
            name = "Breakout-Retest"
            if stop is None and cfg.enable_liquidity_sweep:
                stop = liquidity_sweep(i, d)
                name = "Liquidity-Sweep"
            if stop is None:
                continue
            entry = c[i]
            dist = entry - stop if L else stop - entry
            if dist < cfg.min_stop_atr * a:
                stop = entry - cfg.min_stop_atr * a if L else entry + cfg.min_stop_atr * a
                dist = cfg.min_stop_atr * a
            if dist > cfg.max_stop_atr * a:
                continue
            opp = nearest_opposing(entry, d, i)
            if not np.isnan(opp) and abs(opp - entry) < cfg.min_room_r * dist:
                continue
            direction[i], stops[i], setups[i] = d, stop, name
            break

    return Signals(direction, stops, setups, atr, vwap_arr)
