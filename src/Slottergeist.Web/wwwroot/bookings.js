import {
  $,
  all,
  me,
  path,
  qs,
  api,
  esc,
  icon,
  money,
  time,
  minutes,
  add,
  dateText,
  field,
  select,
  submit,
  show,
  modal,
  toast,
  empty,
  photo,
  detail,
  phoneFields,
  nameField,
  range,
  notice,
  problem,
} from './common.js';

const span = (b) => time(b.start) + '–' + time(b.end);
const heading = (b) =>
  `<div><strong>${esc(b.company)} · ${esc(b.hall)}</strong><p>${esc(b.address)}</p><p>${dateText(b.date)} · ${span(b)} · ${(b.end - b.start) / 60} ч · МСК</p></div>`;
const state = (b) => `<span class="badgeX ${b.state === 'Предстоит' ? '' : 'quiet'}">${b.state}</span>`;
function reserve({
  company,
  halls,
  hallId,
  date,
  start,
  admin = false,
  old = null,
  refreshPublicHall,
  onAvailability,
}) {
  const slug = company.slug;
  const options = halls.filter((h) => h.published !== false);
  if (!options.length) {
    toast('Сначала настройте зал, расписание и тарифы.');
    return;
  }
  const first = hallId ? options.find((h) => h.id === hallId) : options[0];
  if (!first && !admin) return toast('Зал недоступен. Выберите другой зал.');
  const chooseHall = !first;
  show(
    old ? 'Перенести бронирование' : admin ? 'Новая бронь' : 'Бронирование',
    `<form class="stack">
 ${old ? `<section class="panel"><small>Было · ${money(old.price.total)}</small>${heading(old)}<b>${esc(old.client)}</b></section>` : ''}
 ${
   admin
     ? select(
         'Зал',
         'hallId',
         [...(chooseHall ? [['', 'Выберите другой зал']] : []), ...options.map((h) => [h.id, h.name])],
         first?.id ?? '',
       )
     : `<h3>${esc(first.name)}</h3><input type="hidden" name="hallId" value="${first.id}">`
 }
 ${field('Дата аренды', 'date', date, `type="date" required min="${company.today}" max="${add(company.today, company.horizon - 1)}"`)}
 <div class="two">${select('Начало', 'start', [], start)}${select('Длительность', 'duration', [], 60)}</div>
 <div id="quote" aria-live="polite"></div>
 ${old ? '' : admin ? field('Телефон клиента', 'phone', '', 'required type="tel"') + nameField() : me.signed ? (me.needsName ? nameField() + `<p>${esc(me.phoneNumber)}</p>` : `<p>${esc(me.fullName)} · ${esc(me.phoneNumber)}</p>`) : phoneFields() + nameField('', false)}
 ${notice}<button type="submit" disabled>${old ? 'Подтвердить перенос' : 'Подтвердить бронирование'}</button></form>`,
  );
  const f = $('form', modal),
    el = f.elements,
    send = $('[type=submit]', f),
    q = $('#quote');
  let price,
    seq = 0,
    preferred = start,
    duration = old ? old.end - old.start : 60,
    available = [];
  const selection = () => ({
    hallId: el.hallId.value,
    date: el.date.value,
    start: +el.start.value,
    end: +el.start.value + Number(el.duration.value),
    bookingId: old?.id || null,
  });
  async function quote() {
    const rev = ++seq;
    price = null;
    send.disabled = true;
    const range = selection();
    if (
      old &&
      range.hallId === old.hallId &&
      range.date === old.date &&
      range.start === old.start &&
      range.end === old.end
    ) {
      q.innerHTML =
        detail(old.price) + '<small>Для переноса измените зал, дату, время или длительность.</small>';
      return;
    }
    q.textContent = 'Расчёт стоимости…';
    try {
      const value = await api('quote/' + slug, range);
      if (rev !== seq) return;
      price = value;
      q.innerHTML = detail(price);
      send.disabled = false;
    } catch (e) {
      if (rev === seq) {
        if (e.message.includes('недоступно')) {
          if (range.date === date) refreshPublicHall?.(range.hallId);
          el.start.replaceChildren(new Option('Обновить время', '', true, true));
          el.duration.replaceChildren();
          q.textContent = e.message + ' ';
          const retry = document.createElement('button');
          retry.type = 'button';
          retry.textContent = 'Обновить время';
          retry.onclick = () => {
            preferred = null;
            return refresh();
          };
          q.append(retry);
        } else q.textContent = e.message;
      }
    }
  }
  function lengths() {
    ++seq;
    send.disabled = true;
    price = null;
    preferred = el.start.value === '' ? null : +el.start.value;
    const slot = available.find((x) => x.start === preferred);
    el.duration.replaceChildren();
    if (!slot) {
      q.textContent = 'Прежнее время недоступно. Выберите новое начало аренды.';
      return;
    }
    const missing = duration == null || duration > slot.maxMinutes;
    if (missing) duration = null;
    el.duration.replaceChildren(
      ...(missing ? [new Option('Выберите длительность', '', true, true)] : []),
      ...range(slot.maxMinutes / 30 - 1, 2).map(
        (x) => new Option(x / 2 + ' ч · до ' + time(preferred + x * 30), x * 30, false, x * 30 === duration),
      ),
    );
    if (missing) {
      q.textContent = 'Прежняя длительность недоступна. Выберите новую длительность.';
      return;
    }
    return quote();
  }
  let suggestDate = admin && !old && start === undefined && date === company.today;
  async function refresh(autoDate = false) {
    const rev = ++seq;
    send.disabled = true;
    price = null;
    available = [];
    el.start.replaceChildren();
    el.duration.replaceChildren();
    if (!el.hallId.value) {
      q.textContent = 'Зал недоступен. Выберите другой зал.';
      return;
    }
    if (!autoDate && !el.date.validity.valid) {
      q.textContent = 'Выберите дату в пределах доступного периода.';
      return;
    }
    q.textContent = 'Проверяем свободное время…';
    try {
      const day = await api(
        'public/' +
          slug +
          (autoDate ? '?' : '?date=' + el.date.value + '&') +
          'hallId=' +
          el.hallId.value +
          (old ? '&moving=' + old.id : ''),
      );
      if (rev !== seq) return;
      const hall = day.halls.find((x) => x.id === el.hallId.value);
      if (day.date === date) onAvailability?.(el.hallId.value, hall);
      if (!hall) {
        q.textContent = 'Зал недоступен. Выберите другой зал.';
        return;
      }
      if (autoDate) el.date.value = day.date;
      available = hall.times;
      if (preferred === undefined) preferred = available[0]?.start;
      const missing = !available.some((x) => x.start === preferred);
      el.start.replaceChildren(
        ...(missing ? [new Option('Выберите время', '', true, true)] : []),
        ...available.map(({ start: t }) => new Option(time(t), t, false, t === preferred)),
      );
      if (!available.length) {
        el.duration.replaceChildren();
        q.textContent = 'Нет свободного времени. Выберите другую дату или зал.';
        return;
      }
      await lengths();
    } catch (e) {
      if (rev === seq) q.textContent = e.message;
    }
  }
  el.date.onchange = () => {
    suggestDate = false;
    return refresh();
  };
  el.hallId.onchange = () => {
    if (suggestDate) preferred = undefined;
    return refresh(suggestDate);
  };
  el.start.onchange = lengths;
  el.duration.onchange = () => {
    duration = el.duration.value ? +el.duration.value : null;
    lengths();
  };
  if (admin && !old) {
    el.phone.oninput = () => {
      if (el.client.readOnly) el.client.value = '';
      el.client.readOnly = false;
    };
    el.phone.onchange = async () => {
      const phone = el.phone.value;
      try {
        const x = await api('contact', { phone });
        if (el.phone.value === phone && x.client) {
          el.client.value = x.client;
          el.client.readOnly = true;
        }
      } catch {
        /* Validate the final phone on submission. */
      }
    };
  }
  submit(
    f,
    async (r) => {
      if (!price) throw Error('Выберите доступное время.');
      const inputs = all('input,select', f);
      inputs.forEach((input) => (input.disabled = true));
      try {
        const result = await api('reserve/' + slug + '?admin=' + admin, {
          ...selection(),
          expected: price.total,
          version: old?.version ?? null,
          phone: r.phone || '',
          client: r.client || '',
          code: r.code || '',
        });
        if (admin) {
          const target = new URL(location.href);
          const params = target.searchParams;
          if (path[1] === 'list') {
            params.delete('id');
            params.set('saved', old ? 'moved' : 'created');
          } else {
            params.set('date', result.date);
            params.set('focus', result.hallId);
            params.set('booking', result.id);
            if (params.get('view') === 'week' || params.get('hall')) params.set('hall', result.hallId);
          }
          location.assign(target);
          return;
        }
        if (!me.signed || me.needsName || result.date !== date) {
          location.replace(location.pathname + '?date=' + result.date + '&confirmed=' + result.id);
          return;
        }
        confirmed(result);
        refreshPublicHall(result.hallId);
      } catch (e) {
        if (e.details?.items) {
          price = e.details;
          q.innerHTML = detail(price);
        } else if (e.message.includes('недоступно') || e.message.includes('уже занято')) {
          // A retry must stay on the displayed day and require a new selection.
          preferred = null;
          await refresh();
        }
        throw e;
      } finally {
        inputs.forEach((input) => (input.disabled = false));
      }
    },
    () => !!price,
  );
  refresh(suggestDate);
}

