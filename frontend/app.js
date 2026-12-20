import { drawChart } from './chart.js';

const byId = id => document.getElementById(id);
const pages = [...document.querySelectorAll('nav [data-page]')];
const numberFormat = new Intl.NumberFormat('ru-RU', { maximumFractionDigits: 2 });
const dateFormat = new Intl.DateTimeFormat('ru-RU', { dateStyle: 'short', timeStyle: 'medium' });
const formatNumber = (value, unit = '', fallback = '—') =>
  Number.isFinite(value) ? numberFormat.format(value) + unit : fallback;
const formatTime = value => value ? dateFormat.format(new Date(value)) : '—';

let activePage;
let state;
let operatorToken = '';
let pageRequests;
let chartReadings = new Map();
let chartReady = false;
let chartPoints = [];

async function api(url, options = {}) {
  const response = await fetch('/api/' + url, {
    ...options,
    signal: AbortSignal.any([AbortSignal.timeout(5500), ...(options.signal ? [options.signal] : [])]),
  });
  if (!response.ok) {
    const message = {
      400: 'Проверьте значения полей.',
      401: 'Токен оператора неверен.',
      403: 'У токена нет прав на изменение лимита.',
    }[response.status] ?? 'Не удалось получить ответ от API. Проверьте запуск backend.';
    throw new Error(message);
  }
  return response.json();
}

function setBadge(id, label, tone) {
  const badge = byId(id);
  badge.className = 'badge ' + tone;
  badge.lastElementChild.textContent = label;
}

function renderState(apiFailed = false) {
  const isOnline = !apiFailed && state?.connection === 'online';
  const current = isOnline ? state.currentRmsA : null;
  const load = current == null ? null : state.loadPercent;
  const hasWarning = !apiFailed && state?.warningActive;
  const [label, tone] = current == null ? ['Нет данных', 'neutral']
    : load >= 100 ? ['Лимит достигнут', 'danger']
    : hasWarning ? ['Предупреждение', 'warning']
    : ['Нормальная нагрузка', 'normal'];

  setBadge('connection', apiFailed ? 'API недоступен' : isOnline ? 'Устройство онлайн'
    : state?.connection === 'offline' ? 'Устройство офлайн' : 'Ожидание устройства',
  isOnline ? 'normal' : 'neutral');
  setBadge('load-status', label, tone);
  byId('device-id').textContent = state?.deviceId ?? 'Устройство';
  byId('demo').hidden = state?.deviceId !== 'powerlimit-demo';
  byId('current').textContent = formatNumber(current, ' А', 'Нет данных');
  byId('load').textContent = formatNumber(load, '%');
  byId('limit').textContent = formatNumber(state?.limitA, ' А');
  byId('reserve').textContent = formatNumber(current == null ? null : state.reserveA, ' А');
  byId('active-warning').hidden = !hasWarning || tone === 'warning';
  byId('load-track').className = 'track ' + tone;
  byId('load-fill').style.width = Math.max(0, Math.min(100, load ?? 0)) + '%';
  byId('received').textContent = state?.receivedAt
    ? 'Последнее измерение · ' + formatTime(state.receivedAt) : 'Ожидание измерения';
}

async function pollState() {
  const started = Date.now();
  try {
    state = await api('state');
    const recovered = !byId('api-error').hidden;
    byId('api-error').hidden = true;
    renderState();
    if (recovered && activePage === 'charts' && !chartReady) refreshChart();
    if (activePage === 'charts' && chartReady) {
      if (state.connection === 'online' && state.receivedAt) {
        chartReadings.set(state.receivedAt, state.currentRmsA);
      }
      renderChart();
    }
  } catch {
    byId('api-error').textContent = 'Связь с API потеряна. Переподключение выполняется автоматически.';
    byId('api-error').hidden = false;
    renderState(true);
  } finally {
    setTimeout(pollState, Math.max(0, 1000 - (Date.now() - started)));
  }
}

