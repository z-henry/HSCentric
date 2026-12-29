import { connect, request } from './api.js';
import { $, escape } from './view.js';

const DAY = 86400000;
const OFFSET = 8 * 3600000;
const phases = { active: '进行中', upcoming: '即将开始', ended: '已结束' };
let data, filter = 'all', timer, sequence = 0, manual = false;
let lastChart = '';
const day = value => Math.floor((Date.parse(value) + OFFSET) / DAY);
const two = value => String(value).padStart(2, '0');
function date(n, year = false) {
  const d = new Date(n * DAY);
  return (year ? d.getUTCFullYear() + '/' : '') + two(d.getUTCMonth() + 1) + '/' + two(d.getUTCDate());
}
function stamp(value) {
  const d = new Date(Date.parse(value) + OFFSET);
  return date(day(value), true) + ' ' + [d.getUTCHours(), d.getUTCMinutes(), d.getUTCSeconds()].map(two).join(':');
}
function phase(event) {
  const now = Date.parse(data.now);
  return now >= Date.parse(event.end) ? 'ended' : now < Date.parse(event.start) ? 'upcoming' : 'active';
}
function relative(event, today) {
  const ended = event.phase === 'ended';
  const starts = event.phase === 'upcoming';
  const days = Math.abs((starts ? event.first : event.last) - today);
  const when = days === 0 ? '今天' : days === 1 ? (ended ? '昨天' : '明天') : days + (ended ? ' 天前' : ' 天后');
  return when + (starts ? '开始' : '结束');
}

// All lanes and the axis use one scale, even when the list is filtered.
function chart(events, shown) {
  const today = day(data.now);
  const first = Math.min(today, ...events.map(e => e.first));
  const last = Math.max(today, ...events.map(e => e.last));
  const span = last - first;
  const step = [1, 2, 3, 7, 14, 21, 28, 42, 56].find(n => span <= 7 * n) || Math.ceil(span / 7);
  const x = n => 6 + 88 * (n - first) / span;
  const cursor = x(today);
  let grid = '', labels = '';
  for (let n = first, i = 0; n <= last; n += step, i++) {
    const at = x(n);
    const distance = Math.abs(at - cursor);
    grid += `<line x1="${at}%" x2="${at}%" y2="100%"/>`;
    if (distance > 10) {
      const sparse = i % 2 || distance < 22;
      labels += `<text class="${sparse ? 'minor' : ''}" x="${at}%" y="27">${date(n)}</text>`;
    }
  }
  const marker = `<line class="today-line" x1="${cursor}%" x2="${cursor}%" y2="100%"/>`;
  const axis = `<div class="event-axis" aria-hidden="true"><span>活动名称与公告日期</span>
    <svg>${labels}<text class="today-label" x="${cursor}%" y="27">今天</text><circle cx="${cursor}%" cy="42" r="3"/></svg></div>`;
  const rows = shown.map(e => {
    const duration = e.last - e.first;
    const width = x(e.last) - x(e.first);
    const version = e.source?.match(/\b\d+\.\d+(?:\.\d+)?(?=\s*补丁)/)?.[0];
    const source = /^[0-9]{5,10}$/.test(e.newsId)
      ? `<a href="https://hs.blizzard.cn/news/${e.newsId}/index.html" target="_blank" rel="noopener noreferrer"
          title="${escape(e.source || '查看国服公告')}" aria-label="${escape(e.name)}的国服公告，在新标签页打开">${version ? version + ' ' : ''}公告 <span aria-hidden="true">↗</span></a>` : '';
    const start = date(e.first, true);
    const end = date(e.last, true);
    const range = start + ' – ' + (start.slice(0, 4) === end.slice(0, 4) ? end.slice(5) : end);
    return `<li class="event-row ${e.phase}">
      <div class="event-detail">
        <div class="event-heading"><h3>${escape(e.name)}</h3><span class="state">${phases[e.phase]}</span></div>
        <div class="event-sub"><span class="data">${range}</span>${source}</div>
      </div>
      <div class="event-lane">
        <svg aria-hidden="true">${grid}
          <rect class="bar" x="${x(e.first)}%" width="${width}%" y="50%" height="24" rx="4" transform="translate(0,-12)"/>
          ${marker}
        </svg>
      </div>
      <div class="event-duration"><strong>${relative(e, today)}</strong><span>共 ${duration} 天</span></div>
    </li>`;
  });
  return axis + '<ol>' + rows.join('') + '</ol>';
}

