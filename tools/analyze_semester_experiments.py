"""Summarize seed-paired contrasts, ranking sensitivity and the separate FL workload."""
import argparse
import csv
import json
import itertools
import math
from pathlib import Path

import matplotlib.pyplot as plt
from matplotlib.ticker import ScalarFormatter
import numpy as np
from scipy.stats import t

parser = argparse.ArgumentParser()
parser.add_argument('--root', type=Path, default=Path('src/Consensus.Web/wwwroot/experiments'))
opts = parser.parse_args()
root = opts.root
out = root / 'analysis'
out.mkdir(exist_ok=True)
protocols = ['PoW', 'PoS', 'DPoS', 'PBFT', 'PoET']
colors = ['#9c431c', '#287052', '#664b92', '#185d90', '#75621a']
levels = {'S2': [5, 10, 25, 50], 'S3': [50, 200, 500, 1000], 'S6': [5, 50, 200]}
factor = {'S2': 'NodeCount', 'S3': 'LatencyMs', 'S6': 'TxPerBlock'}
labels = {'S2': 'Number of nodes', 'S3': 'Nominal link latency (ms)', 'S6': 'Target transactions per block'}
data = {}
raw = {}
for i in range(1,8):
    suite = f'S{i}'
    rows = json.loads((root / suite / 'runs.json').read_text())
    raw[suite] = rows
    for row in rows:
        short = row['runId'].split('-')[1]
        config = row['configuration']['effective']
        level = config[factor[suite]] if suite in factor else config['ByzantineCount']
        data.setdefault((suite, short, level), {})[row['seed']] = row['metrics']
    expected = {1:150,2:600,3:600,4:630,5:150,6:450,7:45}[i]
    assert len({(r['runId'],r['seed']) for r in rows}) == len(rows) == expected

def vals(suite, short, x, metric):
    return np.array([m[metric] for _,m in sorted(data[suite,short,x].items()) if metric in m])

def interval(a):
    mean = float(np.mean(a)); delta = float(t.ppf(.975,len(a)-1)*np.std(a,ddof=1)/math.sqrt(len(a)))
    return mean,mean-delta,mean+delta

def write_csv(name, rows):
    with (out/name).open('w', newline='') as f:
        w = csv.DictWriter(f,fieldnames=list(rows[0])); w.writeheader(); w.writerows(rows)

metrics={'roundStartToSettlementP95Ms':'Round start to settlement (ms)¹','throughputTps':'Canonical throughput (tx/s)',
         'messagesPerBlock':'Messages per canonical block','leaderGini':'Proposer Gini (all nodes)'}
contrasts=[]
plt.rcParams.update({'font.size':10,'axes.spines.top':False,'axes.spines.right':False,'figure.dpi':150})
for suite, xs in levels.items():
    chosen={'S2':['messagesPerBlock','leaderGini'],'S3':['roundStartToSettlementP95Ms','throughputTps'],'S6':['throughputTps','roundStartToSettlementP95Ms']}[suite]
    fig,axes=plt.subplots(1,2,figsize=(9,4.1),layout='constrained')
    for short,col in zip(protocols,colors):
        for key in metrics:
            a=data[suite,short,xs[0]]; b=data[suite,short,xs[-1]]
            common=sorted(a.keys() & b.keys()); diff=np.array([b[k][key]-a[k][key] for k in common if key in a[k] and key in b[k]])
            if len(diff)>1:
                mean,lo,hi=interval(diff)
                contrasts.append(dict(suite=suite,protocol=short,metric=key,low=xs[0],high=xs[-1],n=len(diff),difference=mean,ci95Low=lo,ci95High=hi))
        for ax,key in zip(axes,chosen):
            means=[np.mean(vals(suite,short,x,key)) if len(vals(suite,short,x,key)) else np.nan for x in xs]
            ax.plot(range(len(xs)),means,'o-',label=short,color=col,ms=4)
            ax.set(xticks=range(len(xs)),xticklabels=xs,xlabel=labels[suite],ylabel=metrics[key].replace('¹',''))
            ax.grid(axis='y',alpha=.2)
            if key in ('roundStartToSettlementP95Ms','messagesPerBlock'): ax.set_yscale('log')
    axes[0].legend(fontsize=8,ncol=2)
    fig.savefig(root/suite/'comparison.png');plt.close(fig)
write_csv('paired-contrasts.csv',contrasts)
fig,ax=plt.subplots(figsize=(7,3.4),layout='constrained')
recovery=[]
for i,(short,col) in enumerate(zip(protocols,colors)):
    records=list(data['S5',short,0].values())
    assert all(m['partitionHealMs']>=m['partitionStartMs']+60000 for m in records)
    delays=vals('S5',short,0,'healToFirstSuccessfulRoundEndMs')/1000
    mean,lo,hi=interval(delays)
    ax.errorbar(mean,i,xerr=[[mean-lo],[hi-mean]],fmt='o',color=col,capsize=4)
    recovery.append(dict(protocol=short,observed=len(delays),isolatedRounds=sum(m['partitionRounds'] for m in records),successful=sum(m['partitionSuccessfulRounds'] for m in records),meanSeconds=mean,ci95Low=lo,ci95High=hi))
