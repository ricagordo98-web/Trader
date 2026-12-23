# Bets: EuroMillions history and a bet ledger with limits (sub-project 4, first part)

Date: 2026-12-18. Approved in conversation ("Sim podes"). User asked for EuroMillions draw history with probabilities, not certainties, and later odds comparison and event suggestions.

## Honest framing (shown in the UI)

- EuroMillions draws are independent and random. Past draws do not predict future ones. The app shows frequencies and a uniformity test only to show that the data looks like a fair draw. It never suggests "likely" numbers.
- The jackpot odds are 1 in 139 838 160 and on average a ticket returns about half of the stake (the prize fund is about 50% of sales).
- Sports betting has a built-in margin. No guarantees.
- Polymarket is not available in Portugal (SRIJ); the ledger only records bets the user places with licensed operators.

## Scope of this part

1. **EuroMillions** (`/euromillions`): table `EuroMillionsDraws` (date unique, five numbers, two stars; global, not per user).
   - **Rules by date** (verified against Wikipedia and lottery.co.uk): main numbers are always 1-50. Stars: 1-9 before 2011-05-10, 1-11 from 2011-05-10 to 2016-09-23, 1-12 from 2016-09-24. Draw days: Fridays only before 2011-05-10, Tuesdays and Fridays after.
   - **Import** by pasting text or CSV. For each line the parser takes the first date (ISO, `dd/MM/yyyy`, `dd-MMM-yyyy`, `d MMMM yyyy`; never month-first) and the next seven integers. It rejects a line when the date is not a valid draw day, a number is outside 1-50, a star is outside the range for that date, or values repeat. It reports every rejected line with the reason. Add one draw manually with the same validation.
   - **Statistics:** numbers use the whole history; stars use only draws from 2016-09-24 (12-star era). Per number/star: count, expected count (equal chance), last date. Chi-square uniformity test (49 and 11 degrees of freedom) with p-value and a plain explanation that a normal result means "consistent with a fair draw". No "overdue" or "hot" labels.
   - **Probabilities** (the real content): the exact odds of each of the 13 prize tiers per ticket from `C(5,k)·C(45,5-k)/C(50,5) × C(2,j)·C(10,2-j)/C(12,2)`; the jackpot is 1 in 139 838 160. Expected return: on average less than half of the stake comes back.
   - **Random ticket:** uniformly random five numbers and two stars. A note says that no ticket is more likely than another; only tickets of numbers popular with other players (for example only calendar dates up to 31) are more likely to share a prize.
2. **Bet ledger** (`/bets`): table `Bets` (per user): date, kind (sports, EuroMillions, other), description, platform, stake, decimal odds (optional), status (pending, won, lost, void), returned amount. Summary: staked, returned, net, ROI, per kind, this month's staked and net, pending count.
   - **Limits** (app setting `bets:{userId}`): monthly loss limit and monthly stake limit, 0 = off. **They block**: a new bet is refused when its stake would push this month's staked amount over the stake limit or when this month's net loss already reached the loss limit. A losing streak of 3 or more settled bets shows a warning ("não recuperes perdas") but does not block.
   - On the first visit with no limits set the page shows a prominent prompt to define them.
3. Menu group "Apostas" with the two pages. One migration adds both tables (no foreign keys).

## Out of scope (next)

Odds comparison and event suggestions (needs a licensed odds data source and API key), automatic fetching of draw results, Polymarket.

## Testing

Parser (date formats, non-draw days, star range by era, bad lines), chi-square p-value against known values, stats counts, star statistics only for the 12-star era, prize tier probabilities (jackpot 1/139 838 160, tiers sum with the no-prize case to 1), bet net/ROI/month summary, blocking limits and streak warning, API round trips, ownership isolation for bets.

## Part 2 (2026-12-18): tools, odds, other games

Built after the first part, all additive. Limits: increases (and switching a limit off) take effect after 24 h, decreases apply at once; a voluntary pause can only be extended; chasing-loss warnings (a bet within 60 min of a loss, or more than double the usual stake after a loss) never block. Deposits and withdrawals feed an estimated operator balance; odds calculator (margin, fair odds), expected value with quarter Kelly capped at 2% of the bankroll and the monthly limits, ROI with a confidence interval and bets needed, CLV from closing odds, a seeded bankroll simulator labelled as a simulation, and a breakdown by operator, kind and odds band (groups under 20 bets are muted).

**Sources checked for odds (robots.txt read, one request each):**

| Operator | Result |
|---|---|
| Betclic Portugal | `robots.txt` only blocks URLs with a query string. The home page embeds a server-rendered state with the full-time 1X2 of about 40 upcoming football matches. **Used.** Cached 10 min, refresh limited to once every 2 min, generic user agent, live matches excluded. |
| Bwin | The page calls an internal API with a key lifted from its own front end, and the default 3-way market is "2UP" (early payout), whose prices are not comparable with a plain 1X2. **Not used.** |
| ESC Online | Cloudflare challenge. **Not used** (no bypass). |
| Placard | Odds only appear after the page's own scripts run, and the page's data is a compressed proprietary binary format plus WebSocket (no readable endpoint). Read by rendering the public page in a hidden Edge (home plus Portuguese football, 16-24 games, 16-23 s, retried because about one render in four comes back empty). Needs Edge on the server PC. Paired with Betclic only on same kickoff (10 min) plus normalised team names, never forced. |
| Betano, Solverde | Odds only appear after the page's own scripts run. **Not used** (Solverde declined by the user). |

Other operators are compared by typing their odds; a guard flags legs that differ by more than 15% or a best-of-both book with negative margin as a probable mismatch. Odds suggestions are hidden while the user is paused or has hit a limit.

**Other games:** EuroDreams history comes from the same third-party archive (326 draws since 2023-11-06, Mondays and Thursdays only, numbers 1-40, dream number 1-5, row count equal to the last draw number every year). Totoloto (5 of 49 plus a lucky number of 13, Wednesdays and Saturdays) has only rules and the jackpot odds: no verifiable results source was found. `BetKind` gained `EuroDreams` and `Totoloto`.

**Also:** Hoje shows net worth (real accounts at balance plus unrealised result, plus the estimated betting balance; demo accounts excluded; accounts in another currency are skipped and counted) and warns when betting is more than 10% of it. Bets unresolved for 48 h raise one in-app reminder each through the existing alert pipeline (ntfy only if a topic is configured).

**Not built:** betting lab on historical results, automatic closing-odds capture for linked bets, a weekly betting summary, a user-set betting cap.