function confirmed(result) {
  show(
    'Бронирование подтверждено',
    `<div class="stack"><small>№ ${result.id}</small>${heading(result)}${detail(result.price)}<a class="btnx" href="/client">Мои бронирования</a></div>`,
  );
}

const hallCard = (h) => `<article class="panel tile">${photo(h)}<div class="stack">
 <div class="spread"><h3>${esc(h.name)}</h3><b>${h.times.length ? 'от ' + money(Math.min(...h.times.map((t) => t.price))) : money(h.baseRate)}/ч</b></div>
 <small>${[h.area && h.area + ' м²', h.capacity && 'до ' + h.capacity + ' чел.'].filter(Boolean).join(' · ')}</small>
 <p>${esc(h.description)}</p>${h.times.length ? '<strong>Начало аренды · от 1 часа</strong>' : ''}<div class="times">${h.times
   .map((t) => `<button class="alt" data-start="${t.start}" data-hall="${h.id}">${time(t.start)}</button>`)
   .join('')}</div>
 ${h.times.length ? `<button data-hall="${h.id}">Выбрать время</button>` : `<p data-empty-hall="${h.id}">На эту дату нет свободного времени.</p>`}</div></article>`;

export async function publicPage() {
  const root = $('#content');
  if (me.signed && qs.has('confirmed')) {
    const result = await api('bookings/' + encodeURIComponent(qs.get('confirmed')));
    history.replaceState(null, '', location.pathname + '?date=' + result.date);
    if (result.state !== 'Отменено' && result.companySlug === path[1]) confirmed(result);
  }
  const route = 'public/' + encodeURIComponent(path[1]);
  const requested = qs.get('date');
  let c;
  try {
    c = await api(route + (requested ? '?date=' + encodeURIComponent(requested) : ''));
  } catch (e) {
    if (!requested || (!e.details?.today && e.status !== 400)) throw e;
    c = await api(route);
    history.replaceState(null, '', location.pathname + '?date=' + c.date);
    toast('Выбранная дата больше недоступна. Показываем актуальное расписание.');
  }
  const last = add(c.today, c.horizon - 1);
  const displayDay = (value) => value.split('-').reverse().join('.');
  const firstDay = add(c.date, -2) < c.today ? c.today : add(c.date, -2);
  const near = range(Math.min(5, c.horizon))
    .map((i) => add(firstDay, i))
    .filter((d) => d <= last);
  const free = c.halls.some((h) => h.times.length);
  const dayChip = (d) => {
    const day = new Date(d + 'T12:00Z');
    const format = (opts) => day.toLocaleDateString('ru-RU', { timeZone: 'UTC', ...opts });
    const label = d === c.today ? 'Сегодня' : d === add(c.today, 1) ? 'Завтра' : format({ weekday: 'short' });
    return `<a class="btnx tab ${c.date === d ? 'selected' : ''}" ${c.date === d ? 'aria-current="date"' : ''} href="?date=${d}" aria-label="${dateText(d)}"><span>${label}</span>${format({ day: 'numeric', month: 'short' }).replace('.', '')}</a>`;
  };
  if (!requested) c.halls.sort((a, b) => Number(!!b.times.length) - Number(!!a.times.length));
  root.innerHTML = `<section class="publicHead"><h1>${esc(c.displayName)}</h1>${c.address ? `<p>${esc(c.address)}</p>` : ''}</section>
  <section class="panel spread date-bar">
    ${field('Дата аренды', 'date', c.date, `type="date" required min="${c.today}" max="${last}"`)}
    <nav class="date-links" aria-label="Ближайшие дни">${near.map(dayChip).join('')}</nav>
  </section>
  <div class="err" role="alert" id="date-error" hidden>Выберите дату с ${displayDay(c.today)} по ${displayDay(last)} включительно.</div>
  <div id="day-availability" class="stack">
  ${!free && c.halls.length ? empty(requested ? 'На эту дату свободного времени нет. <a href="' + esc(location.pathname) + '">Найти ближайшую дату</a>' : 'В ближайшие доступные для записи дни свободного времени нет.') : ''}
  ${c.halls.length > 1 ? `<div class="spread"><h2>Выберите зал</h2><p>${dateText(c.date)} · от одного часа</p></div>` : ''}
  <div class="tiles public-tiles">${c.halls.map(hallCard).join('')}</div>
  ${c.halls.length ? '' : empty('У компании пока нет доступных залов.')}</div>`;
  const picker = $('.date-bar input', root);
  picker.setAttribute('aria-describedby', 'date-error');
  function validateDay() {
    const valid = picker.validity.valid;
    picker.setAttribute('aria-invalid', String(!valid));
    $('#date-error', root).hidden = valid;
    $('#day-availability', root).hidden = !valid || picker.value !== c.date;
    return valid;
  }
  picker.oninput = validateDay;
  picker.onchange = () => {
    if (validateDay() && picker.value !== c.date) location.search = '?date=' + picker.value;
  };
  window.addEventListener('pageshow', validateDay);
  function updateTile(id, hall) {
    const tile = $('[data-hall="' + id + '"],[data-empty-hall="' + id + '"]', root)?.closest('.tile');
    if (!tile) return;
    if (!hall) {
      tile.innerHTML = empty('Зал недоступен. Выберите другой зал.');
      return;
    }
    c.halls = c.halls.map((x) => (x.id === id ? hall : x));
    tile.outerHTML = hallCard(hall);
  }
  async function refreshHall(id) {
    const tile = $('[data-hall="' + id + '"],[data-empty-hall="' + id + '"]', root)?.closest('.tile');
    if (!tile) return;
    all('button', tile).forEach((b) => (b.disabled = true));
    try {
      const fresh = await api(route + '?date=' + c.date + '&hallId=' + id);
      updateTile(
        id,
        fresh.halls.find((x) => x.id === id),
      );
    } catch {
      tile.innerHTML = empty('Не удалось обновить расписание. <a href="">Обновить страницу</a>');
    }
  }
  root.onclick = (event) => {
    const b = event.target.closest('[data-hall]');
    if (b)
      reserve({
        company: c,
        halls: c.halls,
        hallId: b.dataset.hall,
        date: c.date,
        start: b.dataset.start ? +b.dataset.start : undefined,
        refreshPublicHall: refreshHall,
        onAvailability: updateTile,
      });
  };
}

