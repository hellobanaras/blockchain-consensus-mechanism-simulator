// Glossary tooltips for every [data-term] element (Razor <Term>, linked coach text, theatre
// captions), plus linkTerms() for text built in the browser. linkTerms must find the same terms
// as Glossary.Link in Consensus.Core: longest phrase first, whole words, an optional "s"/"es"
// plural, each term once, at most four links.

const state = { terms: null, byId: new Map(), linkers: new Map() };

export const ready = fetch(new URL('../learning/glossary.json', import.meta.url))
  .then(r => (r.ok ? r.json() : { terms: [] }))
  .catch(() => ({ terms: [] }))
  .then(data => {
    state.terms = data.terms ?? [];
    for (const term of state.terms) if (!state.byId.has(term.id)) state.byId.set(term.id, term);
  });

export const findTerm = id => state.byId.get(id);

const escape = s => s.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');

function linker(protocol) {
  const key = (protocol ?? '').toLowerCase();
  let built = state.linkers.get(key);
  if (built) return built;
  const byPhrase = new Map();
  for (const term of state.terms) {
    if (term.in?.length && !term.in.some(p => p.toLowerCase() === key)) continue;
    for (const phrase of term.match ?? []) {
      const lower = phrase.trim().toLowerCase();
      if (!byPhrase.has(lower)) byPhrase.set(lower, term);
    }
  }
  const alternatives = [...byPhrase.keys()].sort((a, b) => b.length - a.length).map(escape).join('|');
  built = { byPhrase, pattern: alternatives ? new RegExp(`(?<![A-Za-z0-9_-])(${alternatives})(?:e?s)?(?![A-Za-z0-9_-])`, 'gi') : null };
  state.linkers.set(key, built);
  return built;
}

/** Text as nodes, with glossary terms wrapped in focusable .term spans. */
export function linkTerms(text, protocol, max = 4) {
  if (!text) return [];
  if (!state.terms) return [document.createTextNode(text)];
  const { pattern, byPhrase } = linker(protocol);
  if (!pattern) return [document.createTextNode(text)];
  const nodes = [];
  const linked = new Set();
  let at = 0;
  for (const match of text.matchAll(pattern)) {
    const term = byPhrase.get(match[1].toLowerCase());
    if (!term || linked.size >= max || linked.has(term.id)) continue;
    linked.add(term.id);
    if (match.index > at) nodes.push(document.createTextNode(text.slice(at, match.index)));
    const span = document.createElement('span');
    span.className = 'term';
    span.dataset.term = term.id;
    span.tabIndex = 0;
    span.textContent = match[0];
    nodes.push(span);
    at = match.index + match[0].length;
  }
  if (at < text.length) nodes.push(document.createTextNode(text.slice(at)));
  return nodes;
}

/** Scrolls a glossary entry into view; the browser's own fragment scroll is lost when Blazor re-renders. */
export function reveal(id, smooth) {
  const still = matchMedia('(prefers-reduced-motion: reduce)').matches;
  document.getElementById(id)?.scrollIntoView({ block: 'start', behavior: smooth && !still ? 'smooth' : 'auto' });
}

