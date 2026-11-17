# PropGuardian backtest - MNQ_synthetic_mechanics

> **SYNTHETIC DATA - this run only verifies that the EA's mechanics and risk locks behave correctly. It says NOTHING about real-market profitability or the probability of passing an evaluation.**

## Run

| Item | Value |
|---|---|
| source | synthetic seed=7 days=250 |
| instrument | MNQ |
| bars | 69000 |
| first_bar | 2025-01-05 18:05:00-05:00 |
| last_bar | 2025-12-19 17:00:00-05:00 |
| signals_generated | 48 |
| runtime_s | 30.80 |
| profit_target | 1,500.00 |
| max_drawdown | 1,000.00 |
| trail_mode | IntradayRealTime |
| risk_per_trade | 120.00 |

## Trade statistics (continuous run with evaluation resets)

| Metric | Value |
|---|---|
| total_trades | 27 |
| win_rate | 0.333 |
| profit_factor | 1.25 |
| net_profit | 132.00 |
| avg_win | 74.46 |
| avg_loss | -29.90 |
| avg_rr_realized | 2.49 |
| avg_r_multiple | 0.028 |
| expectancy_per_trade | 4.89 |
| max_consecutive_losses | 5 |
| max_closed_drawdown | 317.72 |
| long_trades | 14 |
| short_trades | 13 |
| by_setup | {'Breakout-Retest': 22, 'Liquidity-Sweep': 5} |
| by_exit | {'target': 8, 'stop': 18, 'stop level reached intrabar': 1} |
| max_intraday_open_equity_dd | 426.22 |

## Daily performance

| Metric | Value |
|---|---|
| calendar_sessions | 250 |
| sessions_traded | 25 |
| positive_days_pct | 0.320 |
| avg_day_pnl_traded | 5.28 |
| best_day | 215.04 |
| worst_day | -103.70 |
| best_day_share_of_net | 1.63 |

## Evaluation attempts (sequential: restart after each pass/fail)

| Metric | Value |
|---|---|
| attempts_finished | 0 |
| passed | 0 |
| failed | 0 |
| still_open | 1 |
| pass_rate | nan |
| avg_trading_days_to_pass | nan |
| avg_calendar_days_to_pass | nan |
| median_min_cushion | 426.78 |

## Rolling-start study (independent evaluation started every trading day)

| Metric | Value |
|---|---|
| attempts_finished | 0 |
| passed | 0 |
| failed | 0 |
| still_open | 63 |
| pass_rate | nan |
| avg_trading_days_to_pass | nan |
| avg_calendar_days_to_pass | nan |
| median_min_cushion | 512.62 |

## Market-condition breakdown

| Regime | Trades | Net P&L | Win rate | Avg P&L |
|---|---|---|---|---|
| range | 4 | -127.20 | 0.0% | -31.80 |
| trend_down | 8 | 265.96 | 50.0% | 33.24 |
| trend_up | 13 | -43.78 | 30.8% | -3.37 |
| volatile | 2 | 37.02 | 50.0% | 18.51 |

## Risk locks triggered

| Lock | Count |
|---|---|
| none | 0 |

## Signals not taken (gate reasons)

| Reason | Count |
|---|---|
| size = 0 (risk budget too small for 1 contract) | 12 |
| news blackout | 4 |
| position open | 3 |
| min bars between trades | 2 |

_Generated 2026-11-17 11:05. Past or simulated results do not guarantee future results or passing an evaluation._
