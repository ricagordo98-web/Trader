# Setups: pre-registered historical test

Date: 2026-12-18. Written and committed **before** any data was fetched or any backtest was run.

## Question

Do the four built-in setup rules (`TrendPullback`, `Breakout`, `RsiReversal`, `MovingAverageCross`) show a net edge for a long-only swing trader on a small real account (XTB, EUR), after realistic costs?

History can only reject a rule, never prove one. A rule that is not rejected is created as an "unproven" setup and may only be traded on the demo account until the forward paper phase says otherwise.

## Fixed design (no parameter search)

- **Rules:** the four `SetupStrategy` defaults only: `LongOnly = true`, `Lookback = 20`, `RsiLevel = 30`, `StopAtr = 1.5`, `TargetR = 2`, `MaxBars = 20`. Entry at the next bar's open. One position per symbol at a time. No other parameter values are tried. Hypotheses tested: **4**.
- **Data:** Yahoo daily bars fetched with `period1=2012-01-01` and `period2=2026-12-18` (never `range=max`). A symbol is used only if it has at least 1 500 bars and the median spacing between bars is at most 4 days.
- **Universe A (primary):** the 36 ETFs in the app catalogue. 31 are US-listed and not available to EU retail on XTB; they are used as proxies for the equivalent UCITS ETFs, so the question is "does the rule have an edge on broad index/sector exposure".
- **Universe B (secondary, informational):** the 68 stocks in the catalogue. These are today's popular names, so survivorship and look-ahead bias inflate long-only trend rules. Reported, never used alone to accept a rule.
- **Fills:** a stop is hit at `min(open, stop)` when the bar gaps through it (the existing backtester exited at the stop price even on gaps; this is fixed first). Targets fill at the target price. Time exit at the close of the last bar.
- **Costs (round trip, as % of price), converted to R as `cost% * entry / risk`:**
  - Universe A: 0.10% (spread; XTB real stocks/ETFs have 0 commission below 100 000 EUR a month; EUR-listed UCITS proxy).
  - Universe B: 0.10% for EUR-listed stocks, 1.10% for others (0.5% FX conversion on each leg plus spread).
  - Sensitivity: the same runs with costs doubled.
- **Statistics:** mean net R per trade, with trades clustered by entry **week** (mean of weekly mean R, t-statistic on weeks, 95% interval). Also: a **random-entry control** in the same universe, same stop/target/time rules and same number of entries per symbol, 20 random draws; the rule's mean R minus the control's mean R.
- **Split:** in-sample 2012-2019, out-of-sample 2020-2026, reported separately.

## Decision rule

A rule is **not rejected** only if, in Universe A at the base cost, all of these hold:

1. Weekly-clustered t-statistic of net mean R is at least 2.5 (Bonferroni over 4 rules) over the full period.
2. Mean net R is positive in **both** the in-sample and out-of-sample halves.
3. Net mean R beats the random-entry control by a positive margin whose 95% interval excludes zero.
4. Still positive at doubled cost.

A rule is **rejected** if the clustered 95% interval of net mean R is entirely below zero. Anything in between is **inconclusive**.

## What happens with the result

- Not rejected: created as a setup named with "(por provar)", active only for the XTB Demo account, with the numbers shown in its description.
- Inconclusive or rejected: not created as an active setup. The numbers are reported to the user as they are. No parameters are loosened to get a pass.
- Whatever the outcome, the real-account view is reported separately: with a stop around 1.5 ATR, 1 EUR of risk on a 100 EUR account and USD-listed assets (1.1% round-trip cost), the cost per trade in R is computed and reported, because it can sink swing trading on this account by itself.
