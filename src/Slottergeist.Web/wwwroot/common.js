export const $ = (s, root = document) => root.querySelector(s),
  all = (s, root = document) => Array.from(root.querySelectorAll(s));
export const app = $('#app'),
  modal = $('#modal'),
  demo = $('meta[name=demo]').content === '1';
export const esc = (v) =>
  String(v ?? '').replace(
    /[&<>"']/g,
    (x) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' })[x],
  );
export const me = {},
  path = location.pathname.split('/').filter(Boolean),
  qs = new URLSearchParams(location.search);
export const money = (n) => new Intl.NumberFormat('ru-RU').format(n) + ' ₽';
export const pad = (n) => String(n).padStart(2, '0'),
  time = (n) => pad(Math.floor(n / 60)) + ':' + pad(n % 60),
  minutes = (v) => Number(v.split(':')[0]) * 60 + Number(v.split(':')[1]);
export const dateText = (d, compact = false) =>
  new Date(d + 'T12:00:00Z').toLocaleDateString('ru-RU', {
    timeZone: 'Europe/Moscow',
    day: 'numeric',
    month: compact ? 'short' : 'long',
    weekday: 'short',
    year: compact && d.slice(0, 4) === me.today?.slice(0, 4) ? undefined : 'numeric',
  });
export const moscowTime = (instant) =>
  new Date(instant).toLocaleString('ru-RU', { timeZone: 'Europe/Moscow' }) + ' МСК';
export function add(d, n) {
  let t = new Date(d + 'T12:00:00Z');
  t.setUTCDate(t.getUTCDate() + n);
  return t.toISOString().slice(0, 10);
}
export const range = (n, start = 0) => Array.from({ length: n }, (_, i) => start + i);
export const options = (items, selected) =>
  items
    .map(
      ([v, t]) =>
        `<option value="${esc(v)}" ${String(selected) === String(v) ? 'selected' : ''}>${esc(t)}</option>`,
    )
    .join('');
export const field = (title, name, value = '', attributes = '') =>
  `<label>${esc(title)}<input name="${name}" value="${esc(value)}" ${attributes}></label>`;
export const select = (title, name, items, value) =>
  `<label>${esc(title)}<select name="${name}">${options(items, value)}</select></label>`;
export const check = (title, name, v) =>
  `<label class="check"><input type="checkbox" name="${name}" ${v ? 'checked' : ''}>${title}</label>`;
export const data = (f) => Object.fromEntries(new FormData(f));
export const empty = (s) => `<div class="empty">${s}</div>`;
const icons = {
  calendar: 'M3 5h18v16H3z M7 3v4m10-4v4M3 10h18M7 14h2m4 0h3m-9 3h2',
  list: 'M8 5h13M8 12h13M8 19h13M3 5h1M3 12h1M3 19h1',
  halls: 'M3 3h7v7H3zM14 3h7v7h-7zM3 14h7v7H3zM14 14h7v7h-7z',
  schedule: 'M21 12a9 9 0 1 1-18 0 9 9 0 0 1 18 0M12 6v6l4 2',
  pricing: 'M4 3h10a5 5 0 0 1 0 10H4m0 4h11M8 3v18',
  integration: 'M10 13a5 5 0 0 0 7 0l3-3a5 5 0 0 0-7-7l-2 2M14 11a5 5 0 0 0-7 0l-3 3a5 5 0 0 0 7 7l2-2',
  company: 'M3 7h18M3 17h18M8 4v6m8 4v6',
  user: 'M4 21a8 7 0 0 1 16 0M16 7a4 4 0 1 1-8 0 4 4 0 0 1 8 0',
  arrow: 'M3 12h17m-7-7 7 7-7 7',
  out: 'M11 5H4v15h15v-7M14 4h6v6m0-6L10 14',
  menu: 'M3 6h18M3 12h18M3 18h18',
  x: 'M5 5l14 14M19 5 5 19',
  plus: 'M4 12h16M12 4v16',
  left: 'M15 5l-7 7 7 7',
  right: 'M9 5l7 7-7 7',
};
export const icon = (n) =>
  `<svg class="icon" aria-hidden="true" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round"><path d="${icons[n]}"/></svg>`;
export const brand = '<a class="brand" href="/"><img src="/mark.svg" alt="">Slottergeist</a>';
export const photo = (h) =>
  h.photo
    ? `<img class="photo" alt="${esc(h.name)}" src="${esc(h.photo)}">`
    : `<div class="photo art" style="--tint:${esc(h.color)}"><b>${esc(h.name.slice(0, 2))}</b></div>`;
export const phoneFields = () =>
  `${field('Телефон', 'phone', '', 'required type="tel" autocomplete="tel" placeholder="+7 999 000 00 01"')}<div class="rowx"><button class="alt smallbtn" type="button" data-send>Получить код</button><small>Тестовый код 0000</small></div>${field('Код подтверждения', 'code', '', 'required inputmode="numeric" maxlength="4" autocomplete="one-time-code"')}`;
export const nameField = (v = '', required = true) =>
  field('Имя и фамилия', 'client', v, (required ? 'required ' : '') + 'autocomplete="name" maxlength="120"');
export const notice = '<div class="err" role="alert"></div>';
export function show(title, html) {
  modal.innerHTML = `<div class="spread heading"><h2>${esc(title)}</h2><button class="iconbtn" data-close aria-label="Закрыть">${icon('x')}</button></div>${html}`;
  if (!modal.open) modal.showModal();
}
let timer;
export function toast(text) {
  const el = $('#toast');
  el.textContent = text;
  el.hidden = false;
  clearTimeout(timer);
  timer = setTimeout(() => (el.hidden = true), 3200);
}
export async function api(route, body) {
  const headers = { 'X-CSRF': $('meta[name=csrf]').content };
  const init = { headers };
  if (body !== undefined) {
    init.method = 'POST';
    if (body instanceof FormData) init.body = body;
    else {
      headers['Content-Type'] = 'application/json';
      init.body = JSON.stringify(body);
    }
  }
  const res = await fetch('/ui/' + route, init);
  const json = await res.json().catch(() => ({}));
  if (!res.ok) {
    const msg =
      json.error ||
      json.detail ||
      (json.errors &&
        Object.entries(json.errors)
          .map(([field, messages]) => field + ' — ' + messages.join(' '))
          .join(' ')) ||
      (res.status === 429
        ? 'Слишком много попыток. Подождите минуту.'
        : res.status === 401
          ? 'Войдите в аккаунт.'
          : 'Проверьте заполнение полей или обновите страницу.');
    throw Object.assign(new Error(msg), { details: json.details, status: res.status });
  }
  return json;
}
export function problem(e, root = modal.open ? modal : app) {
  const box = $('.err', root);
  if (!box) {
    toast(e.message);
    return;
  }
  box.textContent = e.message;
  if (e.details?.conflicts)
    for (const b of e.details.conflicts) {
      const a = document.createElement('a');
      a.style.display = 'block';
      a.href = '/admin/list?id=' + b.id;
      a.textContent = b.start.slice(0, 16).replace('T', ' ') + ' · ' + b.client;
      box.append(a);
    }
  box.scrollIntoView({ block: 'nearest' });
}
export function submit(form, fn, canSubmit = () => true) {
  form.onsubmit = async (e) => {
    e.preventDefault();
    if (form.dataset.busy) return;
    const btn = $('[type=submit]', form);
    const err = $('.err', form);
    if (err) err.textContent = '';
    form.dataset.busy = '1';
    if (btn) btn.disabled = true;
    try {
      await fn(data(form), form);
    } catch (e) {
      problem(e, form);
    } finally {
      delete form.dataset.busy;
      if (btn) btn.disabled = !canSubmit();
    }
  };
}
document.addEventListener('click', async (e) => {
  const b = e.target.closest('button');
  if (!b) return;
  if (b.hasAttribute('data-close')) modal.close();
  if (b.hasAttribute('data-send'))
    try {
      await api('code', { phone: b.form.elements.phone.value });
      b.textContent = 'Код отправлен';
      b.form.elements.code.focus();
    } catch (err) {
      problem(err, b.form);
    }
  if (b.hasAttribute('data-logout')) {
    await api('logout', {});
    location.assign('/');
  }
  if (b.hasAttribute('data-copy')) {
    try {
      await navigator.clipboard.writeText(b.dataset.copy);
      b.textContent = 'Скопировано';
    } catch {
      prompt('Ссылка', b.dataset.copy);
    }
  }
});
export function detail(q) {
  return `<div class="price">${q.items.map((i) => `<div class="spread line"><small>${time(i.start)}–${time(i.end)} · ${esc(i.name)} · ${money(i.rate)}/ч</small><strong>${money(i.amount)}</strong></div>`).join('')}${q.rule ? `<small>Учтено снижение на ${q.rule.percent}% за длительность от ${q.rule.minutes / 60} ч</small>` : ''}<div class="spread mt-2"><strong>Итого</strong><h2>${money(q.total)}</h2></div></div>`;
}