function renderList() {
  if (!data) return;
  const events = data.events.map(e => ({ ...e, phase: phase(e), first: day(e.start), last: day(e.end) }));
  const shown = events.filter(e => filter === 'all' || e.phase === filter);
  for (const button of $('filters').children) {
    const name = button.dataset.filter;
    button.setAttribute('aria-pressed', String(name === filter));
    button.querySelector('span').textContent = name === 'all' ? events.length : events.filter(e => e.phase === name).length;
  }
  $('empty').hidden = shown.length > 0;
  $('chart').hidden = !shown.length;
  if (!shown.length) {
    $('empty').querySelector('h3').textContent = events.length ? '没有符合条件的活动' :
      data.refreshing ? '正在抓取公告…' : data.updatedAt ? '近期公告中未识别到活动' : '暂无活动记录';
    $('empty').querySelector('p').textContent = events.length ? '选择「全部」查看其他活动。' :
      data.safeMode ? '安全模式下只显示本地缓存。' : data.refreshing ? '抓取完成后自动更新。' : '可点击「重新抓取」检查最新公告。';
    return;
  }
  const html = chart(events, shown);
  if (html !== lastChart) {
    $('chart').innerHTML = html;
    lastChart = html;
  }
}
function busy(value) {
  $('timeline').setAttribute('aria-busy', String(value));
  $('refresh').disabled = value || !data || data.safeMode;
  $('refresh').classList.toggle('running', value);
  $('refresh').querySelector('span').textContent = value ? '抓取中…' : '重新抓取';
}
function render() {
  busy(data.refreshing);
  $('date').textContent = '国服活动通行证 · ' + date(day(data.now), true) + ' · 北京时间';
  $('updated').textContent = data.updatedAt ? stamp(data.updatedAt) : '暂无记录';
  $('next').textContent = data.nextAt ? stamp(data.nextAt) : data.automatic ? '即将抓取' : '未启用';
  $('wiki').textContent = !data.updatedAt ? '' : data.wikiAvailable ? '· Wiki 已核对' : '· Wiki 暂不可用';
  $('automatic').textContent = data.safeMode ? '安全模式下只读缓存。' :
    data.automatic ? '每 6 小时自动抓取一次。' : '有账号开启战令满级自动休眠后，将自动抓取。';
  $('calendar-warning').hidden = !data.error;
  $('calendar-warning').textContent = data.error ? data.error + (data.updatedAt ? '。当前显示上次成功抓取的结果。' : '。') : '';
  $('status').textContent = data.refreshing ? '正在读取公开公告' : data.safeMode ? '安全模式' :
    data.error ? '抓取失败' : data.cached ? '本地缓存' : manual ? `抓取完成，共 ${data.events.length} 项活动` : '';
  if (!data.refreshing) manual = false;
  renderList();
}

async function load(refresh = false) {
  clearTimeout(timer);
  const ticket = ++sequence;
  if (refresh) {
    manual = true;
    busy(true);
    $('status').textContent = '正在读取公开公告';
  }
  try {
    if (!data || refresh) {
      const meta = await connect();
      if (ticket !== sequence) return;
      $('app-version').textContent = '中控 · ' + meta.version;
    }
    const result = await (refresh ? request('/calendar/refresh', { method: 'POST', body: {} }) : request('/calendar'));
    if (ticket !== sequence) return;
    data = result;
    $('connection-error').hidden = true;
    render();
    timer = setTimeout(() => load(), data.refreshing ? 1200 : 60000);
  } catch (error) {
    if (ticket !== sequence) return;
    manual = false;
    busy(false);
    $('connection-error').hidden = false;
    $('connection-error').querySelector('span').textContent = error.message;
    $('status').textContent = data ? '保留上次结果' : '';
    if (!data) $('empty').querySelector('h3').textContent = '日历暂不可用';
  }
}
$('filters').addEventListener('click', event => {
  const button = event.target.closest('button');
  if (button) { filter = button.dataset.filter; renderList(); }
});
$('refresh').addEventListener('click', () => load(true));
$('retry').addEventListener('click', () => load());
load();