function inspect(b, admin, halls) {
  const future = b.state === 'Предстоит';
  const names = {
    'booking.created': 'Создано',
    'booking.updated': 'Перенесено',
    'booking.cancelled': 'Отменено',
    client: 'Клиент',
    administrator: 'Администратор',
    external: 'Внешняя система',
  };
  show(
    'Бронирование № ' + b.id.slice(0, 8),
    `<div class="stack">${heading(b)}<div>${state(b)}</div>
 ${admin ? `<div>${esc(b.client)} · ${esc(b.phone)}</div>` : ''}${detail(b.price)}
 ${admin ? `<details><summary>История изменений</summary>${b.history.map((x) => `<div class="line"><small>${x.at.slice(0, 16).replace('T', ' ')} · ${names[x.source]}</small><div>${names[x.action]} · ${esc(x.detail)}</div></div>`).join('')}</details>` : ''}
 ${notice}${future ? `<div class="rowx">${admin ? '<button id="move">Перенести</button>' : ''}<button id="cancel" class="danger">Отменить бронь</button></div>` : ''}</div>`,
  );
  if (future) {
    if (admin)
      $('#move').onclick = () =>
        reserve({
          company: { ...me.company, today: me.today },
          halls,
          hallId: b.hallId,
          date: b.date,
          start: b.start,
          admin: true,
          old: b,
        });
    $('#cancel').onclick = async () => {
      show(
        'Отменить бронирование?',
        `<div class="stack">
        <section class="panel">${heading(b)}</section>
        <p>Время освободится для других клиентов. Чтобы вернуть бронь, потребуется записаться заново.</p>
        ${notice}<div class="spread"><button class="alt" id="keep">Оставить бронь</button>
        <button id="confirmCancel" class="danger">Да, отменить</button></div></div>`,
      );
      $('#keep').onclick = () => inspect(b, admin, halls);
      $('#keep').focus();
      $('#confirmCancel').onclick = async () => {
        const buttons = all('button', modal);
        buttons.forEach((button) => (button.disabled = true));
        try {
          await api('cancel', {
            id: b.id,
            version: b.version,
            companyId: b.companyId,
            admin,
            reason: admin ? 'Отмена администратором' : 'Отмена клиентом',
          });
          location.reload();
        } catch (e) {
          if (e.details?.currentVersion) {
            try {
              await openBooking(b.id, admin, halls);
            } catch (failure) {
              problem(failure);
              return;
            }
          }
          problem(e);
        } finally {
          buttons.forEach((button) => (button.disabled = false));
        }
      };
    };
  }
}
const states = ['Предстоит', 'Идёт сейчас', 'Завершено', 'Отменено'];
const card = (
  b,
  admin,
) => `<article class="panel stack booking ${b.state === 'Отменено' ? 'cancelled' : ''}" tabindex="0" role="button" data-booking="${b.id}">
 ${!admin && b.photo ? `<img src="${esc(b.photo)}" class="photo" alt="Зал">` : ''}
 <div class="spread">${state(b)}<b>${money(b.price.total)}</b></div>${heading(b)}
 ${admin ? `<div>${esc(b.client)} · ${esc(b.phone)}</div>` : ''}<strong>Подробнее →</strong></article>`;