function renderChart() {
  const now = Date.now();
  const from = now - Number(byId('chart-range').value) * 60_000;
  const readings = [];
  for (const [timestamp, value] of chartReadings) {
    const time = Date.parse(timestamp);
    if (time < from) chartReadings.delete(timestamp);
    else readings.push({ time, value });
  }
  readings.sort((a, b) => a.time - b.time);
  chartPoints = drawChart(byId('chart'), readings, from, now, state?.limitA);
  const recent = readings.findLast(reading => reading.value != null);
  byId('chart-message').textContent = recent
    ? 'Последнее измерение тока · ' + formatNumber(recent.value, ' А') + ' · ' + formatTime(recent.time)
    : 'В этом периоде нет измерений тока.';
}

async function loadChart() {
  const signal = pageRequests.signal;
  chartReady = false;
  byId('chart-point').hidden = true;
  byId('chart').hidden = true;
  byId('chart-message').textContent = 'Загрузка графика…';
  const range = Number(byId('chart-range').value);
  const chartFrom = Date.now() - range * 60_000;
  const readings = new Map();
  try {
    let cursor = null;
    do {
      const query = new URLSearchParams({ from: new Date(chartFrom).toISOString(), limit: 1000 });
      if (cursor != null) query.set('beforeId', cursor);
      const result = await api('history?' + query, { signal });
      for (const reading of result.items) readings.set(reading.receivedAt, reading.currentRmsA);
      cursor = result.nextBeforeId;
    } while (cursor != null && !signal.aborted);
    if (signal.aborted) return;
    chartReadings = readings;
    chartReady = true;
    byId('chart').hidden = false;
    renderChart();
  } catch (error) {
    if (!signal.aborted) byId('chart-message').textContent = error.message;
  }
}

function addRow(body, cells) {
  const row = body.insertRow();
  for (const value of cells) {
    const cell = row.insertCell();
    cell.textContent = value;
  }
}

const tables = {
  history: {
    endpoint: 'history',
    empty: 'За выбранный период измерений нет.',
    cells: item => [formatTime(item.receivedAt), formatNumber(item.currentRmsA, '', 'Нет данных'),
      item.status === 'ok' ? 'Получено' : 'Ошибка' + (item.errorCode ? ' · ' + item.errorCode : '')],
  },
  warnings: {
    endpoint: 'history/warnings',
    empty: 'Предупреждений пока нет.',
    cells: item => [formatTime(item.openedAt), formatTime(item.closedAt),
      formatNumber(item.openedCurrentA), formatNumber(item.openedLimitA), item.closedAt ? 'Закрыто' : 'Активно'],
  },
};

async function loadTable(name, append = false) {
  const table = tables[name];
  table.request?.abort();
  const controller = new AbortController();
  table.request = controller;
  const signal = AbortSignal.any([controller.signal, pageRequests.signal]);
  const body = byId(name + '-body');
  const message = byId(name + '-message');
  const more = byId(name + '-more');
  const query = new URLSearchParams({ limit: 50 });

  if (!append) {
    table.cursor = null;
    table.filters = name === 'history' ? new FormData(byId('history-filter')) : new FormData();
    body.replaceChildren();
  }
  more.hidden = true;
  const from = table.filters.get('from');
  const to = table.filters.get('to');
  if (from && to && new Date(from) >= new Date(to)) {
    message.textContent = 'Начало периода должно быть раньше окончания.';
    return;
  }
  for (const [key, value] of table.filters) {
    if (value) query.set(key, new Date(value).toISOString());
  }
  if (table.cursor != null) query.set('beforeId', table.cursor);
  message.textContent = 'Загрузка…';
  try {
    const result = await api(table.endpoint + '?' + query, { signal });
    if (signal.aborted) return;
    for (const item of result.items) addRow(body, table.cells(item));
    table.cursor = result.nextBeforeId;
    message.textContent = body.rows.length ? 'Показано записей · ' + body.rows.length : table.empty;
    more.hidden = table.cursor == null;
  } catch (error) {
    if (signal.aborted) return;
    message.textContent = error.message;
    more.hidden = table.cursor == null;
  }
}

