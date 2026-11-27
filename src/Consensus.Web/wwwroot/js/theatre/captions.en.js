// Caption templates. Keys are tried most-specific first:
// "<protocol>.<kind>.<variant>", "<protocol>.<kind>", "<kind>.<variant>", "<kind>".
// Placeholders: {n} actor, {to} receiver, {b} block, {d.x} event data, {proto.x} header
// protocol info, {pol.x} live policy, {share} actor's hash/stake share, {round}.

export default {
  RoundStart: { text: 'Round {round} begins.' },
  Note: { text: '{d.text}' },
  FaultApplied: {
    text: 'Fault injected: {fault}.',
    why: 'Faults change the network for this and later rounds. Watch how the protocol reacts.'
  },
  FaultCleared: { text: 'Fault cleared: {fault}.', why: 'The network is back to normal; see how quickly the protocol recovers.' },
  PolicyChanged: {
    text: 'Policy changed: {d.key} {d.from} → {d.to}.',
    why: 'Parameters apply from the next round, so you can compare behaviour before and after.'
  },
  SafetyViolation: {
    text: 'Safety violation: final block {d.a} was reverted!',
    why: 'This protocol promised that block could never change. The fault exceeded what it was designed to tolerate.'
  },
  MsgDrop: { text: 'A message from {to} to {n} was lost.' },

  // Shown, muted, while nothing new is happening.
  'PBFT.Idle': { text: 'Waiting for the next batch of transactions.' },
  'PBFT.Idle.stalled': { text: 'Stalled: no block can commit, so the replicas wait for their view timers.' },
  'PoW.Idle': { text: 'Mining: every node keeps hashing until one finds a valid block.' },
  'PoS.Idle': { text: 'Validators wait for the next slot.' },
  'DPoS.Idle': { text: 'Witnesses wait for the next turn.' },
  'PoET.Idle': { text: 'Every node waits out its random timer; the first to finish proposes.' },

  'PBFT.LeaderElected': {
    text: 'View {d.view}: {n} is the primary and will propose the next block.',
    why: 'In PBFT the primary is fixed by the view number (view mod n). It changes only when replicas vote for a view change.'
  },
  'PBFT.BlockFound': {
    text: '{n} proposes block #{d.h} ({d.tx} transactions) and sends PRE-PREPARE to every replica.',
    why: 'PRE-PREPARE gives the block a sequence number in this view. A backup accepts it only if it has not accepted a different block for the same slot.'
  },
  'PBFT.BlockFound.carried': {
    text: 'New primary {n} re-proposes block #{d.h}, carried over from the previous view.',
    why: 'Replicas reported this block as prepared in their VIEW-CHANGE messages, so the new view must finish it rather than invent a different one.'
  },
  'PBFT.Phase.prepare': {
    text: 'Backups that accepted the proposal broadcast PREPARE to all replicas.',
    why: 'A replica needs 2f = {proto.prepareQuorum} matching PREPAREs from backups to be sure enough replicas saw the same proposal.'
  },
  'PBFT.Prepared': {
    text: '{n} is prepared: {d.have} matching PREPAREs (needs 2f = {d.need}).',
    why: 'Any two prepared quorums overlap in at least one honest replica, so no two different blocks can be prepared for the same slot.'
  },
  'PBFT.Phase.commit': {
    text: 'Prepared replicas broadcast COMMIT.',
    why: 'COMMIT says "I know a quorum prepared this block". 2f + 1 = {proto.commitQuorum} COMMITs make it survive any view change.'
  },
  'PBFT.Commit': {
    text: '{n} commits {b}: {d.have} COMMITs (needs 2f + 1 = {d.need}).',
    why: 'With n = 3f + 1 replicas, 2f + 1 votes always include f + 1 honest ones, so the decision cannot be undone.'
  },
  'PBFT.Finalized': {
    text: 'Block #{d.h} is final: {d.rule}.',
    why: 'PBFT finality is immediate and deterministic: no confirmations, no forks.'
  },
  'PBFT.TimerFire': {
    text: "{n}'s view timer ran out before a decision.",
    why: 'Each backup runs a timer while it waits. A crashed, silent or two-faced primary lets the timer expire.'
  },
  'PBFT.ViewChange': {
    text: '{n} votes to replace the primary: view {d.from} → {d.to}.',
    why: 'VIEW-CHANGE carries what the replica had prepared, so nothing that might have committed is lost.'
  },
  'PBFT.Phase.view-change': {
    text: 'Replicas broadcast VIEW-CHANGE messages.',
    why: 'The next primary needs 2f + 1 of them before it may start the new view.'
  },
  'PBFT.NewView': {
    text: '{n} collected {d.votes} VIEW-CHANGE votes (needs {d.need}) and starts view {d.view} as primary.',
    why: 'NEW-VIEW proves a quorum agreed to move on, then the normal three phases restart under the new primary.'
  },
  'PBFT.Equivocation': {
    text: 'Byzantine primary {n} sends two different blocks to different backups.',
    why: 'Neither block can collect 2f matching PREPAREs, so honest replicas time out and replace the primary. Safety holds.'
  },

  'PoW.BlockFound': {
    text: '{n} found block #{d.h}: its hash starts with {d.zeros} zeros (nonce {d.nonce}).',
    why: 'Mining is a lottery weighted by hash power. Each attempt has a tiny chance of a hash below the target; {n} holds {share} of the hash power.'
  },
  'PoW.BlockFound.private': {
    text: 'The attacker {n} secretly mines #{d.h} on its private chain ({d.lead} ahead).',
    why: 'The attacker withholds its blocks. If its chain gets longer than the public one, releasing it rewrites recent history.'
  },
  'PoW.Phase.block': {
    text: 'The block spreads across the network hop by hop.',
    why: 'Until the block reaches a node, that node keeps mining on the old tip. That delay is why forks happen.'
  },
  'PoW.Fork': {
    text: 'Fork at #{d.h}: two miners found competing blocks on the same parent.',
    why: 'Both blocks are valid. Each node keeps the one it saw first until one branch grows longer.'
  },
  'PoW.Reorg': {
    text: 'Reorganisation: a longer branch replaces {d.depth} block(s).',
    why: 'Nakamoto consensus always follows the longest chain. Transactions in the dropped blocks return to the mempool.'
  },
  'PoW.Reorg.settled': {
    text: 'Reorganisation reverts {d.depth} block(s), including ones already settled!',
    why: 'PoW finality is only probabilistic. A miner with enough hash power can outpace the honest chain.'
  },
  'PoW.Orphan': {
    text: 'Block {b} at #{d.h} is orphaned: it lost the race.',
    why: 'The work spent on an orphan earns nothing. Slower networks create more orphans.'
  },
  'PoW.Finalized': {
    text: 'Block #{d.h} has {d.rule} and is considered settled.',
    why: 'Each block on top makes reversal exponentially less likely, but never impossible.'
  },
  'PoW.PrivateRelease': {
    text: 'The attacker releases {d.blocks} hidden blocks; its chain is {d.lead} longer!',
    why: 'Honest nodes switch to the longest chain, reverting blocks that already had {d.honestDepth} confirmations: a double spend.'
  },

  'PoS.LeaderElected': {
    text: 'Slot {d.slot}: {n} is drawn to propose (it holds {share} of the stake).',
    why: 'The chance of being chosen is proportional to stake. No energy is spent; the draw uses shared randomness.'
  },
  'PoS.BlockFound': {
    text: '{n} proposes block #{d.h} for slot {d.slot}.',
    why: 'Validators check the block and attest to it with their stake as collateral.'
  },
  'PoS.Phase.block': { text: 'The proposal reaches the validators.' },
  'PoS.Phase.attest': {
    text: 'Validators attest: each vote is weighted by stake.',
    why: 'Attestations from validators with ≥ 2/3 of the stake justify the block.'
  },
  'PoS.QuorumReached': {
    text: '{share2} of the stake attested to {b} (needs {needPct}).',
    why: 'Two-thirds of the stake would have to collude to justify a conflicting block, and doing so is punishable.'
  },
  'PoS.Checkpoint': {
    text: 'Epoch {d.epoch} justified with {participation} participation.',
    why: 'Casper FFG: two consecutive justified epochs make the earlier one final.'
  },
  'PoS.Finalized': {
    text: 'Block #{d.h} is final (epoch {d.epoch}): {d.rule}.',
    why: 'Reverting it would require validators holding 1/3 of the stake to break the rules and be slashed.'
  },
  'PoS.Equivocation': {
    text: '{n} signs two different blocks for slot {d.slot}.',
    why: 'Signing two blocks for one slot is provable misbehaviour: anyone holding both signatures can report it.'
  },
  'PoS.Slash': {
    text: '{n} is slashed: {d.burned} stake burned, reported by {reporter}.',
    why: 'Stake is collateral. Breaking the rules destroys part of it, which makes attacks expensive.'
  },
  'PoS.Orphan': { text: 'Block {b} at #{d.h} is discarded.', why: 'Only one block per slot can become canonical.' },
  'PoS.Reward': {
    text: 'Rewards paid: proposer {d.proposer}, attesters {d.attesters}.',
    why: 'Honest participation earns stake, so validators that stay online gain influence.'
  },
  'PoS.SlotMissed': { text: 'Slot {d.slot} is empty: the proposer was offline.' },

  'DPoS.Election': {
    text: 'Election: stake-weighted votes choose {witnessCount} witnesses.',
    why: 'Token holders vote for producers. Only the top {proto.k} by votes produce blocks; the rest are standby candidates.'
  },
  'DPoS.Election.changed': {
    text: 'Election: {removedNames} voted out, {addedNames} voted in.',
    why: 'Each voter backs the producers it prefers, weighted by how reliably they produced. A witness that skips its turns loses votes and is replaced.'
  },
  'DPoS.LeaderElected': {
    text: 'Turn {turn} of {d.of}: witness {n} produces the next block.',
    why: 'Witnesses take turns in a fixed schedule, so blocks arrive at a steady rate without a lottery.'
  },
  'DPoS.BlockFound': { text: 'Witness {n} produces block #{d.h}.', why: 'Other nodes accept it because it is this witness\'s scheduled turn.' },
  'DPoS.Phase.vote': {
    text: 'Stake holders cast their votes for producers.',
    why: 'Each vote is weighted by the voter\'s stake.'
  },
  'DPoS.Phase.block': { text: 'The block is broadcast to the network.' },
  'DPoS.SlotMissed': {
    text: 'Witness {n} missed its turn; its reliability falls to {reliability}.',
    why: 'Missed slots leave a gap in the chain. Voters can remove unreliable witnesses at the next election.'
  },
  'DPoS.Finalized': {
    text: 'Block #{d.h} is irreversible: {d.rule}.',
    why: 'Once ⌊2K/3⌋ + 1 witnesses have built on a block, a majority of producers would have to collude to revert it.'
  },
  'DPoS.Equivocation': {
    text: 'Witness {n} signs two blocks for one turn.',
    why: 'Double-signing is detectable; the witness loses votes and is voted out.'
  },

  'PoET.RoundStart': {
    text: 'Round {round}: every validator draws a random wait from its trusted hardware.',
    why: 'The waits are random and certified by the hardware, so the shortest one is a fair lottery that costs no computation.'
  },
  'PoET.TimerFire': {
    text: "{n}'s wait timer expires first.",
    why: 'Each validator waits a random time drawn by its trusted hardware. The shortest wait wins the right to propose.'
  },
  'PoET.BlockFound': {
    text: '{n} publishes block #{d.h} with its wait certificate.',
    why: 'The certificate proves the hardware made it wait. Others verify it before accepting the block.'
  },
  'PoET.Phase.block': { text: 'The block spreads; every validator restarts its timer on the new head.' },
  'PoET.Flagged': {
    text: '{n} wins too often (z = {d.z} > {d.zMax}): its claims are rejected.',
    why: 'A z-test compares each validator\'s wins with its fair share. Winning far more often suggests a compromised timer.'
  },
  'PoET.Fork': { text: 'Fork at #{d.h}: two timers expired almost together.', why: 'The block that reaches more validators first usually wins.' },
  'PoET.Reorg': { text: 'Reorganisation: {d.depth} block(s) replaced by a longer branch.' },
  'PoET.Orphan': { text: 'Block {b} at #{d.h} is orphaned.' },
  'PoET.Finalized': { text: 'Block #{d.h} has {d.rule} and is settled.', why: 'Like PoW, PoET finality is probabilistic.' }
};
