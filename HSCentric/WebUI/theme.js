// Apply the saved palette before the first paint, including on direct calendar visits.
(() => {
  const key = 'hscentric.theme';
  const system = matchMedia('(prefers-color-scheme: dark)');
  const options = [
    ['system', '跟随系统', 'M3 4h18v13H3zM12 17v3M8 20h8'],
    ['light', '浅色模式', 'M16 12a4 4 0 1 1-8 0 4 4 0 1 1 8 0M12 2v2m0 16v2M2 12h2m16 0h2M5 5l1.4 1.4m11.2 11.2L19 19M5 19l1.4-1.4M17.6 6.4 19 5'],
    ['dark', '深色模式', 'M20.8 14.2A9 9 0 0 1 9.8 3.2a9 9 0 1 0 11 11Z']
  ];
  let mode = 'system';
  function apply(value) {
    mode = options.some(([id]) => id === value) ? value : 'system';
    const dark = mode === 'system' ? system.matches : mode === 'dark';
    document.documentElement.dataset.theme = dark ? 'dark' : 'light';
    document.querySelector('meta[name="theme-color"]').content = dark ? '#111a18' : '#f5f4ef';
    for (const button of document.querySelectorAll('.theme-switch button')) {
      button.setAttribute('aria-pressed', String(button.dataset.mode === mode));
    }
  }
  try { mode = localStorage.getItem(key); } catch { /* Storage is optional. */ }
  apply(mode);
  system.addEventListener('change', () => apply(mode));
  window.addEventListener('storage', event => {
    if (event.key === key || event.key === null) apply(event.newValue);
  });
  window.addEventListener('DOMContentLoaded', () => {
    const group = document.querySelector('.theme-switch');
    for (const [id, label, path] of options) {
      const button = document.createElement('button');
      button.type = 'button';
      button.dataset.mode = id;
      button.title = label;
      button.setAttribute('aria-label', label);
      button.innerHTML = `<svg viewBox="0 0 24 24" aria-hidden="true"><path d="${path}"/></svg>`;
      button.addEventListener('click', () => {
        apply(id);
        try { localStorage.setItem(key, id); } catch { /* Keep the current tab usable. */ }
      });
      group.append(button);
    }
    apply(mode);
  });
})();
