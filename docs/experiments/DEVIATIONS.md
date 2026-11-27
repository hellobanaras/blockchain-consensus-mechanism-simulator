# Semester IV evidence and limits

| Suite | Design | Runs | Verified observation |
|---|---|---:|---|
| S1 | Five models at ten nodes | 150 | PBFT common-origin mean per-seed p95 is 158.87 ms. PoW is 36.71 virtual seconds. |
| S2 | Five models at 5, 10, 25 and 50 nodes | 600 | PBFT messages per canonical block rise from 40 to 4,900. At fifty nodes, DPoS has lower variance among active proposers and higher variance across all nodes than PoS. |
| S3 | Five models at 50, 200, 500 and 1,000 ms nominal latency | 600 | PBFT paired mean endpoint increase is 2,965 ms, with a 95% interval of 2,909–3,021 ms. |
| S4 | Five models at 0–3 faulty nodes plus PBFT at four silent nodes | 630 | Ten-node PBFT commits through three silent replicas. Four prevent a seven-vote quorum in every seed. |
| S5 | Five models, 4:6 partition and heal | 150 | PBFT has zero successful rounds out of 120 pooled during the split. Each seed completes a successful round five virtual seconds after healing. |
| S6 | Five models at 5, 50 and 200 target transactions per block | 450 | PBFT rises from 1.00 to 39.99 model transactions per virtual second. The synthetic accounting model does not implement a saturation queue. |
| S7 | Three protocols, consensus cadence only | 45 | A separate workload measures training, transfer, FedAvg and a next-height settlement barrier. |

Two independent full executions matched byte-for-byte on runs.csv, runs.json, statistics.csv, summary.csv, manifest.json and suite.json in all seven suites. The workload's 900 records matched both repeats on seed, protocol, round, bytes, model digest, accuracy, target height and virtual settlement. Measured wall times vary. Pearson correlations over 45 workload means were 0.349 in the retained sample and 0.368 and 0.309 in the two reruns.

Each suite requests a 600-second duration converted to 120 nominal rounds. Each run uses actual virtual elapsed time for throughput and includes initialization. Settlement requires an observed finalized canonical block. Missing settlement values stay absent. Common-origin delay starts at the originating round's beginning. Means of per-run p95 values and seed-paired endpoint contrasts have different estimands. The S5 recovery endpoint is the first successful round end after healing. Local progress can coexist with divergent heads.

The workload uses serial logical clients, synthetic data, padded real TCP traffic on one host and unpaced consensus execution. PoW resource figures are modeled. Physical energy, wide-area capacity, externally validated recommendation quality and human learning outcomes require independent measurements. Atomic database writes prevent a partially stored round, but a failed transaction can still leave a missing round in an otherwise continuing live session.
