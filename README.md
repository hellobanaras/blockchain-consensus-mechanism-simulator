# Consensus Lab

An interactive blockchain classroom built with Blazor Server, a deterministic discrete-event
simulation engine, PostgreSQL and a JavaScript/SVG theatre. Learn the ideas, make a prediction,
run an experiment, and explain what the trace shows.

**Implemented models:** Proof of Work (PoW), Proof of Stake (PoS), Delegated Proof of Stake
(DPoS), Practical Byzantine Fault Tolerance (PBFT) and Proof of Elapsed Time (PoET).
These are educational models with explicit assumptions, not production blockchain clients.

## Run the walkthrough

Prerequisites: Docker Desktop / Docker Engine with Compose. From this repository:

```sh
docker compose up -d --build --wait
docker compose ps
```

| Surface | Address |
|---|---|
| Study guide | http://localhost:8080/learn/study |
| Guided labs | http://localhost:8080/labs |
| Protocol comparison | http://localhost:8080/compare |
| Live simulations | http://localhost:8080/simulations |
| Recorded benchmark evidence | http://localhost:8080/performance-baselines |
| Evidence and suitability | http://localhost:8080/suitability |
| Learning evaluation | http://localhost:8080/learn/evaluate |
| Read API documentation | http://localhost:5101/swagger |
| Readiness | http://localhost:8080/health and http://localhost:5101/health |

On a fresh local database, the example account is `admin@consensus-lab.dev` / `LocalTeaching2026!`.
Set DEMO_ADMIN_PASSWORD before the first launch to choose a different seed password. Set QA_PASSWORD when browser checks use an existing account.
Visitors can browse runs, replays and benchmarks without signing in. Registration creates a read-only Viewer. An administrator can use **Simulation approvals** to approve an existing account as a Reviewer. After signing in again, that reviewer can start, stop and steer shared runs with the same simulation controls as an Operator.
Compose binds published ports to loopback because the bundled credentials and read API are
for local teaching. PostgreSQL uses a persistent named volume on host port 5433.

The web/API health checks require a reachable database with migrations applied. A listening
port alone is not considered ready. If port 8080 or 5101 is occupied by a local `dotnet run`,
stop that simulator instance before starting Compose. Do not remove the database volume.

```sh
docker compose logs --tail 100 web api
docker compose stop        # stop while preserving recordings and accounts
```

## A complete teaching path

1. **Study** (`/learn/study`): eight modules covering foundations, the five protocols,
   attacks/finality and protocol choice. Plain explanations, worked examples, everyday
   stories, accessible conceptual motion, source links and 40 original exam/viva MCQs.
   Each answer review identifies the correct option and explains every alternative.
2. **Observe**: the five `/learn/{protocol}` pages use real deterministic engine traces.
   Chapter controls jump to the relevant event. Captions explain what the nodes and ledger do.
3. **Experiment**: the hash-chain lab and guided protocol labs combine predictions, actions,
   checkpoints and explanations. The playground configures models and launches live runs.
4. **Compare**: observe two to five protocols on one network-time clock, including healthy,
   delayed, offline and partition scenarios. Metrics follow the playhead.
5. **Inspect evidence**: recorded node configurations, block explorer filters, measured run
   analytics and downloadable benchmark provenance make the demonstration auditable.
6. **Reflect**: persistent local pre/post assessment and a completed-attempt CSV. Adapted
   usability questions use the reverse-scored SUS method, clearly labelled SUS-style.
   They do not constitute a validated learning study.

For a 90-minute class and a short submission walkthrough, see
[the instructor guide](docs/teaching/INSTRUCTOR_GUIDE.md).

## What the simulation means

- Animation is driven by protocol events, snapshots and message flights. It can be paused,
  stepped, slowed and replayed. Live viewers share the engine's paced clock; pausing a replay
  does not pause an unrelated live run.
- Displayed latencies and throughput describe **virtual network time**. Auto-pacing changes
  teaching speed, not measured simulated durations. Frame rate is a separate UI measurement.
- PoW uses sampled mining times; the hash-chain lab separately performs real SHA-256 nonce
  search. Confirmation depth is a risk convention, not unconditional finality.
- PoS and DPoS are simplified stake/election/slot models, not full Ethereum or other client
  implementations. Their assumptions and fault behavior are documented in the lessons.
- PBFT models authenticated replicas, quorum phases and view changes. Its fault bound depends
  on membership and assumptions; a quorum may contain Byzantine voters.
- PoET models timers and statistical detection; it does not execute or attest an SGX enclave.
- Seeded runs are repeatable within the same implementation/configuration. Different protocols
  consume randomness differently, so equal seeds do not imply identical random events.
- S7 currently records consensus cadence for an FL-labelled workload. It does not measure
  model training, FedAvg, accuracy, model-update transfer or independent FL coordination time.
  Suitability does not treat that proxy as an FL coordination measurement.

## Architecture

| Project | Responsibility |
|---|---|
| `Consensus.Core` | Discrete-event engine, protocol models, typed traces, teaching data, metrics and assessment rules |
| `Consensus.Web` | Blazor UI, singleton live runtime, persistence writes, SignalR, trace endpoints and JS theatre |
| `Consensus.Api` | Database-backed read APIs and exports; no competing live runtime |
| `Consensus.Data` | EF Core, migrations and repository implementations |
| `Consensus.Core.Tests` | Determinism, protocol invariants, faults, teaching, metrics and evidence tests |
| `Consensus.Bench` | Repeatable virtual-time experiments and evidence export |
| `tools/theatre-qa` | Browser and renderer acceptance tests |

Stack: .NET 10, MudBlazor 7.16, SignalR, EF Core 10 and PostgreSQL 16.
Theatre rendering is native JS/SVG; charts use MudChart. Bootstrap utilities remain on older pages.

## Validate the current source

Use a .NET 10-compatible SDK, Node.js and installed Chrome:

```sh
dotnet test BlockchainConsensusSimulator.sln -c Release
docker compose config --quiet
docker compose up -d --build --wait
npm ci --prefix tools/theatre-qa
npm --prefix tools/theatre-qa run academy
```

`QA_BASE` overrides the default local web URL. Individual gates are available as npm scripts,
for example `npm --prefix tools/theatre-qa run study` or `run evaluation`.
Logs, screenshots and `academy-results.json` are written to `tools/theatre-qa/out/` (ignored).
The tests create clearly named demo runs in the local database.

Regenerate benchmark evidence with `bash scripts/run-experiments.sh`.
Published summaries and provenance live under `src/Consensus.Web/wwwroot/experiments/`.
Read [experiment deviations](docs/experiments/DEVIATIONS.md) before making research claims;
missing measurements are unavailable, not zero-cost evidence.

## Semester IV evidence

The seven model suites contain 2,625 runs across 89 configurations. A separate loopback workload includes 900 timed FedAvg rounds. Open Performance Baselines to inspect the results or reproduce the charts and confidence intervals using the experiment guide.

- [Experiment methods and reproduction](docs/experiments/README.md)
- [Verified findings and limitations](docs/experiments/DEVIATIONS.md)
- [Metric definitions](docs/METRICS_REFERENCE.md)