function install() {
  const tip = document.createElement('div');
  tip.className = 'gl-tip';
  tip.id = 'gl-tip';
  tip.setAttribute('role', 'tooltip');
  tip.hidden = true;
  const head = document.createElement('div');
  head.className = 'gl-tip-head';
  const name = document.createElement('strong');
  name.className = 'gl-tip-term';
  const topic = document.createElement('span');
  topic.className = 'gl-tip-topic';
  head.append(name, topic);
  const short = document.createElement('p');
  short.className = 'gl-tip-short';
  const more = document.createElement('a');
  more.className = 'gl-tip-more';
  more.textContent = 'More in the glossary →';
  more.addEventListener('click', () => setTimeout(hide));
  tip.append(head, short, more);

  let anchor = null;
  let pending = null;
  let showTimer = 0;
  let hideTimer = 0;
  let watch = 0;
  let frame = 0;

  const termOf = node => (node instanceof Element ? node.closest('[data-term]') : null);
  const inTip = node => node instanceof Node && tip.contains(node);

  function place() {
    const r = anchor.getBoundingClientRect();
    const margin = 8;
    tip.style.left = '0px';
    tip.style.top = '0px';
    const w = tip.offsetWidth;
    const h = tip.offsetHeight;
    const bar = document.fullscreenElement ? null : document.querySelector('.mud-appbar');
    const ceiling = Math.max(0, bar?.getBoundingClientRect().bottom ?? 0) + margin;
    let top = r.top - h - 10;
    let side = 'above';
    if (top < ceiling) {
      top = r.bottom + 10;
      side = 'below';
    }
    const left = Math.max(margin, Math.min(r.left + r.width / 2 - w / 2, innerWidth - w - margin));
    tip.style.left = `${Math.round(left)}px`;
    tip.style.top = `${Math.round(top)}px`;
    tip.style.setProperty('--arrow', `${Math.round(r.left + r.width / 2 - left)}px`);
    tip.dataset.side = side;
  }

  function show(el) {
    clearTimeout(showTimer);
    clearTimeout(hideTimer);
    const term = state.byId.get(el.dataset.term);
    if (!term) return;
    if (anchor && anchor !== el) anchor.removeAttribute('aria-describedby');
    anchor = el;
    el.setAttribute('aria-describedby', tip.id);
    name.textContent = term.term;
    topic.textContent = term.topic;
    short.textContent = term.short;
    more.href = `learn/glossary#${term.id}`;
    if (el.closest('.theatre')) {
      more.target = '_blank';
      more.rel = 'noopener';
    } else {
      more.removeAttribute('target');
      more.removeAttribute('rel');
    }
    const host = document.fullscreenElement ?? document.body;
    if (tip.parentNode !== host) host.append(tip);
    tip.hidden = false;
    place();
    clearInterval(watch);
    watch = setInterval(() => {
      if (anchor && !anchor.isConnected && !tip.matches(':hover')) hide();
    }, 400);
  }

  // A focused term stays open while the browser scrolls it into view.
  function follow() {
    cancelAnimationFrame(frame);
    frame = requestAnimationFrame(() => {
      if (!anchor) return;
      const r = anchor.getBoundingClientRect();
      const away = r.bottom < 0 || r.top > innerHeight || r.right < 0 || r.left > innerWidth;
      if (away && document.activeElement !== anchor) hide();
      else place();
    });
  }

  function hide() {
    clearTimeout(showTimer);
    clearTimeout(hideTimer);
    clearInterval(watch);
    cancelAnimationFrame(frame);
    pending = null;
    anchor?.removeAttribute('aria-describedby');
    anchor = null;
    tip.hidden = true;
  }

  const later = () => {
    clearTimeout(showTimer);
    clearTimeout(hideTimer);
    hideTimer = setTimeout(hide, 220);
  };

  // pointermove rather than pointerover: captions re-render under a resting pointer, and that
  // fires pointerover without the reader moving at all.
  document.addEventListener('pointermove', e => {
    if (e.pointerType === 'touch') return;
    const el = termOf(e.target);
    if (el) {
      clearTimeout(hideTimer);
      if (el === anchor || el === pending) return;
      pending = el;
      clearTimeout(showTimer);
      showTimer = setTimeout(() => {
        pending = null;
        show(el);
      }, anchor ? 0 : 140);
    } else if (inTip(e.target)) {
      clearTimeout(hideTimer);
    }
  });
  document.addEventListener('pointerout', e => {
    if (!termOf(e.target) && !inTip(e.target)) return;
    const to = e.relatedTarget;
    if ((anchor && termOf(to) === anchor) || inTip(to)) return;
    if (pending && termOf(e.target) === pending) {
      pending = null;
      clearTimeout(showTimer);
    }
    if (anchor) later();
  });
  document.addEventListener('focusin', e => {
    const el = termOf(e.target);
    if (el) show(el);
  });
  document.addEventListener('focusout', e => {
    if (anchor && termOf(e.target) === anchor && !inTip(e.relatedTarget)) later();
  });
  document.addEventListener('click', e => {
    const el = termOf(e.target);
    if (el) show(el);
    else if (!inTip(e.target)) hide();
  });
  document.addEventListener('keydown', e => {
    if (e.key === 'Escape' && anchor) hide();
  });
  addEventListener('scroll', () => anchor && follow(), { capture: true, passive: true });
  addEventListener('resize', () => anchor && hide());
  document.addEventListener('fullscreenchange', hide);
}

if (!window.__consensusGlossary) {
  window.__consensusGlossary = true;
  install();
}
