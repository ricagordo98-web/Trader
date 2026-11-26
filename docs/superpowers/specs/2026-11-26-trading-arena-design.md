# Trading arena (2026-11-26)

A page (`/arena`) where automated bots paper-trade with virtual money so the user can see, with numbers, whether any system makes money.

## Bots

All bots start with 10 000, risk 1% of realized equity per trade (position notional capped at 2x equity), hold at most 5 positions (pending entries count), and pay the app `CostModel` costs (round trip by asset class plus overnight financing per calendar day held). Default exits: stop 2x ATR(14), target 3x ATR, time exit after 10 bars. Universe: the watchlist instruments, daily bars.

| Key | Bot | Rule | History | Live |
|-----|-----|------|---------|------|
| buyhold | Buy & Hold SPY | Buys SPY once with all capital, never sells, one round-trip cost, no financing | yes | yes |
| random | Aleatório | Each bar, 1% chance per asset of a random-direction entry | yes | yes |
| pullback / breakout / rsi / macross | Setups | `SetupBacktester` signals, both directions | yes | yes |
| momentum | Momentum 12-1 | First bar of each month: sign of the 12-1 month return; stop 3x ATR, no target, 21 bars; ranked by strength | yes | yes |
| model | Segue o modelo | New live swing suggestions (non-shadow, variant A) with their own stop/target distances | no | yes |
| llm-filter | LLM filtro | Candidates from the setup and momentum bots; the local LLM accepts or rejects each one (max 8 calls a day) | no | yes |
| llm-free | LLM livre | One call a day with the 15 assets that moved most (5-day move in ATR units); the LLM picks up to the free slots, stop 1-4 ATR, target 1-8 ATR | no | yes |

When more candidates than free slots exist, the order is a seeded shuffle (momentum: by strength).

## Execution

- Decisions use completed daily bars only; entries fill at the next bar's open; stop is checked before target on the same bar; gaps fill at the open.
- History: last 5 years of daily candles, 252-bar warm-up, rule bots only. Stored in `AppSettings` key `arena.history`.
- Live: `ArenaWorker` runs once a day from 07:00 local. Each symbol is evaluated once per new completed bar (state in `AppSettings` key `arena.live`). Trades are rows in `ArenaTrades`; daily equity per bot in `ArenaEquity`. If the local LLM is unavailable the bot records "não decidiu" for the day.

## Verdict

Each bot (except the benchmark and the control) is compared with the Random bot on net R per trade (Welch, 95%). With fewer than 30 trades on either side: small sample.

## Testing

Core logic (signals, sizing, exits, costs, completed-bar rule, simulation, verdicts, LLM parsing) is pure and unit-tested; the LLM is tested through parsed fake replies.
