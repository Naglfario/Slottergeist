import {
  $,
  all,
  me,
  qs,
  api,
  esc,
  field,
  check,
  select,
  submit,
  range,
  show,
  modal,
  toast,
  notice,
  money,
  empty,
  photo,
  icon,
  options,
  time,
  minutes,
} from './common.js';

const days = ['Пн', 'Вт', 'Ср', 'Чт', 'Пт', 'Сб', 'Вс'];
const dayChecks = (selected) =>
  `<div class="days">${days.map((d, i) => `<label><input type="checkbox" value="${i}" ${selected.includes(i) ? 'checked' : ''}><span>${d}</span></label>`).join('')}</div>`;
const dayNumbers = (row) => all('.days input:checked', row).map((x) => +x.value);
const del = '<button type="button" class="danger smallbtn" data-remove>Удалить</button>';
const numeric = 'type="number" min="1" max="10000000" step="1" required';
const title = (t, sub = '') => `<div><h1>${t}</h1><p class="mt-1">${sub}</p></div>`;
const interval = (x = { start: 540, end: 1080 }) =>
  `<div class="two period">${field('Начало', 'start', time(x.start), 'required type="time"')}${field('Окончание', 'end', time(x.end % 1440), 'required type="time"')}</div>`;
const readPeriod = (row) => ({
  start: minutes($('[name=start]', row).value),
  end: minutes($('[name=end]', row).value) || 1440,
});
const addBtn = (key, t) =>
  `<div><button class="alt smallbtn" type="button" data-add="${key}">+ ${t}</button></div>`;
function collection(f, templates) {
  f.addEventListener('click', (e) => {
    const b = e.target.closest('button');
    if (!b) return;
    if ('remove' in b.dataset) b.closest('[data-row]').remove();
    if (b.dataset.add) {
      const key = b.dataset.add;
      b.parentNode.previousElementSibling.insertAdjacentHTML('beforeend', templates[key]());
    }
  });
}
const workRow = (x = { days: [0, 1, 2, 3, 4], start: 540, end: 1080 }) =>
  `<div class="stack panel" data-row><div class="spread">${dayChecks(x.days)}${del}</div>${interval(x)}</div>`;
const dateRow = (x = { date: '', intervals: [] }) =>
  `<div data-row class="panel stack"><div class="spread">${field('Дата', 'date', x.date, 'type="date" required')}${del}</div><div class="stack">${x.intervals.map(exceptionHours).join('')}</div>${addBtn('hours', 'Интервал на эту дату')}</div>`;
const exceptionHours = (x) => `<div class="spread" data-row>${interval(x)}${del}</div>`;
const blockRow = (x = { date: '', start: 540, end: 600 }) =>
  `<div data-row class="panel stack"><div class="spread">${field('Дата', 'date', x.date, 'type="date" required')}${del}</div>${interval(x)}${field('Комментарий', 'comment', x.comment || '', 'maxlength="300"')}</div>`;
const rateRow = (x = { days: [], name: '', rate: '', start: 540, end: 1080 }) =>
  `<div data-row class="panel stack"><div class="spread">${dayChecks(x.days)}${del}</div><div class="two">${field('Название тарифа', 'name', x.name, 'required')}${field('Цена, ₽/ч', 'rate', x.rate, numeric)}</div>${interval(x)}</div>`;
const durationRow = (x = { minutes: 180, percent: 10 }) =>
  `<div data-row class="spread panel"><div class="two">${field('От, часов', 'hours', x.minutes / 60, 'type="number" min="1" max="24" step="0.5" required')}${field('Снижение цены, %', 'percent', x.percent, 'type="number" min="1" max="99" required')}</div>${del}</div>`;

