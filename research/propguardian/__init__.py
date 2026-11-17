"""PropGuardian research toolkit: Python mirror of the NinjaTrader 8 PropGuardianEA for backtesting
evaluation pass rates on exported historical data."""
from .config import Config, INSTRUMENTS, SESSION_PRESETS, InstrumentSpec  # noqa: F401
from .risk import DrawdownTracker, compute_quantity, max_contracts_allowed  # noqa: F401
from .signals import Market, compute_signals  # noqa: F401
from .backtest import Simulator, rolling_start_study  # noqa: F401