ax.set(yticks=range(5),yticklabels=protocols,xlabel='Healing to first successful round end (virtual seconds)');ax.grid(axis='x',alpha=.25)
fig.savefig(root/'S5/comparison.png');plt.close(fig)
write_csv('partition-recovery.csv',recovery)
# Reproduce the application's shared-axis min–max scoring. Evaluate untouched S2/S3 conditions.
axes=['throughputTps','finalityLagP95','successRate','messagesPerBlock']; presets={'ledger':[.35,.15,.20,.20], 'permissioned':[.15,.30,.30,.15]}
rank=[]
for suite in ['S1','S2','S3']:
    for x in levels.get(suite,[0]):
        values=np.array([[np.mean(vals(suite,p,x,k)) for k in axes] for p in protocols])
        for preset,base in presets.items():
            for omitted in [None,*protocols]:
                candidates=[i for i,p in enumerate(protocols) if p!=omitted]; v=values[candidates]; spread=np.ptp(v,axis=0)
                scaled=np.divide(v-v.min(axis=0),spread,out=np.ones_like(v),where=spread!=0)
                for col in [1,3]:
                    if spread[col]: scaled[:,col]=1-scaled[:,col]
                for variant,weights in [('base',np.array(base)),*[(k,np.array(base)*np.array([1.5 if i==j else 1 for i in range(4)])) for j,k in enumerate(axes)]]:
                    score=scaled@(weights/weights.sum()); winner=protocols[candidates[int(score.argmax())]]
                    rank.append(dict(suite=suite,level=x,preset=preset,omitted=omitted or '',weights=variant,winner=winner,score=float(score.max())))
write_csv('ranking-sensitivity.csv',rank)
fl=list(csv.DictReader((root/'FL/workload.csv').open()))
assert len(fl)==900 and len({(r['protocol'],r['seed'],r['round']) for r in fl})==900
for _, group in itertools.groupby(sorted(fl,key=lambda r:(r['seed'],r['round'])),key=lambda r:(r['seed'],r['round'])):
    group=list(group); assert len({r['modelSha256'] for r in group})==1 and len(group)==3
assert all(int(r['bytes'])==2621440 and float(r['totalWallMs'])>=float(r['localWorkMs']) for r in fl)
per_seed=[]
for (p,seed),g in itertools.groupby(sorted(fl,key=lambda r:(r['protocol'],r['seed'])),key=lambda r:(r['protocol'],r['seed'])):
    group=list(g); assert len(group)==20
    per_seed.append(dict(protocol=p,seed=int(seed),**{k:float(np.mean([float(r[k]) for r in group])) for k in ['simulationWaitMs','totalWallMs','localWorkMs','consensusComputeMs']},finalAccuracy=float(max(group,key=lambda r:int(r['round']))['accuracy'])))
write_csv('fl-seed-means.csv',per_seed)
fig,axs=plt.subplots(1,2,figsize=(8,3.4),layout='constrained')
for p in ['PoS','DPoS','PBFT']:
    rows=[r for r in per_seed if r['protocol']==p]
    axs[0].scatter([r['simulationWaitMs']/1000 for r in rows],[r['totalWallMs'] for r in rows],s=14,label=p,color=colors[protocols.index(p)])
    axs[1].scatter([p]*len(rows),[r['localWorkMs'] for r in rows],s=14,alpha=.5,color=colors[protocols.index(p)])
axs[0].set(xlabel='Virtual settlement wait (s)',ylabel='Total wall time (ms per FL round)');axs[0].legend(fontsize=8)
axs[1].set(ylabel='Training, transfer and FedAvg (ms)',xlabel='Consensus model')
for ax in axs: ax.grid(axis='y',alpha=.2)
fig.savefig(root/'FL/comparison.png');plt.close(fig)
print('Verified',sum(map(len,raw.values())),'model records and',len(fl),'timed FL rounds.')

# Recover the sum of squared canonical win counts from the all-node population variance.
# Restricting the same sum to nodes with wins preserves every nonzero contribution.
fairness = []
for n in levels['S2']:
    paired = {}
    for protocol in ['PoS', 'DPoS']:
        rows = data['S2', protocol, n]
        paired[protocol] = {}
        for seed, m in rows.items():
            wins, active = m['blocks'], m['activeProposers']
            sum_squares = n * (m['proposerCountVarianceAllNodes'] + (wins / n) ** 2)
            active_var = max(0., sum_squares / active - (wins / active) ** 2)
            paired[protocol][seed] = [m['proposerCountVarianceAllNodes'], active_var, active]
    for i, metric in enumerate(['allNodeVariance', 'activeProposerVariance', 'activeProposers']):
        seeds = sorted(paired['PoS'].keys() & paired['DPoS'].keys())
        a = np.array([paired['DPoS'][s][i] for s in seeds])
        b = np.array([paired['PoS'][s][i] for s in seeds])
        delta, lo, hi = interval(a-b)
        fairness.append(dict(nodes=n, metric=metric, dposMean=a.mean(), posMean=b.mean(),
                             difference=delta, ci95Low=lo, ci95High=hi))
write_csv('proposer-fairness.csv', fairness)

# Resample complete seed blocks so each draw retains all three protocols.
groups = [[r for r in per_seed if r['seed'] == seed] for seed in sorted({r['seed'] for r in per_seed})]
def association(blocks):
    records = [r for group in blocks for r in group]
    return np.corrcoef([r['simulationWaitMs'] for r in records], [r['totalWallMs'] for r in records])[0, 1]
rng = np.random.default_rng(20261127)
draws = [association([groups[i] for i in rng.integers(len(groups), size=len(groups))]) for _ in range(5000)]
lo, hi = np.percentile(draws, [2.5, 97.5])
write_csv('fl-association.csv', [dict(seeds=len(groups), seedProtocolMeans=len(per_seed),
                                      pearsonR=association(groups), bootstrap95Low=lo, bootstrap95High=hi)])