function scheduleFields(s) {
  const grouped = new Map();
  for (const x of s.week) {
    const k = x.start + '-' + x.end;
    if (!grouped.has(k)) grouped.set(k, { ...x, days: [] });
    grouped.get(k).days.push(x.day);
  }
  return `<p>Выберите дни с одинаковыми часами работы. Для перерыва добавьте второй интервал. Для работы до полуночи выберите окончание 00:00.</p>
 <div id="week" class="stack">${grouped.size ? [...grouped.values()].map(workRow).join('') : workRow()}</div>${addBtn('work', 'Рабочий интервал')}
 <h3>Исключения по датам</h3><p>Дата без интервалов станет выходным. Добавленные часы заменят обычный график.</p>
 <div id="exceptions" class="stack">${s.exceptions.map(dateRow).join('')}</div>${addBtn('date', 'Особая дата')}
 <h3>Блокировки</h3><div id="blocks" class="stack">${s.blocks.map(blockRow).join('')}</div>${addBtn('block', 'Закрыть время')}`;
}
function scheduleData() {
  const week = all('#week > div').flatMap((row) =>
    dayNumbers(row).map((day) => ({ day, ...readPeriod(row) })),
  );
  if (!week.length) throw Error('Выберите рабочие дни.');
  const exceptions = all('#exceptions > div').map((row) => ({
    date: $('[name=date]', row).value,
    intervals: all('.period', row).map(readPeriod),
  }));
  const blocks = all('#blocks > div').map((row) => ({
    date: $('[name=date]', row).value,
    ...readPeriod(row),
    comment: $('[name=comment]', row).value,
  }));
  return { week, exceptions, blocks };
}
const pricingHallName = (h) =>
  `<span class="pricing-hall-name"><i class="dot" style="--tint:${esc(h.color)}"></i><strong>${esc(h.name)}</strong></span>`;
function pricingHall(h, halls) {
  return `<section class="panel pricing-hall">
    <div><span class="eyebrow">Выбранный зал</span>
      <h2>${pricingHallName(h)}</h2>
      <p>Все цены и правила ниже действуют только для этого зала.</p>
    </div>
    ${halls.length > 1 ? `<button type="button" data-switch-hall aria-haspopup="dialog">${icon('halls')}Сменить зал</button>` : ''}
  </section>`;
}
function bindPricingHall(form, h, halls) {
  const snapshot = () => JSON.stringify([...new FormData(form)]);
  const initial = snapshot();
  $('[data-switch-hall]').onclick = () => {
    if (form.dataset.busy) return;
    show(
      'Выберите зал',
      `<div class="stack">
      <input type="search" aria-label="Поиск по названию зала" placeholder="Поиск по названию зала" autofocus>
      <div class="pricing-halls" style="--hall-count:${halls.length}">${halls
        .map(
          (x) =>
            `<button type="button" class="alt" data-hall="${x.id}" ${x.id === h.id ? 'aria-current="true"' : ''}>
          ${pricingHallName(x)}${x.id === h.id ? '<small>Выбран</small>' : icon('right')}
        </button>`,
        )
        .join('')}
        <p hidden role="status">Залы не найдены. Измените запрос.</p>
      </div></div>`,
    );
    const search = $('input[type=search]', modal);
    const list = $('.pricing-halls', modal);
    const rows = all('[data-hall]', list);
    search.oninput = () => {
      const term = search.value.trim().toLowerCase();
      rows.forEach((row, i) => (row.hidden = !halls[i].name.toLowerCase().includes(term)));
      $('p', list).hidden = rows.some((row) => !row.hidden);
      list.scrollTop = 0;
    };
    list.onclick = (e) => {
      const row = e.target.closest('[data-hall]');
      if (!row) return;
      if (row.dataset.hall === h.id) return modal.close();
      const url = '/admin/pricing?id=' + row.dataset.hall;
      if (snapshot() === initial) return location.assign(url);
      show(
        'Сменить зал?',
        `<div class="stack pricing-warning">
        <p>Изменения тарифов зала «${esc(h.name)}» будут потеряны.</p>
        <div class="spread pricing-confirm"><button data-close autofocus>Остаться</button>
        <a class="btnx danger" href="${url}">Перейти без сохранения</a></div></div>`,
      );
      $('[data-close][autofocus]', modal).focus();
    };
  };
}
const priceFields = (p) => `<section class="panel stack">
  <h2>Базовый тариф</h2><div>${field('Базовая стоимость, ₽/ч', 'baseRate', p.baseRate || '', numeric)}</div>
  <p>Эта ставка действует во все часы без специального тарифа.</p></section>
  <section class="panel stack"><h2>Специальные тарифы</h2>
  <p>Назначьте другую цену на выбранные дни и часы. Для окончания в полночь выберите 00:00.</p>
  <div class="stack" id="rates">${p.rules.map(rateRow).join('')}</div>${addBtn('rate', 'Добавить тариф')}</section>
  <section class="panel stack"><h2>Цена по длительности</h2>
  <p>Скидки за длительность не складываются. Например, если от 3 часов скидка 10%, а от 5 часов — 15%, то за 5 часов аренды скидка составит 15% от всей суммы.</p>
  <div class="stack" id="durations">${p.durations.map(durationRow).join('')}</div>${addBtn('duration', 'Добавить порог')}</section>`;
