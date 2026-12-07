# Release Notes

## 2026-12-07 - P3/P4 pre-push validation

- Extended-timeout full-suite run: 128 passed, 0 failed, 0 skipped.
- After adding live-acknowledgement precedence and `SEC bans crypto` coverage, the full suite passed with 131 passed, 0 failed, 0 skipped.

## 2026-12-07 - P5 Binance price failures and rate-limit backoff

- Sandbox limitation: the test host could not connect in the sandbox. The full suite was rerun outside the sandbox with a 240-second VSTest connection timeout: 143 passed, 0 failed, 0 skipped.
- Added explicit failed/invalid/rate-limited price results, shared Binance REST backoff, and skip behavior for price-dependent risk and portfolio calculations.
