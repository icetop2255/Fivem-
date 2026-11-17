# PropGuardian backtest - MCL_synthetic_mechanics

> **SYNTHETIC DATA - this run only verifies that the EA's mechanics and risk locks behave correctly. It says NOTHING about real-market profitability or the probability of passing an evaluation.**

## Run

| Item | Value |
|---|---|
| source | synthetic seed=7 days=250 |
| instrument | MCL |
| bars | 69000 |
| first_bar | 2025-01-05 18:05:00-05:00 |
| last_bar | 2025-12-19 17:00:00-05:00 |
| signals_generated | 70 |
| runtime_s | 31.20 |
| profit_target | 1,500.00 |
| max_drawdown | 1,000.00 |
| trail_mode | IntradayRealTime |
| risk_per_trade | 120.00 |

## Trade statistics (continuous run with evaluation resets)

| Metric | Value |
|---|---|
| total_trades | 5 |
| win_rate | 0.400 |
| profit_factor | 0.318 |
| net_profit | -262.48 |
| avg_win | 61.32 |
| avg_loss | -128.37 |
| avg_rr_realized | 0.478 |
| avg_r_multiple | -0.424 |
| expectancy_per_trade | -52.50 |
| max_consecutive_losses | 2 |
| max_closed_drawdown | 262.48 |
| long_trades | 1 |
| short_trades | 4 |
| by_setup | {'Breakout-Retest': 5} |
| by_exit | {'stop': 3, 'session flatten': 2} |
| max_intraday_open_equity_dd | 262.48 |

## Daily performance

| Metric | Value |
|---|---|
| calendar_sessions | 250 |
| sessions_traded | 4 |
| positive_days_pct | 0.250 |
| avg_day_pnl_traded | -65.62 |
| best_day | 99.82 |
| worst_day | -131.10 |
| best_day_share_of_net | nan |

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
| median_min_cushion | 118.90 |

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
| median_min_cushion | 481.76 |

## Market-condition breakdown

| Regime | Trades | Net P&L | Win rate | Avg P&L |
|---|---|---|---|---|
| trend_down | 4 | -135.08 | 50.0% | -33.77 |
| trend_up | 1 | -127.40 | 0.0% | -127.40 |

## Risk locks triggered

| Lock | Count |
|---|---|
| none | 0 |

## Signals not taken (gate reasons)

| Reason | Count |
|---|---|
| cushion <= safety buffer | 44 |
| news blackout | 18 |
| cool-down after loss | 2 |
| position open | 1 |

_Generated 2026-11-17 11:05. Past or simulated results do not guarantee future results or passing an evaluation._