function priceData(r) {
  return {
    baseRate: +r.baseRate,
    rules: all('#rates > div').map((row) => ({
      name: $('[name=name]', row).value,
      days: dayNumbers(row),
      ...readPeriod(row),
      rate: +$('[name=rate]', row).value,
    })),
    durations: all('#durations > div').map((row) => ({
      minutes: +$('[name=hours]', row).value * 60,
      percent: +$('[name=percent]', row).value,
    })),
  };
}

function companyFields(c) {
  return `${field('Название компании', 'name', c.name, 'maxlength="100" placeholder="По умолчанию — имя владельца"')}
 ${field('Адрес', 'address', c.address, 'maxlength="250"')}
 ${field('Доступно дней, включая сегодня', 'horizon', c.horizon, 'type="number" min="1" max="365" required')}
 ${field('Публичный адрес после /b/', 'slug', c.slug, 'required maxlength="60"')}<small id="publicUrl" aria-live="polite"></small>`;
}

const hallColors = [
  ['Изумрудный', '#21695e'],
  ['Зелёный', '#468449'],
  ['Бирюзовый', '#008b92'],
  ['Голубой', '#287eb5'],
  ['Синий', '#3658b5'],
  ['Фиолетовый', '#7547ac'],
  ['Сливовый', '#993e8a'],
  ['Малиновый', '#c33767'],
  ['Красный', '#c34540'],
  ['Оранжевый', '#c9601d'],
  ['Золотистый', '#b08325'],
  ['Графитовый', '#526277'],
];

function colorPicker(value) {
  return `<fieldset class="hall-color">
    <legend>Цвет в календаре</legend>
    <div class="swatches">${hallColors
      .map(
        ([name, color]) =>
          `<button type="button" data-color="${color}" style="--swatch:${color}" aria-label="${name}" title="${name}"></button>`,
      )
      .join('')}</div>
    <label class="custom-color"><input type="color" name="color" value="${esc(value)}">Свой оттенок <span aria-hidden="true"></span></label>
  </fieldset>`;
}

function bindColorPicker(form) {
  const input = form.elements.color;
  const swatches = all('[data-color]', form);
  function reflectColor() {
    for (const button of swatches)
      button.setAttribute('aria-pressed', String(button.dataset.color === input.value));
    $('.custom-color span', form).textContent = input.value.toUpperCase();
  }
  for (const button of swatches) {
    button.onclick = () => {
      input.value = button.dataset.color;
      input.dispatchEvent(new Event('input', { bubbles: true }));
    };
  }
  input.addEventListener('input', reflectColor);
  input.addEventListener('change', reflectColor);
  reflectColor();
}

function hallFields(h = {}) {
  return `${field('Название зала', 'name', h.name, 'required maxlength="100"')}<label>Описание<textarea name="description" rows="3" maxlength="2000">${esc(h.description)}</textarea></label>
 <div class="two">${field('Площадь, м²', 'area', h.area, 'type="number" min="1"')}${field('Вместимость, чел.', 'capacity', h.capacity, 'type="number" min="1"')}</div>
 ${field('Фотография до 5 МБ', 'file', '', 'type="file" accept="image/jpeg,image/png,image/webp"')}
 ${h.photo ? check('Удалить фотографию', 'remove', false) : ''}
 ${colorPicker(h.color || hallColors[0][1])}${check('Принимать бронирования', 'active', h.active ?? true)}`;
}
async function uploadPhoto(file) {
  const body = new FormData();
  body.set('file', file);
  return (await api('photo', body)).photoId;
}