async function openBooking(id, admin, halls) {
  const b = await api('bookings/' + encodeURIComponent(id) + '?admin=' + admin);
  inspect(b, admin, halls);
}
function bindBookings(admin, halls) {
  all('[data-booking]').forEach((a) => {
    a.onclick = () => openBooking(a.dataset.booking, admin, halls).catch((e) => problem(e));
    if (a.tagName !== 'BUTTON')
      a.onkeydown = (e) => {
        if (e.key === 'Enter') a.click();
      };
  });
}
function pagination(data) {
  if (data.page !== currentPage()) {
    const url = new URL(location.href);
    url.searchParams.set('page', data.page);
    history.replaceState(null, '', url);
  }
  if (data.pages <= 1 && data.page === 1) return '';
  const link = (n, label) => {
    const params = new URLSearchParams(location.search);
    params.set('page', n);
    params.delete('id');
    return `<a class="btnx alt" href="?${esc(params.toString())}">${label}</a>`;
  };
  return `<div class="rowx">${data.page > 1 ? link(data.page - 1, 'Назад') : ''}<span>Страница ${data.page} из ${data.pages}</span>${data.page < data.pages ? link(data.page + 1, 'Вперёд') : ''}</div>`;
}
const currentPage = () => Math.max(1, parseInt(qs.get('page'), 10) || 1);
export async function clientPage() {
  const root = $('#content');
  const group = states[+qs.get('group')] ? +qs.get('group') : 0;
  const data = await api('bookings?' + new URLSearchParams({ state: states[group], page: currentPage() }));
  root.innerHTML = `<h1>Мои бронирования</h1>
 <div class="rowx">${states.map((s, i) => `<a class="btnx tab ${group === i ? 'selected' : ''}" href="?group=${i}" data-group="${i}">${s} · ${data.counts[s] || 0}</a>`).join('')}</div>
 <div class="tiles" id="cards">${data.items.map((b) => card(b, false)).join('') || empty('В этом разделе пока нет бронирований.')}</div>${pagination(data)}`;
  bindBookings(false, []);
}

