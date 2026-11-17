"""Performance metrics and a Markdown report for a simulation run."""
from __future__ import annotations

import datetime as _dt
from collections import Counter

import numpy as np
import pandas as pd

from .backtest import SimOutput


def trade_metrics(trades: list) -> dict:
    if not trades:
        return {"total_trades": 0}
    pnl = np.array([t.pnl for t in trades])
    wins, losses = pnl[pnl > 0], pnl[pnl <= 0]
    # longest losing streak
    streak = best = 0
    for p in pnl:
        streak = streak + 1 if p <= 0 else 0
        best = max(best, streak)
    eq = np.cumsum(pnl)
    peak = np.maximum.accumulate(np.concatenate([[0.0], eq]))[1:]
    return {
        "total_trades": int(len(pnl)),
        "win_rate": float(len(wins) / len(pnl)),
        "profit_factor": float(wins.sum() / -losses.sum()) if losses.sum() < 0 else float("inf"),
        "net_profit": float(pnl.sum()),
        "avg_win": float(wins.mean()) if len(wins) else 0.0,
        "avg_loss": float(losses.mean()) if len(losses) else 0.0,
        "avg_rr_realized": float(wins.mean() / -losses.mean()) if len(wins) and len(losses) and losses.mean() < 0 else float("nan"),
        "avg_r_multiple": float(np.mean([t.r_multiple for t in trades])),
        "expectancy_per_trade": float(pnl.mean()),
        "max_consecutive_losses": int(best),
        "max_closed_drawdown": float((peak - eq).max()),
        "long_trades": int(sum(1 for t in trades if t.direction > 0)),
        "short_trades": int(sum(1 for t in trades if t.direction < 0)),
        "by_setup": dict(Counter(t.setup for t in trades)),
        "by_exit": dict(Counter(t.exit_reason for t in trades)),
    }


def max_intraday_trailing_dd(out: SimOutput) -> float:
    """Largest drop of bar-close equity below its running peak (open equity basis)."""
    if not out.equity_curve:
        return 0.0
    eq = np.array([e[2] for e in out.equity_curve])
    return float((np.maximum.accumulate(eq) - eq).max())


def daily_metrics(out: SimOutput) -> dict:
    if not out.daily:
        return {}
    d = np.array(list(out.daily.values()))
    traded_days = {t.day for t in out.trades}
    dd = np.array([v for k, v in out.daily.items() if k in traded_days]) if traded_days else np.array([0.0])
    return {
        "calendar_sessions": int(len(d)),
        "sessions_traded": int(len(traded_days)),
        "positive_days_pct": float((dd > 0).mean()) if len(dd) else 0.0,
        "avg_day_pnl_traded": float(dd.mean()) if len(dd) else 0.0,
        "best_day": float(d.max()),
        "worst_day": float(d.min()),
        "best_day_share_of_net": float(d.max() / d.sum()) if d.sum() > 0 else float("nan"),
    }


def attempt_metrics(attempts: list) -> dict:
    done = [a for a in attempts if a.outcome != "OPEN"]
    passed = [a for a in done if a.outcome == "PASSED"]
    return {
        "attempts_finished": len(done),
        "passed": len(passed),
        "failed": len(done) - len(passed),
        "still_open": len(attempts) - len(done),
        "pass_rate": (len(passed) / len(done)) if done else float("nan"),
        "avg_trading_days_to_pass": float(np.mean([a.trading_days for a in passed])) if passed else float("nan"),
        "avg_calendar_days_to_pass": float(np.mean([a.calendar_days for a in passed])) if passed else float("nan"),
        "median_min_cushion": float(np.median([a.min_cushion for a in attempts])) if attempts else float("nan"),
    }


def regime_breakdown(trades: list, regime_by_day: dict) -> pd.DataFrame:
    if not trades or not regime_by_day:
        return pd.DataFrame()
    rows = []
    for t in trades:
        rows.append({"regime": regime_by_day.get(t.day, "unknown"), "pnl": t.pnl, "win": t.pnl > 0})
    df = pd.DataFrame(rows)
    g = df.groupby("regime").agg(trades=("pnl", "size"), net=("pnl", "sum"), win_rate=("win", "mean"),
                                 avg=("pnl", "mean"))
    return g