async function saveHall(r, h = {}) {
  let photoId = r.remove ? null : h.photoId || null;
  if (r.file.size) photoId = await uploadPhoto(r.file);
  return api('hall', {
    name: r.name,
    description: r.description,
    color: r.color,
    area: +r.area || null,
    capacity: +r.capacity || null,
    active: !!r.active,
    photoId,
    id: h.id || null,
    version: h.version || 0,
  });
}
function hallList(root, halls) {
  root.innerHTML = `<div class="spread">${title('Залы', halls.length + ' помещений')}<button id="new">${icon('plus')}Добавить зал</button></div>
 <div class="tiles">${halls
   .map(
     (
       h,
     ) => `<article class="panel tile">${photo(h)}<div class="stack"><div class="spread"><h3>${esc(h.name)}</h3><span class="badgeX ${h.published ? '' : 'quiet'}">${h.published ? 'Открыт' : h.active ? 'Черновик' : 'Выключен'}</span></div>
 <p>${[h.area && h.area + ' м²', h.capacity && h.capacity + ' чел.', h.baseRate && money(h.baseRate) + '/ч'].filter(Boolean).join(' · ')}</p>
 <div class="rowx"><a href="/admin/schedule?id=${h.id}">Расписание</a><a href="/admin/pricing?id=${h.id}">Тарифы</a></div>
 <div class="rowx"><button class="alt smallbtn" data-edit="${h.id}">Изменить</button><button class="alt smallbtn" data-copyhall="${h.id}">Копировать настройки</button></div></div></article>`,
   )
   .join('')}</div>`;
  function edit(h) {
    show(
      h ? 'Изменить зал' : 'Новый зал',
      `<form class="stack">${hallFields(h)}${notice}<button type="submit">Сохранить</button>${h ? '<button type="button" id="archive" class="danger">В архив</button>' : ''}</form>`,
    );
    bindColorPicker($('form', modal));
    submit($('form', modal), async (r) => {
      const x = await saveHall(r, h);
      location.href = h ? '/admin/halls' : '/admin/schedule?id=' + x.id;
    });
    if (h)
      $('#archive').onclick = async () => {
        if (confirm('Архивировать зал?'))
          try {
            await api('policy', { id: h.id, version: h.version, archive: true });
            location.reload();
          } catch (e) {
            (await import('./common.js')).problem(e);
          }
      };
  }
  $('#new').onclick = () => edit();
  all('[data-edit]').forEach((b) => (b.onclick = () => edit(halls.find((x) => x.id === b.dataset.edit))));
  all('[data-copyhall]').forEach(
    (b) =>
      (b.onclick = () => {
        const h = halls.find((x) => x.id === b.dataset.copyhall);
        const sources = halls.filter((x) => x.id !== h.id && x.published);
        show(
          'Копирование в ' + h.name,
          sources.length
            ? `<form class="stack"><p>Заменит расписание, исключения и тарифы. Блокировки сохранятся.</p>${select(
                'Зал-источник',
                'copy',
                sources.map((x) => [x.id, x.name]),
              )}${notice}<button type="submit">Заменить настройки</button></form>`
            : empty('Нет других опубликованных залов.'),
        );
        if (sources.length)
          submit($('form', modal), async (r) => {
            await api('policy', { id: h.id, version: h.version, copy: r.copy });
            location.reload();
          });
      }),
  );
}