const plural = new Intl.PluralRules('ru');
function showBookingCount(count) {
  const forms = { one: 'бронирование', few: 'бронирования', many: 'бронирований' };
  $('#count').textContent = count + ' ' + forms[plural.select(count)];
}

async function listMode(root, halls, from, to) {
  root.insertAdjacentHTML(
    'beforeend',
    `<form class="panel stack" id="filter"><div class="three">${field('С', 'from', from, 'type="date"')}${field('По', 'to', to, 'type="date"')}${select('Зал', 'hall', [['', 'Все залы'], ...halls.map((h) => [h.id, h.name])], qs.get('hall'))}</div><div class="three">${select('Состояние', 'state', [['', 'Все состояния'], ...states.map((s) => [s, s])], qs.get('state'))}${field('Имя или телефон', 'search', qs.get('search'), 'type="search"')}<button class="align-self-end">Применить фильтры</button></div></form><div class="tiles" id="cards"></div>`,
  );
  const params = new URLSearchParams(new FormData($('#filter')));
  params.set('admin', 'true');
  params.set('page', currentPage());
  const data = await api('bookings?' + params);
  showBookingCount(data.total);
  $('#cards').innerHTML = data.items.map((b) => card(b, true)).join('') || empty('Бронирований не найдено');
  if (qs.has('saved')) {
    toast(qs.get('saved') === 'moved' ? 'Бронирование перенесено' : 'Бронирование создано');
    const url = new URL(location.href);
    url.searchParams.delete('saved');
    history.replaceState(null, '', url);
  }
  root.insertAdjacentHTML('beforeend', pagination(data));
  bindBookings(true, halls);
  if (qs.has('id')) await openBooking(qs.get('id'), true, halls).catch((e) => problem(e));
}

