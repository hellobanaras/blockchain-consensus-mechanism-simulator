namespace Consensus.Core.Simulation.Teaching;

public sealed record StudySource(string Title, string Url, string Scope);
public sealed record StudyStep(string Title, string Token, string Explanation);
public sealed record StudyQuestion(string Id, string ModuleId, string Level, string Prompt,
    IReadOnlyList<string> Options, int CorrectIndex, IReadOnlyList<string> Explanations);
public sealed record StudyModule(string Id, string Number, string Title, string ShortTitle, string Level,
    string Duration, string Summary, string Concept, string Story, string Example, string Formula,
    string Misconception, string Tradeoff, string Limits, string Prediction, string PredictionAnswer,
    string LabHref, string? ScenarioKey, IReadOnlyList<StudyStep> Steps, IReadOnlyList<StudySource> Sources);

public static class StudyGuide
{
    public const string Version = "2026-10-v1";
    public static IReadOnlyList<StudyModule> Modules { get; } =
    [
        new("foundations", "01", "From a shared notebook to a blockchain", "Foundations", "Start here", "12 min",
            "Understand hashes, signatures, transactions, and why agreeing on order is a separate problem.",
            "A blockchain records ordered batches of transactions. A hash is a fingerprint of data; a digital signature authorizes an action. Nodes check rules locally. Consensus helps honest nodes converge on an accepted history even when messages arrive at different times. Linking hashes makes edits detectable when checked; the consensus rules make competing histories costly or invalid.",
            "Three campus clubs share a notebook for festival expenses. Asha has one reimbursement voucher and sends it to two treasurers. Both see a valid signature, but paying both would spend the same voucher twice. They need an agreed ordering rule, not just more photocopies of the notebook.",
            "Block B stores H(A). Edit an expense in A and recompute H(A): B still points to the old fingerprint. Recomputing every later hash can repair the local links, but it does not persuade other nodes to accept that rewritten history. That is the job of consensus and validation.",
            "block hash = H(previous hash ∥ transactions ∥ header fields)",
            "A hash does not encrypt data, prove a real-world claim is true, or stop someone recomputing a local chain. Signatures do not by themselves decide which of two conflicting spends comes first.",
            "Replication improves independent verification but adds storage and coordination costs. A shared database can be simpler when one trusted operator is acceptable.",
            "The hash-chain lab demonstrates link integrity. Simulation transactions are teaching payloads, not real currency transfers or a full production transaction virtual machine.",
            "If Asha signs two payments spending the same voucher, can both signatures be valid?",
            "Yes. Signatures establish authorization. Validation against an agreed history determines which spend is eligible; the second conflicting spend is rejected.",
            "/labs/hash-chain", null,
            [new("Authorize", "Signed voucher", "Asha signs a payment. Peers can check who authorized it without receiving her private key."),
             new("Validate", "Pending transaction", "A node checks the payment's rules and current local state before considering it for inclusion."),
             new("Order", "Candidate block", "A protocol selects and agrees on an ordered batch. Other nodes still verify its contents."),
             new("Link", "Shared history", "The block references its parent. Later acceptance or finality follows the chosen protocol's rules.")],
            [new("Bitcoin developer guide: transactions", "https://developer.bitcoin.org/devguide/transactions.html", "Signatures, authorization and spending outputs"),
             new("Bitcoin developer guide: block chain", "https://developer.bitcoin.org/devguide/block_chain.html", "Hash links, validation and proof of work")]),
        new("pow", "02", "Proof of Work: effort buys a lottery ticket", "PoW", "Foundation", "14 min",
            "Follow a mining race, explain a temporary fork, and distinguish confirmation from certainty.",
            "Miners vary a block header and hash it until the result satisfies a target. Each attempt is a lottery ticket. More hash power gives more chances per second. A valid result is easy for peers to check. Bitcoin selects the valid chain with the greatest cumulative work, rather than simply counting blocks when difficulty differs.",
            "At a village fair, teams repeatedly draw numbers from identical sealed drums. A rare small number earns a chance to propose the next ledger page. Two distant teams can win before hearing about each other. Everyone must reconcile those competing pages after the news arrives.",
            "A miner with 20 of 100 equal-rate hash units has about a 20% chance of finding the next block in the idealized race. In ten rounds, it can still win zero times or several times. The expected count is two; it is not a schedule.",
            "P(next winner = i) ≈ hash rateᵢ / total hash rate",
            "PoW is not solving a useful algebra puzzle. A new block does not create instant irreversible finality, and a majority of miner names is not a majority of hash power.",
            "Open participation and costly Sybil influence come with ongoing computation and energy cost. Slow propagation relative to block intervals encourages temporary forks.",
            "The engine samples mining races and network events. It does not operate ASICs or measure electricity. A configured confirmation depth is a teaching settlement threshold, not Bitcoin's absolute finality guarantee.",
            "If two valid blocks extend the same parent, must one miner have cheated?",
            "No. Honest miners can find blocks before hearing about each other. Watch the fork, later extension, and reorganization events in the engine trace.",
            "/labs/pow-forks", "pow-basics",
            [new("Race", "Hash attempts", "Each miner independently tries hashes. The visual shares represent odds, not progress toward a guaranteed win."),
             new("Propose", "Valid target", "A miner finds a header below the target and broadcasts its candidate block."),
             new("Resolve", "Competing tips", "Peers may temporarily see different tips; cumulative work drives fork choice."),
             new("Confirm", "Deeper history", "More work builds above the payment. Reversal risk falls under the security assumptions.")],
            [new("Nakamoto: Bitcoin white paper, sections 4–6 and 11", "https://bitcoin.org/bitcoin.pdf", "Work-based agreement and probabilistic confirmation"),
             new("Bitcoin mining guide", "https://developer.bitcoin.org/devguide/mining.html", "Header hashing and mining workflow"),
             new("Bitcoin block header reference", "https://developer.bitcoin.org/reference/block_chain.html", "Numeric target and serialized header")]),
        new("pos", "03", "Proof of Stake: accountable participation", "PoS", "Foundation", "14 min",
            "Separate proposer selection, voting, checkpoint finality, and evidence-based penalties.",
            "Proof of Stake ties influence to committed stake instead of hash work. A proposer suggests a block; other validators check and attest. The detailed selection, fork-choice, and finality rules depend on the protocol. Ethereum combines LMD-GHOST fork choice with Casper FFG checkpoint finality. This lab uses a smaller teaching model of these ideas.",
            "Festival organizers put down refundable deposits to steward a shared budget. A weighted draw chooses today's recorder. Others independently check the record. Signing two incompatible records leaves evidence that can cost the signer part of the deposit. Being late is a different kind of failure from signing conflicting statements.",
            "With stakes 50, 30 and 20, the teaching lottery assigns probabilities 50%, 30%, and 20%. A randomly selected proposer cannot make an invalid payment valid. Other validators still check it, and a block proposal is distinct from a finalized checkpoint.",
            "P(proposer = i) = stakeᵢ / total active stake (teaching lottery)",
            "All PoS protocols do not share Ethereum's rules. Downtime is not automatically a slashable offense; Ethereum distinguishes ordinary penalties from provable double proposals and conflicting attestations.",
            "PoS avoids a competitive hash race but introduces stake concentration, key-management, penalty, and checkpoint trust considerations. Low energy use alone does not establish decentralization.",
            "The model compresses slots and epochs and uses configurable stake and slash amounts. It is not an Ethereum client, cryptographic randomness implementation, or an exact model of Ethereum economics.",
            "Can the largest staker be certain to propose every block?",
            "No. A weighted lottery gives a probability, not a guarantee. Separate proposer influence from the stake needed to form finality votes.",
            "/labs/pos-slashing", "pos-basics",
            [new("Select", "Stake-weighted draw", "A proposer is chosen according to the teaching model's stake distribution."),
             new("Attest", "Signed votes", "Validators check the block and attest to a view of the chain."),
             new("Account", "Equivocation proof", "Two incompatible signed proposals can provide evidence for a modeled slash."),
             new("Finalize", "Checkpoint votes", "Checkpoint voting gives stronger settlement once the model's finality conditions are met.")],
            [new("Ethereum: proof of stake", "https://ethereum.org/en/developers/docs/consensus-mechanisms/pos/", "Proposals, attestations and checkpoint finality"),
             new("Ethereum: rewards and penalties", "https://ethereum.org/en/developers/docs/consensus-mechanisms/pos/rewards-and-penalties/", "Slashing conditions versus inactivity penalties"),
             new("Ethereum: weak subjectivity", "https://ethereum.org/en/developers/docs/consensus-mechanisms/pos/weak-subjectivity/", "Trusted recent checkpoints and long-range history")]),
        new("dpos", "04", "Delegated Proof of Stake: elect, rotate, replace", "DPoS", "Intermediate", "12 min",
            "See how elected producers simplify coordination and introduce governance choices.",
            "In a DPoS design, token holders elect a smaller producer set. Producers take scheduled turns and the network applies its own validation and finality rules. An election decides who can produce; it is not itself proof that a particular payment is valid. BitShares calls its elected block producers witnesses.",
            "A cooperative has 200 members but elects seven clerks to maintain its ledger. The clerks rotate shifts. A missing clerk wastes a turn. Members can elect a replacement, but a wealthy voting bloc may dominate the election. Efficient bookkeeping and representative governance are separate goals.",
            "If three witnesses each produce ten blocks, their producer-only distribution is perfectly equal. If seven other candidates produced none, equality across all ten candidates is much lower. Always state whose opportunities the fairness metric describes.",
            "election → producer schedule → validation → protocol-specific finality",
            "Delegation is not one-person-one-vote, and a short block interval is not the same as finality latency. Delegating stake in a BFT chain does not make every such chain identical to a BitShares-style DPoS scheduler.",
            "A smaller committee can reduce coordination overhead. The price is concentration, voter participation requirements, possible vote buying, and dependence on timely governance responses.",
            "The engine models elections, rotation, missed slots and reliability-weighted re-election. Its election interval and irreversible-block rule are teaching choices, not universal DPoS rules.",
            "Does equal block production among elected witnesses prove the entire system is decentralized?",
            "No. It says nothing by itself about who owns the votes, who was excluded, or whether multiple witnesses share one operator.",
            "/labs/dpos-elections", "dpos-basics",
            [new("Elect", "Weighted ballots", "Token-weighted support selects a producer committee in the modeled election."),
             new("Rotate", "Scheduled slot", "The assigned witness has a turn; being scheduled does not remove block validation."),
             new("Observe", "Missed turn", "A missing producer leaves evidence of lost availability and reduced throughput."),
             new("Replace", "Next election", "Re-election can change the producer set when support changes.")],
            [new("BitShares: DPoS technology", "https://docs.bitshares.org/en/master/technology/dpos.html", "Elected witnesses and approval voting"),
             new("BitShares: delegated proof of stake consensus", "https://bitshares.org/delegated-proof-of-stake-consensus/", "Producer governance and voting design")]),
        new("pbft", "05", "PBFT: enough overlapping witnesses", "PBFT", "Intermediate", "16 min",
            "Derive 3f + 1, count matching commits, and explain safety during a stalled network.",
            "PBFT replicates an ordered state machine across a known membership. A primary proposes an order, replicas prepare it, and prepared replicas send commits. In the classic n = 3f + 1 configuration, 2f + 1 matching commits form a commit quorum. Safety tolerates at most f Byzantine replicas; progress additionally needs favorable eventual communication and an effective primary.",
            "Seven university offices certify one version of an exam register. Up to two may lie. Two groups of five offices must overlap in at least three offices, including an honest one. Honest offices following the protocol cannot certify conflicting committed histories. A slow or dishonest coordinator can be replaced through a view change.",
            "For n = 7, f = 2 and q = 5. Two size-five sets overlap in at least 5 + 5 − 7 = 3 members. With at most two Byzantine members, the overlap contains an honest member. A 4/3 partition cannot gather five commits on either side.",
            "n = 3f + 1; q = 2f + 1; minimum overlap = 2q − n = f + 1",
            "A quorum is not 2f + 1 known-honest nodes. Some votes may be Byzantine. Finality assumes the fault bound and protocol hold; safety and continued progress are different properties.",
            "Explicit commit decisions are useful for small known groups. All-to-all voting increases communication roughly quadratically, and partitions can halt progress rather than permit conflicting decisions.",
            "The theatre models proposal, prepare, commit, timers and view changes. It does not deploy independent machines or certify a production BFT implementation. For arithmetic here, use the exact 3f + 1 membership sizes.",
            "Seven replicas split into groups of four and three. Is stopping automatically a safety failure?",
            "No. Neither side reaches five matching commits. Progress stops, which is a liveness failure; avoiding conflicting commits preserves safety under the assumptions.",
            "/labs/pbft-view-change", "pbft-basics",
            [new("Propose", "Pre-prepare", "The primary proposes an ordered request for the current view and sequence."),
             new("Prepare", "Matching evidence", "Replicas exchange prepares and establish a prepared certificate for that request."),
             new("Commit", "2f + 1 commits", "A prepared replica commits locally after receiving the required matching commit evidence."),
             new("Recover", "View change", "On timeout, replicas carry safety evidence into selection of a new primary.")],
            [new("Castro and Liskov: Practical Byzantine Fault Tolerance", "https://pdos.csail.mit.edu/6.824/papers/castro-practicalbft.pdf", "Original protocol, quorum and view-change rules"),
             new("Lamport, Shostak and Pease: Byzantine Generals", "https://lamport.azurewebsites.net/pubs/byz.pdf", "Byzantine agreement assumptions and fault bounds")]),
        new("poet", "06", "Proof of Elapsed Time: who trusts the timer?", "PoET", "Intermediate", "12 min",
            "Explore a wait-time lottery and expose the hardware assumptions behind fairness.",
            "PoET chooses a proposer using randomized waits. In the SGX design, a trusted execution environment helps enforce the wait and issue verifiable evidence. Peers validate the certificate and block. Random waiting saves competitive hash work, but trust moves to the enclave, attestation, enrollment, and implementation.",
            "Warehouse inspectors each receive a sealed timer. The first timer to ring selects today's recorder. If an inspector can open the timer and set it near zero, the lottery is no longer fair. A trusted manufacturer and tamper resistance matter as much as the waiting rule.",
            "Illustrative waits of 6, 3, 8 and 5 seconds choose the second inspector. A forged 0.2-second timer could dominate repeatedly if accepted. Frequent wins are evidence worth investigating, not a cryptographic proof that a particular timer is forged.",
            "winner = arg min(waitᵢ), subject to valid enrollment and certificate checks",
            "A TEE is a trust assumption, not an invulnerable chip. A software timer simulator cannot provide SGX attestation or the same security guarantees as a hardware-backed deployment.",
            "Low competitive compute cost comes with hardware and attestation dependencies. Enrollment must also prevent an actor multiplying cheap identities to buy more lottery chances.",
            "This application samples software waits and flags unusual win patterns. It has no SGX enclave, remote attestation, or certified tamper detection. Its flag is a teaching heuristic.",
            "If one validator wins five times in a row, has the simulator proved hardware compromise?",
            "No. Random streaks and model assumptions matter. Investigate certificates, enrollment, and a sufficiently long distribution before drawing a security conclusion.",
            "/labs/poet-cheater", "poet-basics",
            [new("Enroll", "Trusted participant", "A real hardware design needs an enrollment and attestation policy."),
             new("Wait", "Random timer", "Participants wait; a shorter valid timer gets an earlier proposal opportunity."),
             new("Verify", "Wait certificate", "Peers check the proposal and trusted wait evidence before accepting it."),
             new("Audit", "Distribution of wins", "A repeated suspicious advantage prompts investigation; a statistical flag is not proof.")],
            [new("Sawtooth: consensus algorithms FAQ", "https://sawtooth.splinter.dev/faq/consensus.html", "PoET-SGX, simulator, certificates and assumptions"),
             new("Sawtooth 1.2 architecture introduction", "https://sawtooth.splinter.dev/docs/1.2/", "SGX and software simulator distinction")]),
        new("security", "07", "Security is a set of assumptions", "Security", "Apply", "14 min",
            "Reason about Sybil attacks, Byzantine behavior, partitions, censorship, and trust boundaries.",
            "Safety asks whether honest participants can make conflicting final decisions. Liveness asks whether the system keeps making progress under its stated conditions. A crash stops a node; Byzantine behavior can send conflicting messages. A Sybil attack creates identities, while a network partition disrupts communication. These are different threats and require different defenses.",
            "A consortium issues scholarship payments. The network splits before an important deadline. One manager asks to lower the quorum so both offices can keep approving. That may restore local activity while creating conflicting approvals. The team must choose a response consistent with the original safety policy.",
            "In the seven-replica example, reducing a quorum from five to four lets two quorums overlap in only one member. If that member is Byzantine, overlap alone no longer forces an honest witness to reject a conflict. Changing a threshold changes the security argument.",
            "Security claim = protocol rules + fault bound + network assumptions + identity model",
            "More node names do not necessarily mean more independent operators. Encryption alone does not establish agreement, and a system that pauses safely is not automatically broken.",
            "Permissioned membership, economic costs, and hardware enrollment defend different boundaries. Select a protocol against an explicit adversary and governance model, not a single speed ranking.",
            "Fault commands model selected crashes, equivocation, partitions or delays. They are not penetration tests, cryptographic proofs, real traffic interception, or evidence that a production deployment is secure.",
            "Can a network be safe during a partition yet temporarily unavailable?",
            "Yes. It can refuse new decisions when it lacks sufficient evidence. Report safety and liveness separately, including the assumptions and observed recovery behavior.",
            "/labs/pbft-view-change", null,
            [new("State", "Threat model", "Name the adversary's resources, permissions and network control."),
             new("Disrupt", "Partition or fault", "Change one failure condition and predict which guarantee is stressed."),
             new("Observe", "Safety + liveness", "Check for conflicting decisions separately from stalled progress."),
             new("Recover", "Evidence preserved", "Heal communication and explain which evidence permits a safe continuation.")],
            [new("Ethereum: proof-of-stake attack and defense", "https://ethereum.org/en/developers/docs/consensus-mechanisms/pos/attack-and-defense/", "Different attack goals and layered defenses"),
             new("Douceur: The Sybil Attack", "https://www.microsoft.com/en-us/research/publication/the-sybil-attack/", "Identity multiplication and resource assumptions")]),
        new("experiments", "08", "Turn a simulation into a defensible argument", "Research & viva", "Synthesize", "15 min",
            "Design a fair comparison, interpret tails and fairness, and report the model's limits.",
            "A good experiment starts with a question and a declared model. Hold workload, topology, resources and measurement definitions constant where the comparison requires it. Repeat across seeds, inspect distributions, and save configurations with results. A reproducible model result is evidence about that model; production claims need external validation.",
            "Your academy compares five protocols on a campus payment workload. One chart makes a protocol look fastest, but it used half as many nodes and counted proposed transactions as finalized. The students redesign the comparison around the same workload and explicitly separate proposal throughput from settlement latency.",
            "For toy latencies [10, 10, 10, 10, 60] ms, the mean is 20 ms although most requests take 10 ms. Under linear interpolation, p95 is 50 ms. State the percentile method and sample count. Five observations are too few to establish a stable tail.",
            "Throughput = completed transactions / measurement seconds; report count and completion rule",
            "One seed is not a universal result. Equal leader counts do not prove independent ownership. A weighted suitability score reflects chosen weights and model inputs, not an objective best protocol.",
            "Rich models increase realism and cost; simpler models improve clarity and control. Separate virtual time from wall-clock rendering, and modeled energy proxies from measured joules.",
            "This is an educational event simulator with declared protocol simplifications. Thesis conclusions must identify parameters, seeds, sample counts, failure cases, and metrics; do not present a classroom run as a production benchmark.",
            "Two protocols use the same seed. Does that automatically make every random event identical?",
            "No. Their event paths can consume randomness differently. Use a controlled experiment design, repeated seeds, consistent metrics and documented workloads rather than relying on the seed alone.",
            "/compare", null,
            [new("Hypothesize", "One question", "Predict how a parameter affects a measurable outcome."),
             new("Control", "Matched conditions", "Declare the workload, node resources, topology, seeds and metric definitions."),
             new("Repeat", "Distribution", "Collect multiple runs and compare central tendency, tails and failures."),
             new("Defend", "Scoped conclusion", "State what the evidence supports and which real-world factors the model omits.")],
            [new("ACM: artifact review and badging", "https://www.acm.org/publications/policies/artifact-review-and-badging-current", "Reproducibility, artifacts and documented evaluation"),
             new("NIST: exploratory data analysis handbook", "https://www.itl.nist.gov/div898/handbook/eda/eda.htm", "Distributions and exploratory interpretation")])
    ];