def classify_days(m) -> dict:
    """Real-data regime labels per trading day (RTH 09:30-16:00 ET):
    trend if |close-open| >= 50% of range, else range; 'volatile' if range > 1.5x the 20-day median."""
    df = pd.DataFrame({"day": m.day, "o": m.o, "h": m.h, "l": m.l, "c": m.c, "hhmm": m.hhmm})
    rth = df[(df.hhmm > 930) & (df.hhmm <= 1600)]
    g = rth.groupby("day").agg(o=("o", "first"), h=("h", "max"), l=("l", "min"), c=("c", "last"))
    rng = g.h - g.l
    med = rng.rolling(20, min_periods=5).median()
    labels = {}
    for d, row in g.iterrows():
        r = row.h - row.l
        if r <= 0:
            continue
        if not np.isnan(med.loc[d]) and r > 1.5 * med.loc[d]:
            labels[d] = "volatile"
        elif abs(row.c - row.o) >= 0.5 * r:
            labels[d] = "trend_up" if row.c > row.o else "trend_down"
        else:
            labels[d] = "range"
    return labels


def fmt(v):
    if isinstance(v, float):
        return f"{v:,.2f}" if abs(v) >= 1 or v == 0 else f"{v:.3f}"
    return str(v)


def markdown_report(title: str, meta: dict, tm: dict, dm: dict, am: dict, roll: dict, reg: pd.DataFrame,
                    out: SimOutput, warning: str = "") -> str:
    lines = [f"# {title}", ""]
    if warning:
        lines += [f"> **{warning}**", ""]
    lines += ["## Run", "", "| Item | Value |", "|---|---|"]
    lines += [f"| {k} | {fmt(v)} |" for k, v in meta.items()]
    lines += ["", "## Trade statistics (continuous run with evaluation resets)", "", "| Metric | Value |", "|---|---|"]
    lines += [f"| {k} | {fmt(v)} |" for k, v in tm.items()]
    lines += ["", "## Daily performance", "", "| Metric | Value |", "|---|---|"]
    lines += [f"| {k} | {fmt(v)} |" for k, v in dm.items()]
    lines += ["", "## Evaluation attempts (sequential: restart after each pass/fail)", "", "| Metric | Value |", "|---|---|"]
    lines += [f"| {k} | {fmt(v)} |" for k, v in am.items()]
    if roll:
        lines += ["", "## Rolling-start study (independent evaluation started every trading day)", "",
                  "| Metric | Value |", "|---|---|"]
        lines += [f"| {k} | {fmt(v)} |" for k, v in roll.items()]
    if reg is not None and len(reg):
        lines += ["", "## Market-condition breakdown", "", "| Regime | Trades | Net P&L | Win rate | Avg P&L |",
                  "|---|---|---|---|---|"]
        for r, row in reg.iterrows():
            lines.append(f"| {r} | {int(row.trades)} | {row.net:,.2f} | {row.win_rate:.1%} | {row.avg:,.2f} |")
    lines += ["", "## Risk locks triggered", "", "| Lock | Count |", "|---|---|"]
    lines += [f"| {k} | {v} |" for k, v in sorted(out.locks.items(), key=lambda kv: -kv[1])] or ["| none | 0 |"]
    lines += ["", "## Signals not taken (gate reasons)", "", "| Reason | Count |", "|---|---|"]
    lines += [f"| {k} | {v} |" for k, v in sorted(out.blocked.items(), key=lambda kv: -kv[1])] or ["| none | 0 |"]
    lines += ["", f"_Generated {_dt.datetime.now():%Y-%m-%d %H:%M}. Past or simulated results do not guarantee future "
              "results or passing an evaluation._", ""]
    return "\n".join(lines)
