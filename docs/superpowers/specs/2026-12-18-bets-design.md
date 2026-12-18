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