function drawBoard(root, cols, busy, company, halls, initial) {
  const now = minutes(me.local.slice(11, 16));
  let html = `<div class="cal"><div class="board" style="--board-width:${70 + cols.length * 168}px;grid-template-columns:70px repeat(${cols.length},minmax(168px,1fr));grid-template-rows:50px repeat(48,35px)">
 <div class="coltitle corner">Часы</div>${cols.map(({ h, label }) => `<div class="coltitle" title="${esc(label)}"><i class="dot" style="--tint:${h.color}"></i><span>${esc(label)}</span></div>`).join('')}`;
  for (let t = 0; t < 1440; t += 30) {
    html += `<div class="hour">${time(t)}</div>`;
    for (const [i, { h, cells }] of cols.entries()) {
      const { kind, comment } = cells[t / 30];
      const tag = kind === 'free' ? 'button' : 'div';
      const hint = kind === 'short' ? 'Недостаточно времени для минимальной аренды в 1 час' : '';
      html += `<${tag} ${hint ? 'title="' + hint + '"' : ''} class="cell ${kind}" data-col="${i}" data-time="${t}" style="grid-column:${i + 2};grid-row:${2 + t / 30}" aria-label="${esc(h.name)} ${time(t)} ${hint}">${kind === 'blocked' ? esc(comment || 'Блокировка') : ''}</${tag}>`;
    }
  }
  // Explicit tracks keep events above occupied cells without shifting the time grid.
  for (const [i, { h, date }] of cols.entries()) {
    for (const b of busy.filter((b) => b.date === date && b.hallId === h.id)) {
      html += `<button class="event" data-booking="${b.id}" style="--tint:${h.color};grid-column:${i + 2};grid-row:${b.start / 30 + 2}/span ${(b.end - b.start) / 30}"><strong>${esc(b.client)}</strong>${span(b)} · ${money(b.price.total)}</button>`;
    }
  }
  if (cols.some((x) => x.date === me.today))
    html += `<div class="now" style="top:${50 + (now * 35) / 30}px;${cols.length === 7 && cols[0].date !== cols[1].date ? `left:calc(70px + (100% - 70px)*${cols.findIndex((x) => x.date === me.today)}/7);width:calc((100% - 70px)/7)` : ''}"></div>`;
  root.insertAdjacentHTML(
    'beforeend',
    html +
      '</div></div><div class="rowx muted"><small>Цветные карточки — брони</small><small>Штриховка — нерабочее время</small><small>Бежевый — блокировка</small><small>Серый — прошлое</small><small><i class="short-sample"></i> Нельзя начать аренду на час</small></div>',
  );
  if (initial) {
    const scroller = $('.cal', root);
    const card = all('.event', root).find((x) => x.dataset.booking === qs.get('booking'));
    const column = cols.findIndex((x) => x.h.id === qs.get('focus'));
    const target = card || all('.coltitle:not(.corner)', root)[column];
    const corner = $('.corner', root);
    if (target)
      scroller.scrollLeft =
        target.offsetLeft -
        corner.offsetWidth -
        Math.max(0, (scroller.clientWidth - corner.offsetWidth - target.offsetWidth) / 2);
    scroller.scrollTop = card
      ? card.offsetTop -
        corner.offsetHeight -
        Math.max(0, (scroller.clientHeight - corner.offsetHeight - card.offsetHeight) / 2)
      : 35 * 15;
    if (card) card.classList.add('highlight');
  }
  all('button.free').forEach((cell) => {
    const col = cols[+cell.dataset.col],
      t = +cell.dataset.time;
    cell.onclick = () => reserve({ company, halls, hallId: col.h.id, date: col.date, start: t, admin: true });
  });
  bindBookings(true, halls);
}

