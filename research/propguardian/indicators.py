"""Indicators computed the same way as NinjaTrader 8's built-ins (EMA, SMA, Wilder RSI/ATR/ADX)."""
from __future__ import annotations

import numpy as np


def ema(x: np.ndarray, period: int) -> np.ndarray:
    out = np.empty_like(x, dtype=float)
    k = 2.0 / (period + 1)
    out[0] = x[0]
    for i in range(1, len(x)):
        out[i] = x[i] * k + out[i - 1] * (1 - k)
    return out


def sma(x: np.ndarray, period: int) -> np.ndarray:
    c = np.cumsum(np.insert(x.astype(float), 0, 0.0))
    out = np.empty(len(x))
    for i in range(len(x)):
        n = min(i + 1, period)
        out[i] = (c[i + 1] - c[i + 1 - n]) / n
    return out


def wilder(x: np.ndarray, period: int) -> np.ndarray:
    out = np.empty(len(x))
    out[0] = x[0]
    for i in range(1, len(x)):
        n = min(i + 1, period)
        out[i] = (out[i - 1] * (n - 1) + x[i]) / n
    return out


def rsi(close: np.ndarray, period: int) -> np.ndarray:
    d = np.diff(close, prepend=close[0])
    up = wilder(np.maximum(d, 0), period)
    dn = wilder(np.maximum(-d, 0), period)
    with np.errstate(divide="ignore", invalid="ignore"):
        rs = np.where(dn == 0, np.inf, up / dn)
    out = np.where(dn == 0, np.where(up == 0, 50.0, 100.0), 100 - 100 / (1 + rs))
    out[0] = 50.0
    return out


def true_range(h, l, c):
    pc = np.roll(c, 1)
    pc[0] = c[0]
    return np.maximum(h - l, np.maximum(np.abs(h - pc), np.abs(l - pc)))


def atr(h, l, c, period: int) -> np.ndarray:
    return wilder(true_range(h, l, c), period)


def adx(h, l, c, period: int) -> np.ndarray:
    up = np.diff(h, prepend=h[0])
    dn = -np.diff(l, prepend=l[0])
    plus_dm = np.where((up > dn) & (up > 0), up, 0.0)
    minus_dm = np.where((dn > up) & (dn > 0), dn, 0.0)
    tr = wilder(true_range(h, l, c), period)
    with np.errstate(divide="ignore", invalid="ignore"):
        pdi = 100 * wilder(plus_dm, period) / tr
        mdi = 100 * wilder(minus_dm, period) / tr
        dx = 100 * np.abs(pdi - mdi) / (pdi + mdi)
    dx = np.nan_to_num(dx)
    return wilder(dx, period)
