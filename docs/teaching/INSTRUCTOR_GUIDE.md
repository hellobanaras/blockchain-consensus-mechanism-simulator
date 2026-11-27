# Teach blockchain consensus with Consensus Lab

## Prepare

1. Run `docker compose up -d --build --wait`; confirm all three services are healthy.
2. Open http://localhost:8080/learn/study. Sign in for live labs using the local demo account
   from README. The study guide, scripted traces, comparison and hash-chain lab are public.
3. Choose a readable zoom level. Every motion lesson has a text explanation. Reduced-motion
   settings preserve the content; theatre pause/step controls let students inspect each event.
4. Read the model-limit paragraph in each lesson. Production performance, protocol security
   guarantees and teaching animation speed are distinct quantities.

## A 15-minute submission walkthrough

| Time | Demonstrate | What the examiner should observe |
|---|---|---|
| 0–3 min | `/learn/study` → foundations → protocol module | A clear learning objective, story, worked explanation and controllable visual stages |
| 3–5 min | Answer an MCQ incorrectly, then inspect the answer review | Correct answer highlighted with text; reasoning for all options; misconception can be revisited |
| 5–7 min | `/learn/pow` → chapter controls | Trace-driven fork and orphan events, readable captions and changing ledger state |
| 7–10 min | `/labs/pbft-view-change` or a live PBFT simulation | Prediction → fault → lost progress → view change → recovery; pause and step available |
| 10–12 min | `/compare` → Network partition → Run | Same clock, different protocol behavior, measured table tied to the playhead |
| 12–14 min | `/suitability` | Dataset, assumptions, weights and missing-data coverage visible; no invented FL measurement |
| 14–15 min | `/learn/evaluate` and health status | Local progress restoration, valid completion/export workflow, healthy Docker stack |

## One class (about 90 minutes)

| Minutes | Activity | Route |
|---:|---|---|
| 0–8 | Pre-test, six concepts; do not show explanations yet | `/learn/evaluate` |
| 8–18 | Shared notebook story and hash-chain tamper exercise | `/learn/study`, `/labs/hash-chain` |
| 18–30 | PoW: predict a fork, inspect the competing branches and settlement | `/learn/pow`, `/labs/pow-forks` |
| 30–40 | PoS: weighted chance and penalties; distinguish selection from finality | `/learn/pos`, `/labs/pos-slashing` |
| 40–50 | PBFT: compute f and quorum; make the primary fail | `/learn/pbft`, `/labs/pbft-view-change` |
| 50–60 | DPoS election and PoET timer trust | `/learn/dpos`, `/learn/poet` |
| 60–72 | Choose Network partition in Compare; predict which systems pause or fork | `/compare` |
| 72–82 | Question practice; explain why each distractor is wrong | `/learn/study` |
| 82–90 | Return to saved evaluation, finish post-test/survey and export | `/learn/evaluate` |

## Classroom questions

- Can honest miners disagree temporarily? Which event resolves the branch choice?
- Does finding a valid hash prove everyone has accepted that block?
- With seven PBFT replicas, what are f and quorum? How many honest voters must a quorum contain?
- Why can a partition preserve safety by sacrificing progress?
- Does 25% stake guarantee exactly 25 wins in the next 100 slots?
- What remains unproven if a simulated PoET timer looks fair?
- Which measurements would you need before recommending a protocol for a real deployment?

## Live projector and student views

Create a live run in `/simulations` or launch one from `/playground`. Its URL contains a
simulation GUID. Use that **same GUID** in `/present/{id}` for projection and `/watch/{id}`
for a student's watch-only view. These are not scenario names; `/present` alone is not a route.

Live playback controls act on the shared simulation. Scripted Learn traces and completed
replays are local to each viewer. Pausing a Learn page does not control students' separate
Learn pages. Share the same live run when synchronized classroom viewing is needed.

For a shareable comparison, select the desired settings and press Run; copy the resulting
`/compare?setup=...` address. A `scenario` query parameter by itself does not configure the page.

## Evidence and evaluation

The study questions are original exam/viva practice, not a measured ranking of frequently
asked exam questions. No exam-board endorsement or observed learning gain is claimed.

The pre/post forms address the same six concepts using different prompts. Usability statements
are adapted, so the result is labelled **SUS-style**, not a validated standard SUS administration.
The scoring method is documented in the app and tested at known values. CSV contains a random
attempt id, question responses, version, scores and timestamp; it contains no name or student id.
The app does not upload evaluation responses. Export is an explicit learner action.

A human study still needs participant recruitment, an agreed protocol and interpretation of
actual observations. Repeated personal attempts or automated test exports are not student data.

Benchmark evidence uses seven virtual-time suites. The separate FedAvg workload measures training, update transmission, aggregation and a modeled settlement barrier. Read the assumptions in each manifest and the experiment deviations before interpreting a comparison.

## Rehearse

Use the browser checks described in the project README. The routes gate checks page rendering and interactions. The live lifecycle gate checks playback, reconnect, stop and persisted replay.
