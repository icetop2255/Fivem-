#!/usr/bin/env bash
# Compile-check PropGuardianEA.cs on Linux against compile-only NinjaTrader stubs.
# Catches syntax/type errors in the strategy's own code. It cannot prove NinjaTrader API
# compatibility - the final compile must happen in NinjaTrader 8 (NinjaScript Editor, F5).
set -euo pipefail
cd "$(dirname "$0")/.."
mcs -target:library -nowarn:0618,0108,0114 -r:System.dll -r:System.Core.dll \
    -out:/tmp/propguardian_check.dll \
    tools/nt8-stubs/NinjaTraderStubs.cs NinjaTrader8/Strategies/PropGuardianEA.cs
echo "OK: PropGuardianEA.cs compiles against stubs"