    public static StudyModule GetModule(string id) => Modules.First(m => m.Id == id);
    public static IReadOnlyList<StudyQuestion> Questions { get; } = StudyQuestions.All;
}

public sealed class StudyProgress
{
    public string Version { get; set; } = StudyGuide.Version;
    public Dictionary<string, int> FirstAnswers { get; set; } = [];
    public Dictionary<string, int> LatestAnswers { get; set; } = [];
    public HashSet<string> ReviewedModules { get; set; } = [];

    public void Record(StudyQuestion question, int answer)
    {
        if (answer < 0 || answer >= question.Options.Count) throw new ArgumentOutOfRangeException(nameof(answer));
        FirstAnswers.TryAdd(question.Id, answer);
        LatestAnswers[question.Id] = answer;
    }

    public int FirstCorrect => StudyGuide.Questions.Count(q => FirstAnswers.TryGetValue(q.Id, out var a) && a == q.CorrectIndex);
    public int LatestCorrect => StudyGuide.Questions.Count(q => LatestAnswers.TryGetValue(q.Id, out var a) && a == q.CorrectIndex);
    public bool NeedsReview(StudyQuestion question) => LatestAnswers.TryGetValue(question.Id, out var a) && a != question.CorrectIndex;

    public StudyProgress Sanitize()
    {
        if (Version != StudyGuide.Version) return new();
        FirstAnswers = ValidAnswers(FirstAnswers);
        LatestAnswers = ValidAnswers(LatestAnswers);
        foreach (var (id, answer) in FirstAnswers) LatestAnswers.TryAdd(id, answer);
        foreach (var id in LatestAnswers.Keys.Where(id => !FirstAnswers.ContainsKey(id)).ToArray()) LatestAnswers.Remove(id);
        ReviewedModules = (ReviewedModules ?? []).Where(id => StudyGuide.Modules.Any(m => m.Id == id)).ToHashSet();
        return this;
    }

    private static Dictionary<string, int> ValidAnswers(Dictionary<string, int>? answers) =>
        (answers ?? []).Where(a => StudyGuide.Questions.Any(q => q.Id == a.Key && a.Value >= 0 && a.Value < q.Options.Count))
            .ToDictionary(a => a.Key, a => a.Value);
}