async function integration(root) {
  const states = {
    healthy: ['Синхронизация работает', 'Все изменения переданы в CRM.'],
    delayed: ['Синхронизация задерживается', 'Данные сохранены. Изменения будут переданы автоматически.'],
    attention: [
      'Требуется проверка специалистом',
      'Бронирования сохранены. Вы можете продолжать работу с календарём.',
    ],
    disabled: [
      'CRM не подключена',
      'Бронирования сохраняются в календаре. Для подключения внешней CRM обратитесь в поддержку.',
    ],
    unavailable: ['Статус временно недоступен', 'Проверим подключение ещё раз автоматически.'],
  };
  root.innerHTML = `<div class="narrow stack">${title('Синхронизация с CRM')}
    <section class="panel stack" role="status"><h2>Проверяем состояние…</h2><p></p></section>
    <a href="/admin/calendar">Вернуться в календарь</a></div>`;
  const box = $('[role=status]', root);
  let busy = false;
  async function update() {
    if (document.hidden || busy) return;
    busy = true;
    let status, canConnectDemo;
    try {
      ({ status, canConnectDemo } = await api('integration'));
    } catch {
      status = 'unavailable';
    } finally {
      busy = false;
    }
    if (box.dataset.sync === status && !!$('#connectDemo') === !!canConnectDemo) return;
    $('#connectDemo')?.remove();
    box.dataset.sync = status;
    const [heading, message] = states[status] || states.unavailable;
    $('h2', box).textContent = heading;
    $('p', box).textContent = message;
    if (canConnectDemo) {
      $('p', box).textContent =
        'Для этой компании можно подключить локальную демо-CRM. Другие подключения настраивает поддержка.';
      box.insertAdjacentHTML('beforeend', '<button id="connectDemo">Подключить демо-CRM</button>');
      $('#connectDemo').onclick = () => {
        show(
          'Подключить демо-CRM?',
          `<form class="stack"><p>После подключения в общую локальную демо-CRM будут попадать новые брони, переносы и отмены компании «${esc(me.company.displayName)}». Старые записи автоматически не выгружаются.</p><p>Пользователи демо-CRM увидят имя, телефон, зал, время и стоимость и смогут отменять брони. Используйте только тестовые данные.</p>${notice}<div class="spread"><button type="button" class="alt" data-close>Назад</button><button type="submit">Подключить</button></div></form>`,
        );
        submit($('form', modal), async () => {
          await api('integration/connect-demo', {});
          location.reload();
        });
      };
    }
  }
  setInterval(update, 10000);
  document.addEventListener('visibilitychange', update);
  await update();
}

// Store form values only. Recreate dynamic rows from local templates, never from saved HTML.
function wizardDraft(form, key, savedPhoto) {
  const lists = {
    week: workRow,
    exceptions: dateRow,
    blocks: blockRow,
    rates: rateRow,
    durations: durationRow,
  };
  const inputs = () => all('input:not([type=file]):not([type=password]), select, textarea', form);
  let photoId = savedPhoto || null;
  let draft;
  try {
    draft = JSON.parse(sessionStorage.getItem(key));
  } catch {
    /* Storage can be disabled. */
  }
  if (draft) {
    for (const [id, row] of Object.entries(lists)) {
      const list = $('#' + id, form);
      if (!list || !Array.isArray(draft.rows[id])) continue;
      list.innerHTML = draft.rows[id]
        .map((count) =>
          id === 'exceptions'
            ? dateRow({
                date: '',
                intervals: Array.from({ length: count }, () => ({ start: 540, end: 1080 })),
              })
            : row(),
        )
        .join('');
    }
    inputs().forEach((el, i) => {
      if (draft.fields[i] == null) return;
      if (el.type === 'checkbox') el.checked = draft.fields[i];
      else el.value = el.name === 'end' && draft.fields[i] === '24:00' ? '00:00' : draft.fields[i];
    });
    photoId = draft.photoId || (draft.photoRemoved ? null : savedPhoto || null);
  }
  function save() {
    const rows = {};
    for (const id of Object.keys(lists)) {
      const list = $('#' + id, form);
      if (list) rows[id] = [...list.children].map((row) => all('.period', row).length);
    }
    const fields = inputs().map((el) => (el.type === 'checkbox' ? el.checked : el.value));
    try {
      sessionStorage.setItem(key, JSON.stringify({ fields, rows, photoId, photoRemoved: !photoId }));
    } catch {
      toast('Браузер не разрешил сохранить черновик.');
    }
  }
  form.addEventListener('input', save);
  form.addEventListener('change', save);
  form.addEventListener('click', (e) => {
    if (e.target.closest('[data-add],[data-remove]')) save();
  });
  const file = form.elements.file;
  let discardPhoto;
  if (file) {
    const hint = document.createElement('small');
    hint.setAttribute('role', 'status');
    const preview = document.createElement('img');
    preview.className = 'photo';
    preview.alt = 'Выбранная фотография зала';
    const remove = document.createElement('button');
    remove.className = 'danger smallbtn';
    remove.type = 'button';
    remove.textContent = 'Удалить фотографию';
    file.closest('label').after(preview, remove, hint);
    const describe = () => {
      preview.hidden = remove.hidden = !photoId;
      hint.textContent = photoId ? 'Сохранится показанная фотография.' : '';
      if (photoId) preview.src = '/uploads/' + photoId.replaceAll('-', '') + '.jpg';
      else preview.removeAttribute('src');
    };
    discardPhoto = () => {
      photoId = null;
      save();
      describe();
    };
    remove.onclick = discardPhoto;
    preview.onerror = () => {
      if (photoId)
        hint.textContent = 'Предпросмотр недоступен. Можно удалить фотографию или загрузить другую.';
    };
    describe();
    file.onchange = async () => {
      const selected = file.files[0];
      if (!selected) return;
      const button = $('[type=submit]', form);
      remove.disabled = file.disabled = button.disabled = true;
      hint.textContent = 'Загружаем фото…';
      try {
        photoId = await uploadPhoto(selected);
        save();
        describe();
      } catch (e) {
        hint.textContent =
          e.message + (photoId ? ' Осталась предыдущая фотография.' : ' Фотография не выбрана.');
      } finally {
        file.value = '';
        remove.disabled = file.disabled = button.disabled = false;
      }
    };
    $('a[href*="step="]', form)?.addEventListener('click', (e) => {
      if (file.disabled) {
        e.preventDefault();
        toast('Дождитесь загрузки фотографии.');
      }
    });
  }
  return {
    discardPhoto,
    get photoId() {
      return photoId;
    },
    clear() {
      try {
        sessionStorage.removeItem(key);
      } catch {
        /* Storage disabled. */
      }
    },
  };
}

