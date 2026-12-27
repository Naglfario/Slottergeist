(() => {
  const root = document.documentElement;
  const key = 'slottergeist.theme';
  let media, preference;
  try {
    media = window.matchMedia('(prefers-color-scheme: dark)');
  } catch {}
  try {
    preference = localStorage.getItem(key);
  } catch {}
  function apply() {
    const dark = preference === 'dark' || (preference !== 'light' && media?.matches);
    root.dataset.bsTheme = dark ? 'dark' : 'light';
    document.querySelectorAll('theme-switch button').forEach((button) => {
      button.title = dark ? 'Включить светлую тему' : 'Включить тёмную тему';
      button.setAttribute('aria-label', button.title);
      button.innerHTML = `<svg width="20" height="20" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">${dark ? '<circle cx="12" cy="12" r="4"/><path d="M12 2v2m0 16v2M2 12h2m16 0h2M5 5l1.5 1.5m11 11L19 19M5 19l1.5-1.5m11-11L19 5"/>' : '<path d="M21 13A9 9 0 0 1 11 3a9 9 0 1 0 10 10Z"/>'}</svg>`;
    });
  }
  apply();
  media?.addEventListener?.('change', apply);
  window.addEventListener('storage', (e) => {
    if (e.key === key || e.key === null) {
      preference = e.newValue;
      apply();
    }
  });
  customElements.define(
    'theme-switch',
    class extends HTMLElement {
      connectedCallback() {
        const button = document.createElement('button');
        button.type = 'button';
        button.className = 'iconbtn';
        button.onclick = () => {
          preference = root.dataset.bsTheme === 'dark' ? 'light' : 'dark';
          try {
            localStorage.setItem(key, preference);
          } catch {}
          apply();
        };
        this.replaceChildren(button);
        apply();
      }
    },
  );
})();
