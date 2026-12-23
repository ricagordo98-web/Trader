# Long-term core screen (sub-project 3)

Date: 2026-12-18. Approved in conversation ("Sim pode ser" after the proposal of a monthly ETF plan screen).

## Why

The only approach with evidence on the user's side is buying broad, cheap ETFs regularly and holding (the swing rules tested on 2026-12-18 had no net edge). The ~400 EUR core on Trading 212 needs a simple home: a target split, what to buy this month, and how it is doing. No timing, no forecasts.

## Scope

- **Plan** stored as an app setting `core:{userId}` (no migration): monthly contribution (account currency) and up to 10 targets (`Symbol`, `Percent`), percents summing to 100, symbols unique. Validator in Core.
- **Holdings** are the open journal trades on non-archived `LongTerm` accounts, grouped by symbol: quantity, cost (entry x quantity x fx + fees), current value (price x quantity x fx of the latest trade of that symbol), weight and drift against the target. Weights only count symbols that are targets; other holdings are shown but not rebalanced.
- **This month** (`CoreMath.Suggest`): split the chosen contribution across targets so underweight targets are bought first. Never sells. Amounts per target are `max(0, target% x (value + contribution) - value)`, scaled so they add up to the contribution. Quantity is shown only when the price in the account currency is known; otherwise only the amount.
- **Registering a purchase:** a small dialog creates a journal trade (buy, no stop) on a chosen `LongTerm` account, using the existing journal API (`AccountId`, platform from the account).
- **Trading system isolation:** trades on `LongTerm` accounts are excluded from the swing/intraday plan checks (open positions, trades per day, loss limits, streaks) and from the system performance, so monthly purchases never block or pollute swing trading.
- **Page** `/core` ("Longo prazo", Operar menu): plan form, holdings table with drift, this month's suggested purchases with a "Registar compra" action, and an honest note (buy and hold, no market timing; the rotation page in Laboratório did not beat SPY in return).
- API: `GET/PUT /api/core/plan`.

## Out of scope

Dividends, automatic broker sync, selling/rebalancing by sales, tax lots, a long-term account performance curve.

## Testing

`CoreMath` (holdings grouping, value, suggestion split including overweight target, zero contribution, missing price), plan validator, plan API round trip and ownership, and that long-term account trades do not count in the system status.
