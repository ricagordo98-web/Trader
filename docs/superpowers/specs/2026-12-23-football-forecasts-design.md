# Football forecasts: match centre, forecaster arena and match statistics (phases 1 to 3)

Started 2026-12-23 on Ricardo's "Começa". Assumed until told otherwise: football only, private use, paper only.

## Why the odds are the baseline

Private study, 8 European leagues, 42 622 matches (2012-2026), tuned up to 2017/18 and tested on 24 328 later matches:

| Forecaster | Hit rate | Log loss |
|---|---|---|
| Ratings model (goals and shots on target) | 52.0% | 0.9881 |
| Average market odds without margin | 52.8% | 0.9750 |

Betting where the ratings model saw at least 5% value lost 10.2% (±3.2). The model got no weight when blended with the odds.

- **Margin removal:** the power method beat proportional scaling (log loss 0.97556 vs 0.97600 on test).
- **Goals from 1X2:** correlation -0.05 was picked on the older seasons. Over 2.5 log loss on a test sample of 2 067 matches: 0.6767, against 0.6750 for the over/under market and 0.6909 for the base rate.

The study data (football-data.co.uk) is for private individuals and excludes automated scraping and AI training products. It is not used or shipped by the app.

## Phase 1: match centre and arena

- **`/forecasts`**: match centre (1X2, over 2.5, both score, top scores, own forecast), arena and results.
- **Forecasters:** Market (Betclic odds without margin), Ratings (goals only, abstains under 8 matches per team), Random (reproducible control) and Mine.
- **Fair comparison:** every forecast stores the odds of its own moment and is compared with the market at that moment. Automatic forecasts never change. Mine can change until kickoff.
- **Arena:** log loss gap to the market with a 95% margin, paper bets (1 unit when the edge is at least 5%) and value against the closing odds (last odds read within 90 minutes of kickoff). No verdict under 100 matches.
- **`ForecastWorker`**: every 30 minutes reads the Betclic page through the existing cache, stores forecasts and settles results.
- **Betclic refusal (2026-12-23):** the public page answered 403 to the app. It is not worked around: after a 403 the app waits 6 hours before asking again, and the matches come from Placard (hidden Edge, already in the app). The worker reads Placard every 3 hours, or when a known match starts within 35 minutes.
- **Results:** football-data.org with a free key (`Sources:FootballData:ApiKey`), 8 leagues, one request every 7 seconds. Paired only on kickoff (10 min) plus both team names. Without a key, results are typed in.
- A betting pause or a reached limit hides the pages, like `/odds`.

## Phase 2: news forecaster and value radar

- **News forecaster:** the local LLM (the arena's Ollama model) only extracts who is out, doubtful or back from RSS headlines (Record, Maisfutebol, RTP, BBC). It gives no probabilities.
  - An earlier version let the model choose the shift. On real headlines it used old results as news and contradicted itself, so that was dropped.
  - Code checks that the player and the team are written in the quoted headline, and then applies a fixed shift to the market: 3 points for a key player, 1.5 for others, half when doubtful or back, 8 at most. **These sizes are assumptions**; the arena measures whether they help.
  - Suspensions only count when the headline names both teams. Without team news it does not forecast.
  - At most 4 matches per cycle, within 12 hours of kickoff.
- **Value radar:** compares Betclic and Placard prices (read within 60 minutes) with a fair price from The Odds API: Pinnacle without margin, or the median of at least 5 books. Shows edges between 3% and 15% on odds up to 8, and settles each signal on paper.
  - Free plan of 500 credits a month: at most 16 requests a day, 6 hours between reads of a league, only leagues with matches in the next 24 hours, 10 credits in reserve.
  - The Odds API and football-data.org were only tested with simulated answers until real keys exist.
- The Guardian feed answered 403 to the app and was left out.

## Phase 3: probabilities from match statistics (2026-12-24)

Ricardo's "big idea": a probability for every bet on a match (goals, shots, shots on target, corners, offsides, fouls, cards), for the match and for each team, from the statistics of past matches.

- **Source:** BSD (sports.bzzoiro.com), free token in `Sources:MatchStats:ApiKey`, 7 500 requests a day. Its licence (v4.0) allows storing and modelling, not redistributing raw data. Eight big matches agreed with every figure ESPN published.
- **`MatchStatsFeed` / `MatchStatsWorker`:** every 30 minutes; six leagues, current season plus five; one request per match, at most 1 000 per cycle, stops with 500 requests left for the day. The whole history takes about two days, Liga Portugal first.
- **Data rules:** offsides missing for both teams are read as none (no match in the source ever shows 0-0); zero fouls for both teams means no data; playoffs and extra time stay out of the model.
- **Model (`StatModel`):** league average x attack of one team x defence of the other. Recent matches weigh more, and teams with little history are pulled to the average. Referee factor for fouls and cards. Counts follow a negative binomial.
- **Test:** parameters picked up to 2021/22 on the Portuguese league. Every match is predicted from earlier ones only, and compared with how often each line happened in the league. On 1 315 later matches, with the five seasons the app loads, the error fell by:

| Statistic | Team lines | Match totals |
|---|---|---|
| Goals | 9.9% (±1.5) | 1.6% (±1.1) |
| Shots | 16.9% (±2.1) | 2.5% (±2.0) |
| Shots on target | 12.8% (±1.9) | 2.2% (±1.4) |
| Corners | 9.3% (±1.3) | 1.2% (±1.1) |
| Offsides | 4.6% (±1.1) | 3.5% (±1.5) |
| Fouls | 6.1% (±1.1) | 8.4% (±1.7) |
| Cards | 2.3% (±0.7) | 2.1% (±1.1) |

- **Other leagues** use the same parameters, so the app's own test is new evidence for them. A league shows after 300 tested matches, and each market says whether it passed.
- **Not proven:** beating the league average is not beating the bookmaker. BSD has no odds for corners, shots or cards, so the user types the odd and the paper bets measure it.
- **`/forecasts/match/{id}`:** lines with fair odds, the averages behind them, and a calculator. Paper bets lock at kickoff and settle themselves.
- **Results per bet:** forecasts are stored within 24 hours of kickoff (the app must be open then). After the match the same page shows each stored line, its probability and whether it happened. The arena compares said and actual frequencies, for the historical test and for live matches.

## Not built

Totobola optimiser, other sports.