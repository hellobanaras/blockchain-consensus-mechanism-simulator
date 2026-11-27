(ms => new Promise(resolve => {
  const orig = window.requestAnimationFrame;
  const costs = [];
  const gaps = [];
  const start = performance.now();
  let last = start;
  let maxPackets = 0;
  window.requestAnimationFrame = cb => orig(ts => {
    const a = performance.now();
    cb(ts);
    costs.push(performance.now() - a);
  });
  const th = document.querySelector('.theatre').__theatre;
  const tick = () => {
    const now = performance.now();
    gaps.push(now - last);
    last = now;
    maxPackets = Math.max(maxPackets, th.now().packets);
    if (now - start < ms) { orig(tick); return; }
    window.requestAnimationFrame = orig;
    const q = (arr, p) => { const s = [...arr].sort((x, y) => x - y); return +s[Math.min(s.length - 1, Math.floor(s.length * p))].toFixed(2); };
    resolve({
      seconds: +((now - start) / 1000).toFixed(2),
      fps: +(gaps.length / ((now - start) / 1000)).toFixed(1),
      gapP95: q(gaps, 0.95), gapMax: q(gaps, 1),
      costP50: q(costs, 0.5), costP95: q(costs, 0.95), costMax: q(costs, 1),
      over16: costs.filter(c => c > 16.7).length, frames: costs.length, maxPackets,
      state: th.now()
    });
  };
  orig(tick);
}))(6000)
