#!/usr/bin/env bash
set -euo pipefail
root="$(cd "$(dirname "$0")/.." && pwd -P)"
out="${EVIDENCE_OUT:-$root/src/Consensus.Web/wwwroot/experiments}"
dotnet build "$root/tools/Consensus.Bench" -c Release --nologo -v q
for suite in S2 S3 S1 S4 S5 S6 S7; do
    files=("$root/docs/experiments/$suite"-*.json)
    override="REPS_$suite"
    args=()
    if [[ -n "${!override:-}" ]]; then args+=(--reps "${!override}"); fi
    dotnet "$root/tools/Consensus.Bench/bin/Release/net10.0/Consensus.Bench.dll" suite \
        --file "${files[0]}" --out "$out/$suite" ${args[@]+"${args[@]}"}
done
dotnet "$root/tools/Consensus.Bench/bin/Release/net10.0/Consensus.Bench.dll" federated "$out/FL"