function configuredLimit(value) {
  byId('configured-limit').textContent = 'Текущий лимит · ' + formatNumber(value, ' А');
}

async function loadSettings(signal) {
  byId('configured-limit').textContent = 'Загрузка текущего лимита…';
  try {
    const settings = await api('settings', { signal });
    if (!signal.aborted) configuredLimit(settings.limitA);
  } catch (error) {
    if (!signal.aborted) byId('configured-limit').textContent = error.message;
  }
}

byId('operator-token').addEventListener('input', event => { operatorToken = event.target.value; });
byId('settings-form').addEventListener('submit', async event => {
  event.preventDefault();
  const input = byId('limit-input');
  const message = byId('settings-message');
  const save = byId('settings-save');
  const limitA = input.valueAsNumber;
  const token = operatorToken.trim();
  if (!Number.isFinite(limitA) || limitA <= 0 || !token) {
    message.textContent = 'Введите токен и лимит больше нуля.';
    return;
  }
  save.disabled = true;
  message.textContent = 'Сохранение…';
  try {
    const settings = await api('settings', {
      method: 'PUT',
      headers: { 'Content-Type': 'application/json', Authorization: 'Bearer ' + token },
      body: JSON.stringify({ limitA }),
    });
    configuredLimit(settings.limitA);
    message.textContent = 'Лимит сохранён.';
    if (input.valueAsNumber === limitA) input.value = '';
  } catch (error) {
    message.textContent = error.message;
  } finally {
    save.disabled = false;
  }
});

function navigate() {
  const link = pages.find(item => '#' + item.dataset.page === location.hash) ?? pages[0];
  activePage = link.dataset.page;
  pageRequests?.abort();
  pageRequests = new AbortController();
  for (const page of pages) {
    const selected = page === link;
    page.toggleAttribute('aria-current', selected);
    if (selected) page.setAttribute('aria-current', 'page');
    byId(page.dataset.page).hidden = !selected;
  }
  byId('page-title').textContent = link.textContent.trim().replace(/^\S+\s+/, '');
  document.title = byId('page-title').textContent + ' · PowerLimit';
  if (activePage === 'charts') loadChart();
  if (activePage in tables) loadTable(activePage);
  if (activePage === 'settings') loadSettings(pageRequests.signal);
}

byId('history-filter').addEventListener('submit', event => {
  event.preventDefault();
  loadTable('history');
});
byId('history-filter').addEventListener('reset', () => setTimeout(() => {
  if (activePage === 'history') loadTable('history');
}));
byId('warnings-refresh').addEventListener('click', () => loadTable('warnings'));
for (const name of Object.keys(tables)) byId(name + '-more').addEventListener('click', () => loadTable(name, true));

function refreshChart() {
  pageRequests.abort();
  pageRequests = new AbortController();
  loadChart();
}
byId('chart-range').addEventListener('change', refreshChart);
new ResizeObserver(() => {
  if (activePage === 'charts' && chartReady) renderChart();
}).observe(byId('chart'));
byId('chart').addEventListener('pointermove', event => {
  const point = chartPoints.reduce((closest, candidate) =>
    !closest || Math.abs(candidate.x - event.offsetX) < Math.abs(closest.x - event.offsetX) ? candidate : closest, null);
  const tooltip = byId('chart-point');
  tooltip.hidden = !point;
  if (point) tooltip.textContent = formatTime(point.time) + ' · ' + formatNumber(point.value, ' А');
});
byId('chart').addEventListener('pointerleave', () => { byId('chart-point').hidden = true; });

window.addEventListener('hashchange', navigate);
navigate();
pollState();