export async function management(page, halls) {
  const root = $('#content'),
    c = me.company;
  if (page === 'halls') return hallList(root, halls);
  if (page === 'integration') return integration(root);
  const setup = page === 'setup',
    step = setup ? Math.min(c.step, Math.max(1, +qs.get('step') || c.step)) : 0;
  const id = setup ? c.firstHall : qs.get('id');
  const h = id != null ? halls.find((x) => x.id === id) : setup ? undefined : halls[0];
  const unavailable = () => {
    root.innerHTML =
      empty('Зал недоступен. Выберите другой зал.') +
      (halls.length
        ? select('Зал', 'hall', [['', 'Выберите зал'], ...halls.map((x) => [x.id, x.name])], '')
        : '') +
      '<a href="/admin/halls">Перейти к залам</a>';
    const choice = $('select[name=hall]', root);
    if (choice)
      choice.onchange = () => {
        if (choice.value)
          location.assign((setup ? '/admin/schedule' : location.pathname) + '?id=' + choice.value);
      };
  };
  if (!h && (id != null || (setup && step >= 3)) && page !== 'company') return unavailable();
  if (h && (setup ? step === 3 || step === 4 : ['schedule', 'pricing'].includes(page))) {
    try {
      Object.assign(h, await api('halls/' + h.id));
    } catch (e) {
      if (e.message.includes('Зал недоступен')) return unavailable();
      throw e;
    }
  }
  if (setup && step === 5) {
    const url = location.origin + '/b/' + c.slug;
    root.innerHTML = `<section class="panel stack"><span class="eyebrow">Настройка завершена</span><h1>Зал готов к бронированию</h1><h3>${esc(c.displayName)} · ${esc(h.name)}</h3><p>${money(h.baseRate)}/ч · МСК</p><a href="${url}">${url}</a><div class="rowx"><button class="alt" data-copy="${url}">Скопировать ссылку</button><a class="btnx alt" href="${url}" target="_blank">Предпросмотр</a></div><div class="rowx"><a href="/setup?step=4">Назад</a><a class="btnx alt" href="/admin/halls">Добавить ещё один зал</a><a class="btnx" href="/admin/calendar">Перейти в календарь</a></div></section>`;
    return;
  }
  const kind = setup ? ['', 'company', 'hall', 'schedule', 'pricing'][step] : page;
  if (!h && ['schedule', 'pricing'].includes(kind)) {
    root.innerHTML = empty('<a href="/admin/halls">Сначала добавьте зал</a>');
    return;
  }
  const heading = {
    company: 'Настройки компании',
    hall: 'Первый зал',
    schedule: 'Расписание',
    pricing: 'Тарифы',
  }[kind];
  const adminPricing = !setup && kind === 'pricing';
  const selector =
    !setup && kind === 'schedule'
      ? select(
          'Зал',
          'hall',
          halls.map((x) => [x.id, x.name]),
          h.id,
        )
      : '';
  const fields =
    kind === 'company'
      ? companyFields(c)
      : kind === 'hall'
        ? '<p>Обязательны название зала и приём бронирований. Остальные поля можно заполнить позже.</p>' +
          hallFields({ ...h, photo: null })
        : kind === 'schedule'
          ? scheduleFields(h.schedule)
          : priceFields(h.pricing);
  root.innerHTML = `<div class="narrow stack">${
    setup
      ? `<small>Шаг ${step} из 5</small><div class="steps">${range(5)
          .map((i) => `<i class="${i < step ? 'on' : ''}"></i>`)
          .join('')}</div>`
      : ''
  }
 ${title(heading)}${adminPricing ? pricingHall(h, halls) : selector}
 <form class="${kind === 'pricing' ? 'pricing-form' : 'panel'} stack">${fields}${notice}<div class="spread form-actions">${adminPricing ? pricingHallName(h) : ''}${step > 1 ? `<a href="/setup?step=${step - 1}">Назад</a>` : ''}<button type="submit">${setup ? 'Далее' : 'Сохранить'}</button></div></form></div>`;
  const f = $('form', root);
  if (adminPricing && halls.length > 1) bindPricingHall(f, h, halls);
  if ($('select[name=hall]'))
    $('select[name=hall]').onchange = (e) => (location.search = '?id=' + e.target.value);
  collection(f, {
    rate: rateRow,
    duration: durationRow,
    work: workRow,
    block: blockRow,
    date: dateRow,
    hours: exceptionHours,
  });
  const draft = setup
    ? wizardDraft(f, 'wizard:' + c.id + ':' + (step === 1 ? 'msk' : h?.id || 'new') + ':' + step, h?.photoId)
    : null;
  if (kind === 'company') {
    const slug = f.elements.slug;
    const preview = () =>
      ($('#publicUrl').textContent = location.origin + '/b/' + slug.value.trim().toLowerCase());
    slug.addEventListener('input', preview);
    preview();
  }
  if (kind === 'hall') {
    bindColorPicker(f);
    f.elements.active.required = true;
    f.elements.active.closest('label').append(' *');
    f.elements.name.closest('label').firstChild.textContent = 'Название зала *';
  }
  submit(f, async (r) => {
    if (kind === 'company') {
      try {
        await api('company', { ...r, slug: r.slug.trim().toLowerCase(), horizon: +r.horizon });
      } catch (e) {
        if (e.details?.slug) {
          f.elements.slug.value = e.details.slug;
          f.elements.slug.dispatchEvent(new Event('input', { bubbles: true }));
        }
        throw e;
      }
    } else if (kind === 'hall') {
      if (!r.active) throw Error('Для первого зала включите приём бронирований.');
      try {
        await saveHall(r, { ...h, photoId: draft.photoId });
      } catch (e) {
        if (e.details?.photoUnavailable) draft.discardPhoto();
        throw e;
      }
    } else {
      const changes = kind === 'schedule' ? scheduleData() : priceData(r);
      const patch = Object.fromEntries(
        Object.entries(changes).filter(([k, v]) => JSON.stringify(v) !== JSON.stringify(h[kind][k])),
      );
      if (Object.keys(patch).length) await api('policy', { id: h.id, version: h.version, [kind]: patch });
    }
    draft?.clear();
    if (setup) location.assign('/setup?step=' + (step + 1));
    else if (kind === 'schedule' && !h.baseRate) location.assign('/admin/pricing?id=' + h.id);
    else {
      sessionStorage.setItem('saved', '1');
      location.reload();
    }
  });
  if (sessionStorage.getItem('saved')) {
    sessionStorage.removeItem('saved');
    toast('Настройки сохранены');
  }
}
