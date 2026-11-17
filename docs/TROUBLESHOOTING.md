# Troubleshooting

| Symptom | Cause | Fix |
|---|---|---|
| Compile error in the NinjaScript Editor | A file was partially copied, or another file in `Strategies` defines the same enum names | Make sure the file is complete. The enums live in the `PropGuardian` namespace, so rename any conflicting third-party enums. Press F5 and read the first error in the list. |
| Strategy shows yellow and never trades live | `Start behavior = Wait until flat` and the historical virtual position isn't flat | Wait for the next flat, or use `Immediately submit`, or choose `Adopt account position` (see Recovery below). |
| Dashboard shows `WAIT: Outside trading session` all day | Time-zone mismatch | `Trading time zone id` must be a Windows ID such as `Eastern Standard Time`. Check the NinjaTrader time zone under `Tools > Options > General`. |
| `Size=0: budget ..., cap ...` in the log | The risk budget can't pay for one contract (usually a mini, or a very wide stop) | Intended. Trade the micro contract, or accept fewer trades. Don't raise the risk to force trades. |
| Dashboard HWM or threshold differs from the firm's | The firm counts differently, or the account had prior trading history | Enter the firm's values in `HWM override` / `Threshold override`, restart, then set them back to 0. Check the methodology inputs (STRATEGY.md §1). |
| `Account already holds this instrument (duplicate prevention)` | A manual position or another strategy instance holds the same instrument | Close it, or let the EA adopt it (Recovery). |
| `Connection lost` / `Reconnect grace period` | The data or order connection dropped | Entries resume automatically after the grace period. Broker-side stop and target orders stay at the exchange (Rithmic/Tradovate hold them server-side). |
| Strategy disabled itself after an order rejection | `RealtimeErrorHandling = StopCancelClose` (deliberately the safe choice) | Read the rejection in the Log tab (common causes: margin, a stop price on the wrong side of the market, or exchange closed). Fix it and re-enable. |
| `Daily loss limit`, `consecutive losses` or `Emergency buffer reached` lock | The protection worked as designed | The day lock clears automatically at the next CME session (18:00 ET). Don't bypass it. |
| `Account failed (threshold breached)` persists after restart | The breach is stored in the state file by design | If it was a test or a genuinely new account: set `Reset persisted state on start = true` once, or delete `Documents\NinjaTrader 8\PropGuardian\<account>_<key>_account.state`. |
| No signals for many days | The filters are strict by design (ADX, structure, VWAP, RSI, setup and room-to-target must all agree) | Check the `Last Block` row on the dashboard and the Output window. Use the Python report's gate table to see which filter blocks most often. Loosen settings **only** if the backtest supports it. |
| Dashboard not visible | `Show dashboard` is off, or the strategy runs from the Strategies tab with no chart | Enable the strategy on a chart. |
| Chart buttons missing | `Show chart buttons` is off, or the chart toolbar is hidden | Enable both. |
| Backtest pass/fail summary not printed | `Backtest: simulate evaluation resets = false`, or the NinjaScript Output window is closed | `New > NinjaScript Output`. |

## Recovery after a crash or terminal restart

1. Reconnect, open the chart, and enable PropGuardianEA with **Start behavior = Adopt account position** (the EA declares `IsAdoptAccountPositionAware`).
2. On start, the EA reloads its saved state from `Documents\NinjaTrader 8\PropGuardian\`: HWM, threshold, lock status, failed/target flags, daily trade counts, wins, losses, loss streak, and manual halt.
3. If a position is open, it is adopted. The EA immediately places a protective stop whose distance is the smaller of 1.5 × ATR and what the remaining cushion allows. Break-even and trailing then continue as normal.
4. New entries stay disabled until that protection is in place.

## Manual emergency stop

* **Chart button "PG EMERGENCY FLATTEN"**: asks for confirmation, flattens this strategy's position, and halts entries. The halt is persisted, so a restart doesn't resume trading.
* **"PG PAUSE / PG RESUME"**: halts or resumes new entries without flattening.
* **Property `EMERGENCY STOP`**: the same halt via the strategy settings.
* As a last resort, use NinjaTrader's own **Control Center > Accounts > right-click > Flatten Everything**.
