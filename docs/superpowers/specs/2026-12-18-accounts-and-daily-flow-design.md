# Accounts and daily flow (sub-project 1)

Date: 2026-12-18. Status: approved in conversation ("Pode ser, concordo. Aplica tudo").

## Why

The app has ~20 pages and shows unproven model signals in the same confident voice as everything else.
The user is about to trade real money (~500 EUR) on several platforms, one per trading style.
Research so far found no proven edge, so the app must lead with process, risk and honest evidence.

This is sub-project 1 of 5:

1. **Accounts + reorganisation around one daily flow** (this spec).
2. Fill in "O meu sistema" with the user: plan, 2-3 swing setups, risk limits per account.
3. Core (long-term) screen: monthly ETF plan and rotation.
4. Bets: betting accounts, bankroll, limits, honest EV, odds comparison, EuroMillions draw history with frequencies (probabilities, never certainties).
5. New app name.

## Scope

### 1. Accounts

Each account is one platform used for one trading style.

- `TradingAccount` entity (table `TradingAccounts`): `Id`, `UserId`, `Name`, `Platform`, `Purpose` (`LongTerm`, `Swing`, `Intraday`), `IsDemo`, `Currency`, `StartingCapital`, `Archived`, `CreatedAt`.
  No risk or loss-limit fields here: the risk settings stay in the one existing place (account profile + trading plan) until sub-project 2, so no screen shows two different limits.
- `JournalTrade.AccountId` (nullable). A trade opened with an account gets `Platform` = the account's platform.
- Summary per account (pure calculator in Core, unit tested): balance = starting capital + realised net P&L of closed trades, realised P&L, today's realised P&L, open trades, closed trades, average R.
- One-click "Create suggested accounts" when the user has none: Trading 212 (long term, real, 400 EUR), XTB (swing, real, 100 EUR), XTB Demo (intraday, demo, 10 000 EUR).
- Existing trades are **not** linked automatically (their sizes predate the new accounts). They show under a "Sem conta" filter and the user assigns an account per trade.
- Safety rule carried over from the platform select: while the trading system is in the Paper phase only demo accounts can be used (dialog and server).
- API `/api/accounts`: list with summaries, create, update, archive, setup-defaults. `PUT /api/journal/trades/{id}/account` assigns or clears a trade's account.
- Page `/accounts` (Operar → Contas): account cards with summary, add/edit dialog, archive.
- Trade dialog: account picker replaces the free platform select; the Journal trades list can be filtered by account.

Out of scope here (sub-project 2): per-account risk rules, sizing from the selected account's capital, deposits/withdrawals.

### 2. Evidence badges

No new grader: the badge maps the existing `ModelReliabilityReport.Verdict` (cost-adjusted R, clustered CI, minimum samples) per horizon, so the badge and the Fiabilidade tab can never disagree.

- `High` → "Vantagem provável"; `Moderate` → "Provável, amostra curta"; `Unproven` / `Insufficient` → "Por provar"; `NoEdge` → "Sem vantagem".
- Shown on the Hoje suggestions card and at the top of the Prediction suggestions tab (swing and intraday), with the verdict reasons in a tooltip. Unproven signals are never presented as a recommendation.

### 3. Navigation and Hoje

- `/` becomes **Hoje** (the current Session page, extended). `/session` stays as an alias. News moves to `/news`.
- Hoje adds, at the top: one card per active account (balance, today's P&L vs daily limit, open trades) and the system status line (can trade or blockers, from `/api/system/status`). The rest of Session stays.
- Menu:
  - Hoje
  - Operar: Ideias (`/prediction`), Análise de trade, Carteira, Contas, O meu sistema
  - Mercados: Ativos, Gráficos, Mapa do mercado, Notícias, Calendário, Comunidade
  - Laboratório: Projeção, Rotação de ETFs, Arena de robôs
  - Aprender: unchanged
  - Configurações
- Bottom nav (mobile): Hoje, Assistente, Ideias, Carteira, Mais.
- No page is deleted.

## Testing

xUnit + FluentAssertions: account summary calculator, account validator, paper-phase account rule, account service (setup-defaults, archive, ownership), journal open with account sets platform and account id, assigning an account to a trade.
