// Anonymous, versioned local progress; no server submission or user identity.
window.consensusEvaluation = {
  load() { return localStorage.getItem('consensus.evaluation.v2'); },
  save(json) {
    try { localStorage.setItem('consensus.evaluation.v2', json); return true; }
    catch { return false; }
  },
  exportCsv(csv, id) {
    const url = URL.createObjectURL(new Blob([csv], { type: 'text/csv;charset=utf-8' }));
    const a = document.createElement('a');
    a.href = url;
    a.download = `consensus-evaluation-${id}.csv`;
    document.body.appendChild(a);
    a.click();
    a.remove();
    setTimeout(() => URL.revokeObjectURL(url), 1000);
  }
};
