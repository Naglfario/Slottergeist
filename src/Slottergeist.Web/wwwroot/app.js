import {
  $,
  api,
  app,
  me,
  modal,
  brand,
  demo,
  esc,
  icon,
  phoneFields,
  nameField,
  field,
  notice,
  show,
  submit,
  path,
  problem,
} from './common.js';
import { management } from './manage.js';
import { publicPage, clientPage, calendar } from './bookings.js';

function login(register = false) {
  show(
    register ? 'Регистрация бизнеса' : 'Вход в кабинет',
    `<form class="stack">${register ? nameField() + field('Название компании · необязательно', 'company', '', 'maxlength="100"') : ''}${phoneFields()}${notice}<button type="submit">${register ? 'Создать компанию' : 'Войти'}</button>${demo && !register ? '<small>Демо владельца +7 999 000 00 01<br>Демо клиента +7 999 000 00 03</small>' : ''}</form>`,
  );
  submit($('form', modal), async (r) => {
    const result = await api('login', { ...r, register, name: r.client || '' });
    location.assign(path[0] === 'b' ? location.href : result.owner ? '/admin/calendar' : '/client');
  });
}
const access = () =>
  me.signed
    ? `<a href="${me.company ? '/admin/calendar' : '/client'}" class="btnx alt">${icon('user')} ${esc(me.fullName)}</a>`
    : '<button data-login class="alt">Войти в кабинет</button>';
function home() {
  app.innerHTML = `<div class="home"><div class="normal"><div class="spread navbarx">${brand}<div class="rowx">${access()}<theme-switch></theme-switch></div></div>
 <main class="hero"><div class="pitch"><div class="eyebrow">Онлайн-бронирование залов</div><h1>Ваши залы.<br>Один<br>календарь.</h1>
 <p>Настройте часы работы и тарифы, поделитесь ссылкой и принимайте бронирования онлайн.</p>
 ${me.company ? '<a class="btnx lime" href="/admin/calendar">Открыть календарь</a>' : `<button data-register class="lime">Зарегистрировать бизнес ${icon('arrow')}</button>`}
 </div><div class="heroart"><div class="sample"><div class="spread"><strong>Вейланд-Ютани</strong><span class="badgeX">Санкт-Петербург</span></div>
 <div class="spread"><div><small>Зал «Атриум»</small><strong>16:30 — 18:30</strong></div><b>2 650 ₽</b></div>
 ${demo ? `<a href="/b/forma">Посмотреть демо студии ${icon('arrow')}</a>` : '<small>Пример расчёта аренды</small>'}</div></div></main>
 <div class="spread pb-4"><small>Slottergeist · Система управления арендой</small>${demo ? '<small>Демонстрационная версия · Код входа 0000</small>' : ''}</div></div></div>`;
}
const links = {
  calendar: 'Календарь',
  list: 'Бронирования',
  halls: 'Залы',
  schedule: 'Расписание',
  pricing: 'Тарифы',
  integration: 'Синхронизация',
  company: 'Компания',
};
async function start() {
  if (path[0] === 'support' && path[1] === 'crm') {
    const { support } = await import('./support.js');
    return support();
  }
  Object.assign(me, await api('me'));
  if (path[0] === 'b') {
    app.innerHTML = `<div class="normal pb-5"><div class="spread navbarx">${brand}<div class="rowx">${access()}<theme-switch></theme-switch></div></div><main id="content" class="stack"></main></div>`;
    return publicPage();
  }
  if (!['admin', 'client', 'setup'].includes(path[0])) return home();
  if (!me.signed) {
    home();
    return login();
  }
  const c = me.company;
  if (path[0] === 'client') {
    app.innerHTML = `<div class="normal pb-5"><div class="spread navbarx">${brand}<div class="rowx"><button id="client-profile" class="avatar" aria-label="Профиль">${esc(me.fullName[0])}</button><theme-switch></theme-switch></div></div><main id="content" class="stack"></main></div>`;
    $('#client-profile').onclick = () =>
      show(
        'Мой профиль',
        `<div class="stack"><div><strong>${esc(me.fullName)}</strong><p>${esc(me.phoneNumber)}</p></div>
      ${c ? '<a href="/admin/calendar" class="btnx alt">Зайти как админ</a>' : '<button data-register class="alt">Создать компанию</button>'}
      <button data-logout>Выйти</button></div>`,
      );
    return clientPage();
  }
  if (!c) {
    home();
    return;
  }
  if (path[0] === 'setup' || c.step < 5) {
    app.innerHTML = `<div class="normal spread navbarx">${brand}<div class="rowx"><button class="alt" data-logout>Выйти</button><theme-switch></theme-switch></div></div><main id="content" class="wizard stack"></main>`;
    return management('setup', await api('halls'));
  }
  const page = path[1] || 'calendar';
  app.innerHTML = `<div class="layout"><aside class="side">${brand}<nav>${Object.entries(links)
    .map(([k, v]) => `<a class="${page === k ? 'on' : ''}" href="/admin/${k}">${icon(k)}${v}</a>`)
    .join(
      '',
    )}</nav><div class="foot"><a href="/client">${icon('user')}Кабинет клиента</a><a href="/b/${c.slug}">${icon('out')}Страница записи</a></div></aside>
 <div class="work"><header class="spread top"><div class="rowx"><button class="mobile iconbtn" id="menu" aria-label="Меню">${icon('menu')}</button><strong>${esc(c.displayName)}</strong></div><div class="rowx">
 <button class="smallbtn alt desktop" data-copy="${location.origin}/b/${c.slug}">Скопировать ссылку</button>
 <button class="avatar" id="profile" aria-label="Профиль">${esc(me.fullName[0])}</button><theme-switch></theme-switch></div></header>
 <main id="content" class="bodyx"><div class="loading">Загрузка…</div></main></div></div>`;
  $('#menu').onclick = (e) => {
    e.stopPropagation();
    $('.side').classList.add('open');
  };
  document.addEventListener('click', (e) => {
    if (!e.target.closest('.side')) $('.side')?.classList.remove('open');
  });
  $('#profile').onclick = () =>
    show(
      'Мой профиль',
      `<div class="stack"><div>${esc(me.fullName)}<p>${esc(me.phoneNumber)}</p></div><a class="btnx alt" href="/client">Зайти как клиент</a><button data-logout>Выйти</button></div>`,
    );
  const halls = ['company', 'integration'].includes(page) ? [] : await api('halls');
  if (['calendar', 'list'].includes(page)) return calendar(halls, page);
  await management(page, halls);
}
document.addEventListener('click', (e) => {
  if (e.target.closest('[data-login]')) login();
  if (e.target.closest('[data-register]')) login(true);
});
start().catch((e) => {
  app.innerHTML = `<div class="normal stack py-5"><div class="spread">${brand}<theme-switch></theme-switch></div><div class="err"></div><a href="/">На главную</a></div>`;
  problem(e, app);
});