export async function calendar(halls, page) {
  const root = $('#content'),
    company = { ...me.company, today: me.today },
    list = page === 'list',
    week = qs.get('view') === 'week';
  const d = qs.get('date') || me.today;
  const monday = add(d, -((new Date(d + 'T12:00Z').getUTCDay() + 6) % 7));
  const from = list ? qs.get('from') || add(me.today, -7) : week ? monday : d,
    to = list ? qs.get('to') || add(me.today, 30) : week ? add(monday, 6) : d;
  root.innerHTML = `<div class="spread"><div><h1>${list ? 'Бронирования' : 'Календарь'}</h1><small id="count">…</small></div><button id="newBooking">${icon('plus')}Новая бронь</button></div>`;
  if (qs.get('hall') && !halls.some((x) => x.id === qs.get('hall'))) {
    root.innerHTML = empty('Зал недоступен. Выберите другой зал.') + '<a href="/admin/calendar">Все залы</a>';
    return;
  }
  if (!halls.length && !list) {
    root.innerHTML = empty('<a href="/admin/halls">Добавить зал</a>');
    return;
  }
  const h = halls.find((h) => h.id === qs.get('hall')) || (week ? halls[0] : null);
  $('#newBooking').onclick = () =>
    reserve({ company, halls, hallId: h?.id, date: d < me.today ? me.today : d, admin: true });
  if (list) return listMode(root, halls, from, to);
  const route = 'calendar?' + new URLSearchParams({ from, to, hall: h?.id || '' });
  const url = (date = d, w = week, id = h?.id) =>
    `/admin/calendar?date=${encodeURIComponent(date)}&view=${w ? 'week' : 'day'}&hall=${id || ''}`;
  root.insertAdjacentHTML(
    'beforeend',
    `<div class="spread bar"><div class="rowx">
 <a href="${url(me.today)}" class="btnx alt">Сегодня</a><a class="btnx iconbtn" href="${url(add(d, week ? -7 : -1))}" aria-label="Назад">${icon('left')}</a>
 <input aria-label="Дата" type="date" value="${esc(d)}" id="day">
 <a class="btnx iconbtn" href="${url(add(d, week ? 7 : 1))}" aria-label="Вперёд">${icon('right')}</a></div>
 <div class="rowx">${select('', 'hall', [...(week ? [] : [['', 'Все залы · ' + halls.length]]), ...halls.map((x) => [x.id, x.name])], h?.id)}
 <div class="seg rowx"><a class="${week ? '' : 'on'}" href="${url(d, false)}">День</a><a class="${week ? 'on' : ''}" href="${url(d, true)}">Неделя</a><a href="/admin/list">Список</a></div></div></div>`,
  );
  $('#day').onchange = (e) => (location.href = url(e.target.value));
  $('[name=hall]', root).onchange = (e) => {
    const target = new URL(location.href);
    target.searchParams.set('hall', e.target.value);
    target.searchParams.delete('booking');
    target.searchParams.delete('focus');
    location.assign(target);
  };
  const board = document.createElement('section');
  board.className = 'calendar-body stack';
  const status = document.createElement('small');
  status.setAttribute('role', 'status');
  status.hidden = true;
  root.append(status, board);
  let pending = false,
    previous = '';
  async function refresh() {
    if (pending || document.hidden) return;
    pending = true;
    try {
      const snapshot = await api(route);
      const { columns, bookings, local, today, companyId, zone, slug, horizon } = snapshot;
      if (companyId !== company.id || zone !== company.zone || slug !== company.slug)
        return location.reload();
      me.local = local;
      me.today = company.today = today;
      company.horizon = horizon;
      status.hidden = true;
      const signature = JSON.stringify([local.slice(0, 16), columns, bookings, horizon]);
      if (previous === signature) return;
      if (
        columns.some((col) => !halls.some((x) => x.id === col.hallId && x.version === col.version)) ||
        (!h && columns.length !== halls.length)
      ) {
        const fresh = await api('halls');
        halls.splice(0, halls.length, ...fresh);
        const selectHall = $('[name=hall]');
        selectHall.replaceChildren(
          ...(week ? [] : [new Option('Все залы · ' + halls.length, '')]),
          ...halls.map((x) => new Option(x.name, x.id, false, h?.id === x.id)),
        );
      }
      const cols = columns.map((col) => {
        const hall = halls.find((x) => x.id === col.hallId);
        return hall && { ...col, h: hall, label: week ? dateText(col.date, true) : hall.name };
      });
      if (!cols.length || cols.some((x) => !x)) {
        board.innerHTML = empty(
          'Зал недоступен. Выберите другой зал. <a href="/admin/calendar">Все залы</a>',
        );
        showBookingCount(0);
        previous = '';
        return;
      }
      const scroller = $('.cal', board);
      const offset = scroller && [scroller.scrollLeft, scroller.scrollTop];
      const active = document.activeElement;
      const focus = board.contains(active) && active.dataset;
      board.replaceChildren();
      showBookingCount(bookings.length);
      drawBoard(board, cols, bookings, company, halls, !offset);
      if (offset) $('.cal', board).scrollTo(...offset);
      if (focus) {
        const selector = focus.booking
          ? '[data-booking="' + focus.booking + '"]'
          : '[data-col="' + focus.col + '"][data-time="' + focus.time + '"]';
        $(selector, board)?.focus({ preventScroll: true });
      }
      previous = signature;
    } catch (e) {
      status.hidden = false;
      status.textContent = 'Не удалось обновить календарь. ' + e.message;
    } finally {
      pending = false;
    }
  }
  document.addEventListener('visibilitychange', refresh);
  window.addEventListener('pageshow', (e) => {
    if (e.persisted) refresh();
  });
  setInterval(refresh, 20000);
  await refresh();
}
