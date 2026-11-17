# PropGuardian backtest - MES_synthetic_mechanics

> **SYNTHETIC DATA - this run only verifies that the EA's mechanics and risk locks behave correctly. It says NOTHING about real-market profitability or the probability of passing an evaluation.**

## Run

| Item | Value |
|---|---|
| source | synthetic seed=7 days=250 |
| instrument | MES |
| bars | 69000 |
| first_bar | 2025-01-05 18:05:00-05:00 |
| last_bar | 2025-12-19 17:00:00-05:00 |
| signals_generated | 74 |
| runtime_s | 32.40 |
| profit_target | 1,500.00 |
| max_drawdown | 1,000.00 |
| trail_mode | IntradayRealTime |
| risk_per_trade | 120.00 |

## Trade statistics (continuous run with evaluation resets)

| Metric | Value |
|---|---|
| total_trades | 33 |
| win_rate | 0.394 |
| profit_factor | 0.562 |
| net_profit | -361.84 |
| avg_win | 35.69 |
| avg_loss | -41.29 |
| avg_rr_realized | 0.864 |
| avg_r_multiple | -0.267 |
| expectancy_per_trade | -10.96 |
| max_consecutive_losses | 6 |
| max_closed_drawdown | 494.65 |
| long_trades | 20 |
| short_trades | 13 |
| by_setup | {'Breakout-Retest': 32, 'Liquidity-Sweep': 1} |
| by_exit | {'stop': 26, 'target': 6, 'stop level reached intrabar': 1} |
| max_intraday_open_equity_dd | 564.57 |

## Daily performance

| Metric | Value |
|---|---|
| calendar_sessions | 250 |
| sessions_traded | 29 |
| positive_days_pct | 0.310 |
| avg_day_pnl_traded | -12.48 |
| best_day | 213.78 |
| worst_day | -127.44 |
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
| median_min_cushion | 324.18 |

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
| median_min_cushion | 475.51 |

## Market-condition breakdown

| Regime | Trades | Net P&L | Win rate | Avg P&L |
|---|---|---|---|---|
| range | 8 | -301.12 | 0.0% | -37.64 |
| trend_down | 6 | 32.63 | 66.7% | 5.44 |
| trend_up | 17 | -27.13 | 52.9% | -1.60 |
| volatile | 2 | -66.22 | 0.0% | -33.11 |

## Risk locks triggered

| Lock | Count |
|---|---|
| none | 0 |

## Signals not taken (gate reasons)

| Reason | Count |
|---|---|
| size = 0 (risk budget too small for 1 contract) | 19 |
| position open | 9 |
| news blackout | 7 |
| min bars between trades | 4 |
| cool-down after loss | 2 |

_Generated 2026-11-17 11:05. Past or simulated results do not guarantee future results or passing an evaluation._
