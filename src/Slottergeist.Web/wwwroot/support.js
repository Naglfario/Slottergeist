import {
  $,
  all,
  app,
  brand,
  field,
  esc,
  check,
  select,
  submit,
  toast,
  notice,
  moscowTime,
} from './common.js';

const actions = {
  'booking.created': 'Создание',
  'booking.updated': 'Перенос',
  'booking.cancelled': 'Отмена',
};

export function support() {
  let token;
  async function request(path = '', body) {
    const response = await fetch('/ops/crm' + path, {
      credentials: 'omit',
      redirect: 'error',
      cache: 'no-store',
      method: body === undefined ? 'GET' : 'POST',
      headers: { 'X-Support-Key': token, 'Content-Type': 'application/json' },
      body: JSON.stringify(body),
    });
    const info = await response.json().catch(() => ({}));
    if (!response.ok)
      throw Error(
        info.error ||
          (response.status === 401
            ? 'Неверный ключ поддержки.'
            : response.status === 404
              ? 'Раздел обслуживания отключён.'
              : 'Не удалось выполнить операцию.'),
      );
    return info;
  }

  app.innerHTML = `<main class="normal narrow stack py-5"><div class="spread">${brand}<div class="rowx"><strong>Техническая поддержка</strong><theme-switch></theme-switch></div></div>
    <h1>Обслуживание CRM</h1><section id="console" class="stack">
    <form class="panel stack">${field('Ключ поддержки', 'token', '', 'type="password" autocomplete="off" required')}
    ${notice}<button type="submit">Открыть раздел</button></form></section></main>`;
  const root = $('#console');
  // The key lives only for this page. It is never saved in cookies, storage or the URL.
  window.addEventListener('pagehide', () => {
    token = '';
    root.replaceChildren();
  });
  window.addEventListener('pageshow', (e) => {
    if (e.persisted) location.reload();
  });
  submit($('form', root), async (r, form) => {
    token = r.token.trim();
    form.reset();
    const companies = await request();
    root.innerHTML = `<div class="spread"><strong>Подключения компаний</strong>
      <button id="exit" class="alt">Выйти</button></div>
      ${select('Компания', 'company', [['', 'Выберите компанию'], ...companies.map((x) => [x.id, x.displayName + ' · /b/' + x.slug])], '')}
      <div id="issues" aria-live="polite"></div>
      <section class="stack" id="connection"></section>`;
    $('#exit').onclick = () => location.reload();
    const company = $('[name=company]');
    company.onchange = () => display(company.value);
    const issues = $('#issues');
    function overview(rows) {
      issues.innerHTML =
        rows
          .filter((x) => x.issue)
          .map(
            (x) =>
              `<div class="line"><strong>${esc(x.displayName)}</strong> · /b/${esc(x.slug)} · ${esc(x.issue)}</div>`,
          )
          .join('') || '<small>Сбоев доставки не обнаружено</small>';
    }
    overview(companies);
    let loading = false;
    setInterval(async () => {
      if (document.hidden || loading || !token) return;
      loading = true;
      try {
        overview(await request());
      } catch {
        issues.textContent = 'Не удалось обновить состояние подключений.';
      } finally {
        loading = false;
      }
    }, 15000);
  });

  let serial = 0;
  async function display(id) {
    const current = ++serial;
    const section = $('#connection');
    section.textContent = id ? 'Загрузка…' : '';
    if (!id) return;
    const path = '/' + id;
    let result;
    try {
      result = await request(path);
    } catch (e) {
      if (current === serial) section.textContent = e.message;
      return;
    }
    if (current !== serial) return;
    const { settings, logs, failed, pending } = result;
    const failures = failed
      .map(
        (x) => `<article class="panel stack delivery">
      <div class="spread"><strong>${esc(actions[x.type] || x.type)} · ${esc(x.hall)}</strong>
      <button class="alt smallbtn" data-retry="${x.id}" ${settings?.recoveryEventId && settings.recoveryEventId !== x.id ? 'disabled' : ''}>Ускорить повтор</button></div>
      <div>${moscowTime(x.start)} — ${moscowTime(x.end)}</div>
      <div>Бронь № ${x.bookingId} · версия ${x.bookingVersion}</div>
      <small>Попыток за цикл — ${x.attempts} · ${esc(x.lastError || 'Нет записи об ошибке')}</small>
      <small>${x.failed ? 'Проверьте причину отказа. ' : ''}Следующая попытка не ранее ${moscowTime(x.next)}</small>
      <small>Событие ${x.id}</small></article>`,
      )
      .join('');
    section.innerHTML = `<form class="panel stack">
      ${check('Интеграция включена', 'enabled', settings?.enabled)}
      ${check('Приостановить доставку, продолжая сбор событий', 'paused', settings?.paused)}
      ${field('Адрес webhook', 'url', settings?.url || '', 'type="url" required')}
      ${field('Входящий API-ключ', 'key', '', 'type="password" autocomplete="new-password" minlength="24"')}
      ${field('Секрет подписи', 'secret', '', 'type="password" autocomplete="new-password" minlength="24"')}
      <small>Пустые поля сохраняют прежние ключи. Изменение подключения возобновит доставку накопленных событий на указанный адрес.</small>
      ${notice}<div class="rowx"><button type="submit">Сохранить</button>
      <button type="button" id="test" class="alt">Проверить подключение</button><a href="/openapi/v1.json">OpenAPI</a></div></form>
      <div class="spread"><h2>В очереди · ${pending}</h2><button id="reload" class="alt">Обновить</button></div>
      ${settings?.recoveryEventId ? '<p>Проверка связи по событию ' + settings.recoveryEventId + '</p>' : ''}
      ${failed.length ? '<p>Показано до 100 событий с ошибками. Повторы выполняются автоматически при включённой доставке.</p>' : ''}
      ${failed.length > 1 ? '<button data-retry="all" class="alt">Ускорить все показанные</button>' : ''}${failures}
      <h2>Последние 50 операций</h2><section class="panel diagnostics">${
        logs
          .map(
            (x) =>
              `<div class="line"><small>${moscowTime(x.at)} · ${x.eventId}</small><div>${esc(x.text)}</div></div>`,
          )
          .join('') || 'Пока нет событий'
      }</section>`;
    const form = $('form', section);
    const refresh = () => {
      if (serial === current) return display(id);
    };
    $('#reload').onclick = refresh;
    submit(form, async (r) => {
      if (!confirm('Сохранить параметры выбранной компании?')) return;
      await request(path, { ...r, enabled: !!r.enabled, paused: !!r.paused });
      toast('Параметры сохранены');
      await refresh();
    });
    $('#test').onclick = async (e) => {
      if (!form.reportValidity()) return;
      const button = e.currentTarget;
      button.disabled = true;
      try {
        const reply = await request(path + '/test', {
          url: form.elements.url.value,
          secret: form.elements.secret.value,
        });
        if (current === serial) toast(reply.message);
      } catch (e) {
        toast(e.message);
      } finally {
        button.disabled = false;
      }
    };
    for (const b of all('[data-retry]', section))
      b.onclick = async () => {
        const batch = b.dataset.retry === 'all';
        if (!confirm('Запросить досрочный повтор доставки?')) return;
        b.disabled = true;
        try {
          const reply = await request(path + '/retry', batch ? failed.map((x) => x.id) : [b.dataset.retry]);
          toast('Назначен досрочный повтор для событий — ' + reply.count);
          await refresh();
        } catch (e) {
          toast(e.message);
          b.disabled = false;
        }
      };
  }
}
