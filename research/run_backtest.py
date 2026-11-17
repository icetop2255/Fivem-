#!/usr/bin/env python3
"""PropGuardian research backtester.

Examples
--------
Real data exported from NinjaTrader (Tools > Historical Data > Export, 1-minute, Last):
    python research/run_backtest.py --csv "MES 03-26.Last.txt" --instrument MES --bar-minutes 5 --rolling

Synthetic data (MECHANICS TEST ONLY - not evidence of edge):
    python research/run_backtest.py --synthetic --days 250 --instrument MES --rolling

Parameter overrides use the Config field names:
    python research/run_backtest.py --csv data.txt --instrument MNQ --set risk_per_trade=100 --set reward_risk=1.8
"""
from __future__ import annotations

import argparse
import ast
import json
import os
import sys
import time

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))

from propguardian import Config, INSTRUMENTS, SESSION_PRESETS, Market, compute_signals, Simulator, rolling_start_study  # noqa: E402
from propguardian.data import load_csv, synthetic_bars  # noqa: E402
from propguardian import report as rp  # noqa: E402


def parse_overrides(cfg: Config, sets: list[str]) -> None:
    for s in sets or []:
        k, v = s.split("=", 1)
        if not hasattr(cfg, k):
            raise SystemExit(f"Unknown config field: {k}")
        try:
            val = ast.literal_eval(v)
        except Exception:
            val = v
        setattr(cfg, k, val)


def main(argv=None) -> int:
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    src = ap.add_mutually_exclusive_group(required=True)
    src.add_argument("--csv", help="NinjaTrader export or generic OHLCV CSV")
    src.add_argument("--synthetic", action="store_true", help="generate regime-switching synthetic data")
    ap.add_argument("--instrument", default="MES", choices=sorted(INSTRUMENTS))
    ap.add_argument("--data-tz", default="America/New_York", help="time zone of the CSV timestamps")
    ap.add_argument("--bar-minutes", type=int, default=None, help="resample to N-minute bars")
    ap.add_argument("--days", type=int, default=250, help="synthetic: number of trading days")
    ap.add_argument("--seed", type=int, default=7, help="synthetic: RNG seed")
    ap.add_argument("--rolling", action="store_true", help="also run the rolling-start evaluation study")
    ap.add_argument("--max-starts", type=int, default=None, help="limit rolling-start runs (sampled evenly)")
    ap.add_argument("--set", action="append", help="override config field, e.g. --set risk_per_trade=100")
    ap.add_argument("--out", default="research/results", help="output directory")
    ap.add_argument("--tag", default=None, help="name for output files")
    args = ap.parse_args(argv)

    cfg = Config(**SESSION_PRESETS.get(args.instrument, {}))
    parse_overrides(cfg, args.set)
    cfg.validate()
    inst = INSTRUMENTS[args.instrument]

    t0 = time.time()
    warning = ""
    if args.synthetic:
        df, regimes = synthetic_bars(days=args.days, seed=args.seed,
                                     start_price={"MES": 5000, "ES": 5000, "MNQ": 18000, "NQ": 18000,
                                                  "MGC": 2400, "GC": 2400, "MCL": 75, "CL": 75}[args.instrument],
                                     tick=inst.tick_size, bar_minutes=args.bar_minutes or 5)
        regime_by_day = {}
        warning = ("SYNTHETIC DATA - this run only verifies that the EA's mechanics and risk locks behave correctly. "
                   "It says NOTHING about real-market profitability or the probability of passing an evaluation.")
        source = f"synthetic seed={args.seed} days={args.days}"
    else:
        df = load_csv(args.csv, data_tz=args.data_tz, bar_minutes=args.bar_minutes)
        source = os.path.basename(args.csv)

    m = Market.from_frame(df)
    if args.synthetic:
        import datetime as dt
        regime_by_day = {}
        for d_ord in set(m.day):
            regime_by_day[d_ord] = regimes.get(dt.date.fromordinal(int(d_ord)), "unknown")
    else:
        regime_by_day = rp.classify_days(m)

    sig = compute_signals(m, cfg, inst)
    sim = Simulator(m, sig, cfg, inst)
    out = sim.run(start=0)
    roll_results = rolling_start_study(sim, args.max_starts) if args.rolling else []

    tm = rp.trade_metrics(out.trades)
    tm["max_intraday_open_equity_dd"] = rp.max_intraday_trailing_dd(out)
    dm = rp.daily_metrics(out)
    am = rp.attempt_metrics(out.attempts)
    rm = rp.attempt_metrics(roll_results) if roll_results else {}
    reg = rp.regime_breakdown(out.trades, regime_by_day)
    meta = {
        "source": source, "instrument": args.instrument, "bars": len(m),
        "first_bar": str(m.ts[0]), "last_bar": str(m.ts[-1]),
        "signals_generated": int((sig.direction != 0).sum()),
        "runtime_s": round(time.time() - t0, 1),
        "profit_target": cfg.profit_target, "max_drawdown": cfg.max_drawdown,
        "trail_mode": cfg.trail_mode, "risk_per_trade": cfg.risk_per_trade,
    }

    tag = args.tag or f"{args.instrument}_{'synthetic' if args.synthetic else os.path.splitext(source)[0]}"
    os.makedirs(args.out, exist_ok=True)
    md = rp.markdown_report(f"PropGuardian backtest - {tag}", meta, tm, dm, am, rm, reg, out, warning)
    with open(os.path.join(args.out, f"{tag}.md"), "w") as f:
        f.write(md)
    with open(os.path.join(args.out, f"{tag}.json"), "w") as f:
        json.dump({"meta": meta, "trades": tm, "daily": dm, "attempts": am, "rolling": rm,
                   "config": cfg.to_dict()}, f, indent=2, default=str)
    import csv
    with open(os.path.join(args.out, f"{tag}_trades.csv"), "w", newline="") as f:
        w = csv.writer(f)
        w.writerow(["entry_time", "exit_time", "dir", "qty", "entry", "exit", "stop0", "pnl", "risk", "R", "setup", "exit_reason"])
        for t in out.trades:
            w.writerow([t.entry_time, t.exit_time, t.direction, t.qty, t.entry, t.exit, t.stop0, round(t.pnl, 2),
                        round(t.risk_dollars, 2), round(t.r_multiple, 2), t.setup, t.exit_reason])
    print(md)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
