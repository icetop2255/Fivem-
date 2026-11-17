"""Data loading (NinjaTrader exports / generic CSV) and a synthetic regime generator for mechanics testing."""
from __future__ import annotations

import numpy as np
import pandas as pd

ET = "America/New_York"


def load_csv(path: str, data_tz: str = ET, bar_minutes: int | None = None) -> pd.DataFrame:
    """Load OHLCV bars.

    Supported formats:
      * NinjaTrader 8 export (Tools > Historical Data > Export, no header):
            yyyyMMdd HHmmss;open;high;low;close;volume
      * Generic CSV with a header containing datetime|timestamp|date(+time), open, high, low, close, volume.

    Timestamps are interpreted in `data_tz` and converted to America/New_York. They are treated as bar
    CLOSE times (NinjaTrader's convention). Use `bar_minutes` to resample finer data (e.g. 1-min -> 5-min).
    """
    with open(path, "r", encoding="utf-8", errors="ignore") as f:
        first = f.readline()
    if ";" in first and first[:8].isdigit():
        df = pd.read_csv(path, sep=";", header=None, names=["dt", "open", "high", "low", "close", "volume"])
        idx = pd.to_datetime(df["dt"], format="%Y%m%d %H%M%S")
    else:
        df = pd.read_csv(path)
        df.columns = [c.strip().lower() for c in df.columns]
        if "datetime" in df.columns:
            idx = pd.to_datetime(df["datetime"])
        elif "timestamp" in df.columns:
            idx = pd.to_datetime(df["timestamp"])
        elif "date" in df.columns and "time" in df.columns:
            idx = pd.to_datetime(df["date"].astype(str) + " " + df["time"].astype(str))
        elif "date" in df.columns:
            idx = pd.to_datetime(df["date"])
        else:
            raise ValueError("CSV needs a datetime/timestamp/date column")
    df = df[["open", "high", "low", "close", "volume"]].astype(float)
    idx = pd.DatetimeIndex(idx)
    idx = idx.tz_localize(data_tz) if idx.tz is None else idx
    df.index = idx.tz_convert(ET)
    df = df[~df.index.duplicated()].sort_index()
    if bar_minutes:
        df = resample(df, bar_minutes)
    return df


def resample(df: pd.DataFrame, minutes: int) -> pd.DataFrame:
    rule = f"{minutes}min"
    agg = df.resample(rule, label="right", closed="right").agg(
        {"open": "first", "high": "max", "low": "min", "close": "last", "volume": "sum"})
    return agg.dropna()


def synthetic_bars(days: int = 250, seed: int = 7, start_price: float = 5000.0, tick: float = 0.25,
                   bar_minutes: int = 5, start: str = "2025-01-06") -> tuple[pd.DataFrame, pd.Series]:
    """Regime-switching synthetic futures bars (CME hours 18:00-17:00 ET, Mon-Fri).

    Each day draws a regime: trend_up, trend_down, range (mean-reverting chop) or volatile.
    THIS IS FOR TESTING THE MECHANICS ONLY - synthetic prices carry no information about real-market
    edge, and results on them must never be read as expected performance.
    Returns (bars, regime_by_trading_day).
    """
    rng = np.random.default_rng(seed)
    regimes = rng.choice(["trend_up", "trend_down", "range", "volatile"], size=days, p=[0.25, 0.25, 0.35, 0.15])
    rows, regime_of_day = [], {}
    price = start_price
    day0 = pd.Timestamp(start, tz=ET)
    d = 0
    cur = day0
    while d < days:
        if cur.weekday() >= 5:
            cur += pd.Timedelta(days=1)
            continue
        reg = regimes[d]
        regime_of_day[cur.date()] = reg
        sess_start = (cur - pd.Timedelta(days=1)).replace(hour=18, minute=0)
        n = int(23 * 60 / bar_minutes)
        base_vol = start_price * 0.00045 * np.sqrt(bar_minutes / 5)
        drift = {"trend_up": 1, "trend_down": -1}.get(reg, 0) * base_vol * 0.22
        volmult = 1.8 if reg == "volatile" else 1.0
        anchor = price
        for k in range(n):
            t = sess_start + pd.Timedelta(minutes=bar_minutes * (k + 1))
            hh = t.hour + t.minute / 60
            rth = 9.5 <= hh <= 16.0
            u = 1.0 + (1.6 if 9.5 <= hh <= 10.5 else 0.8 if 15.0 <= hh <= 16.0 else 0.5 if rth else -0.55)
            sigma = base_vol * u * volmult
            mr = -0.08 * (price - anchor) if reg == "range" else 0.0
            ret = drift * (1.0 if rth else 0.3) + mr + sigma * rng.standard_t(5) / np.sqrt(5 / 3)
            o = price
            c = max(tick, o + ret)
            wick = abs(rng.normal(0, sigma * 0.6))
            h = max(o, c) + wick * rng.random()
            lo = min(o, c) - wick * rng.random()
            r = lambda x: round(x / tick) * tick
            vol = max(1, int(rng.gamma(2.0, 400 * u * volmult * (3 if rth else 0.4))))
            rows.append((t, r(o), r(h), r(lo), r(c), vol))
            price = c
        d += 1
        cur += pd.Timedelta(days=1)
    df = pd.DataFrame(rows, columns=["dt", "open", "high", "low", "close", "volume"]).set_index("dt")
    df.index = pd.DatetimeIndex(df.index)
    return df, pd.Series(regime_of_day)
