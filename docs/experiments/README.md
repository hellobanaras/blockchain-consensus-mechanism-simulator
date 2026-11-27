# Reproducing the Semester IV experiments

Use a .NET 10 SDK and Bash. The runner first executes scaling and link latency, then the baseline, fault, partition, payload and cadence suites. It also runs an independent synthetic FedAvg workload on loopback TCP.

```sh
export EVIDENCE_OUT="$(mktemp -d)"
bash scripts/run-experiments.sh
python3 -m venv /tmp/consensus-plots
/tmp/consensus-plots/bin/pip install -r tools/experiment-requirements.txt
/tmp/consensus-plots/bin/python tools/analyze_semester_experiments.py --root "$EVIDENCE_OUT"
```

The plotting script validates the published design, which uses 30 repetitions in S1–S6 and 15 in S7. To explore a smaller matrix, the runner accepts REPS_S1 through REPS_S7 overrides. The selection of explicit runs and existing policy names determines what executes. Each model suite saves its suite definition, CSV and JSON run records, statistics, summary, manifest and environment. Compare trace hashes and effective settings before interpreting means. Environment timestamps differ between executions.

The development demo reads the bundled data in Performance Baselines. Suitability uses shared measured axes from S1 or S7. Its sensitivity CSV includes S2 and S3 conditions, changes to individual weights and changes to the candidate set. The FL folder contains independent workload measurements. The analysis folder includes paired contrasts, proposer-population comparisons, partition recovery and seed-level workload statistics.
