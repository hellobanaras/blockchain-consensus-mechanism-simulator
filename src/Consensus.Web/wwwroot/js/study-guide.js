const key = 'consensus-study-guide-v1';
export function load() { return window.localStorage.getItem(key); }
export function save(value) {
    try { window.localStorage.setItem(key, value); return true; }
    catch { return false; }
}
export function download(value) {
    const url = URL.createObjectURL(new Blob([value], { type: 'application/json' }));
    const link = document.createElement('a');
    link.href = url;
    link.download = 'consensus-study-progress.json';
    link.click();
    setTimeout(() => URL.revokeObjectURL(url), 1000);
}
