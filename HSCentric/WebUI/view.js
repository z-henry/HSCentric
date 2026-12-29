export const $ = (id) => document.getElementById(id);
export const escape = (value) => String(value ?? '').replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' })[c]);
export const time = (value) => value ? new Date(value).toLocaleTimeString('zh-CN', { hour12: false }) : '—';
export const range = (task) => task ? `${task.start.slice(0, 5)}–${task.stop.slice(0, 5)}${task.stop < task.start ? ' 次日' : ''}` : '未配置时段';
let toastTimer;
export function toast(message) { $('toast').textContent = message; $('toast').hidden = false; clearTimeout(toastTimer); toastTimer = setTimeout(() => $('toast').hidden = true, 6000); }
export function showError(id, message) { $(id).textContent = message; $(id).hidden = !message; }
export function confirmAction(title, message, accept = '确认') {
  $('confirm-title').textContent = title; $('confirm-copy').textContent = message; $('confirm-accept').textContent = accept;
  const dialog = $('confirm-dialog'); dialog.returnValue = ''; dialog.showModal();
  dialog.querySelector('[value="cancel"]').focus();
  return new Promise(resolve => dialog.addEventListener('close', () => resolve(dialog.returnValue === 'confirm'), { once: true }));
}
// The API sends the scheduler's local time with its offset. Keep that clock on remote browsers.
const resumeTime = a => escape(a.pauseUntil?.slice(0, 19).replace('T', ' '));
function rewardTrack(account) {
  const progress = account.gameStatus?.progress;
  if (!progress && account.running) return '未知';
  const level = progress?.level ?? account.level, xp = progress?.xp ?? account.xp;
  const required = progress?.xpRequired > 0 ? ` / ${progress.xpRequired}` : '';
  return level == null || xp == null ? '未知' : `${level} 级 · ${xp}${required} XP`;
}
const stamp = value => value?.slice(0, 16).replace('T', ' ') || '—';
function eventProgress(a, detail = false) {
  const e = a.eventTrack;
  if (!e) return a.running ? '等待读取' : '暂无记录';
  if (e.state === 'None') return '无活动';
  const done = e.level >= e.maxLevel;
  const progress = e.state === 'Selecting' ? '待选路线' :
    `${e.level} / ${e.maxLevel} 级${done ? ' · 已满' : ''}`;
  const xp = !done && e.xpRequired > 0 ? `${e.xp} / ${e.xpRequired} XP` : '';
  const label = `${a.eventLive ? '' : '上次 · '}${e.name}`;
  if (detail) return escape([label, progress, xp, !a.eventLive && stamp(a.eventObservedAt)].filter(Boolean).join(' · '));
  return `<span>${escape(progress)}${xp ? ' · ' + escape(xp) : ''}</span><small>${escape(label)}</small>`;
}
function nextEvent(a) {
  const e = a.nextEvent;
  if (!e) return '';
  const source = /^\d{5,10}$/.test(e.newsId)
    ? `<a href="https://hs.blizzard.cn/news/${e.newsId}/index.html" target="_blank" rel="noreferrer">国服公告</a>` : '游戏日历';
  return `<span class="reward-info">下期活动 <strong>${escape(e.name)} · ${escape(stamp(e.startUtc))}</strong> · ${source}${e.newsId && a.sleeping ? '（预计恢复时间）' : ''}</span>`;
}
function renderState(a) {
  const kind = a.pauseKind === 'suspended' ? 'suspended' : a.pauseKind === 'manual' ? 'manual' :
    !a.enable ? 'off' : a.running && a.gameStatus?.fresh && a.gameStatus.login === 'LoggedIn' ? 'running' : 'waiting';
  const title = a.pauseUntil ? ` title="中控将于 ${resumeTime(a)} 恢复调度"` : a.sleeping ? ` title="${escape(a.rewardReason)}"` : '';
  return `<span class="state ${kind}"${title}>${escape(a.status)}</span>`;
}
export function renderAccounts(accounts, selected, loaded) {
  const focused = document.activeElement?.dataset.account;
  const query = $('search').value.toLocaleLowerCase(); const filter = $('filter').value;
  const visible = accounts.filter(a => `${a.id} ${a.currentTask?.mode || ''}`.toLocaleLowerCase().includes(query))
    .filter(a => filter === 'all' || filter === a.pauseKind || filter === 'enabled' && a.enable ||
      filter === 'disabled' && !a.enable && !a.pauseKind || filter === 'running' && a.running);
  $('account-count').textContent = accounts.length;
  $('list-summary').textContent = `${accounts.filter(a => a.enable).length} 个启用 · ${accounts.filter(a => a.running).length} 个运行中`;
  const rows = $('account-rows');
  const ids = visible.map(a => a.id);
  if (JSON.stringify([...rows.children].map(row => row.dataset.account)) !== JSON.stringify(ids))
    rows.innerHTML = visible.map(a => `<tr tabindex="0" data-account="${escape(a.id)}" aria-controls="account-controls statistics-reveal"><th scope="row"></th><td></td><td></td><td class="data"></td><td class="numeric data"></td><td class="numeric event-progress"></td><td class="numeric data"></td></tr>`).join('');
  visible.forEach((a, index) => {
    const row = rows.children[index], stats = a.todayStats;
    row.classList.toggle('selected', a.id === selected); row.setAttribute('aria-expanded', String(a.id === selected));
    const cells = row.children;
    cells[0].textContent = a.id;
    cells[1].innerHTML = renderState(a);
    cells[2].textContent = a.currentTask?.mode || '—'; cells[3].textContent = range(a.currentTask);
    cells[4].textContent = rewardTrack(a);
    cells[5].innerHTML = eventProgress(a);
    cells[5].title = a.eventTrack?.name ? a.eventTrack.name + ' · ' + stamp(a.eventObservedAt) : '';
    const rate = n => Number(n || 0).toLocaleString('zh-CN');
    cells[6].textContent = stats?.rate == null ? '—' : [stats.battleRate, stats.questRate, stats.otherRate].map(rate).join(' + ')
      + (stats.achievementXp ? ` + ${rate(stats.achievementRate)} 成就` : '')
      + (stats.unknownXp ? ` + ${rate(stats.unknownRate)} 未知` : '');
  });
  $('list-empty').hidden = visible.length > 0;
  if (!visible.length) $('list-empty').innerHTML = `<div class="empty-rule" aria-hidden="true"></div><h3>${!loaded ? '正在读取账号' : accounts.length ? '没有匹配的账号' : '还没有账号编排'}</h3><p>${!loaded ? '连接本机后端，加载运行配置。' : accounts.length ? '换个关键词，或将状态切回「全部状态」。' : '添加第一个账号，设置连接信息和每日运行时段。'}</p>${loaded && !accounts.length ? '<button class="primary" data-add>添加第一个账号</button>' : ''}`;
  if (focused) [...$('account-rows').querySelectorAll('[data-account]')].find(el => el.dataset.account === focused)?.focus({ preventScroll: true });
}
const seconds = text => text.split(':').reduce((total, v, i) => total + Number(v) * [3600, 60, 1][i], 0);
function timeline(tasks, now) {
  const rects = tasks.flatMap((t, i) => {
    const start = seconds(t.start) / 86400 * 480, stop = seconds(t.stop) / 86400 * 480;
    return (stop < start ? [[start, 480 - start], [0, stop]] : [[start, stop - start]])
      .map(([x, w]) => `<rect data-action="edit-task" data-index="${i}" x="${x}" y="20" width="${Math.max(w, 1)}" height="16" class="segment segment-${i % 3}"><title>${escape(t.mode)} ${escape(range(t))}</title></rect>`);
  }).join('');
  const date = new Date(now), current = (date.getHours() * 3600 + date.getMinutes() * 60 + date.getSeconds()) / 86400 * 480;
  return `<svg class="timeline" viewBox="0 0 480 44" preserveAspectRatio="none" role="img" aria-label="每日时段分布，详细时段见下方列表"><path class="timeline-base" d="M0 28H480"/>${rects}<path class="now-line" d="M${current} 12v30"/><circle class="now-dot" cx="${current}" cy="10" r="3"/></svg><div class="timeline-labels data" aria-hidden="true"><span>00:00</span><span>06:00</span><span>12:00</span><span>18:00</span><span>24:00</span></div>`;
}
export function renderDetail(account, now, safeMode) {
  if (!account) {
    $('account-detail').innerHTML = '<div class="empty detail-empty"><h2>从一个账号开始</h2><p>选择已有账号，核对每日时段；<br>或添加账号，建立第一份运行编排。</p><svg class="empty-timeline" viewBox="0 0 280 50" aria-hidden="true"><path d="M0 25h280M0 19v12M70 19v12M140 19v12M210 19v12M280 19v12"/></svg></div>'; return;
  }
  const focused = document.activeElement;
  const focusedAction = focused?.matches('button[data-action]') ? focused.dataset.action : null;
  const focusedIndex = focused?.dataset.index;
  const focusedSummary = focused?.matches('.maintenance summary');
  const suspended = account.pauseKind === 'suspended';
  const game = account.gameStatus;
  const connection = !account.running ? '未运行' : game?.fresh ? '已连接' : game?.connected ? '上报超时' : '未连接';
  const toggle = account.enable ? '停用调度' : account.pauseKind ? '恢复调度' : '启用调度';
  $('account-detail').innerHTML = `<div class="detail-heading"><div><h2>${escape(account.id)}</h2>${renderState(account)}</div><button data-action="edit">编辑配置</button><button data-action="collapse" class="quiet" aria-label="取消选择并收起账号详情">收起</button></div>
    ${account.pauseUntil ? `<p class="pause-until">${suspended ? '检测到封禁，暂停 24 小时。' : '已手动暂停。'}中控将于 <time datetime="${escape(account.pauseUntil)}">${resumeTime(account)}</time> 恢复调度。</p>` : ''}
    <div class="account-facts"><span>${account.running ? '当前战令' : '战令记录'} <strong>${escape(rewardTrack(account))}</strong></span><span title="HSCentric.Probe">探针状态 <strong>${connection}</strong></span>
      <span class="reward-info">活动通行证 <strong>${eventProgress(account, true)}</strong></span>
      ${account.rewardSleep ? `<span class="reward-info">自动休眠已开启 · <strong>${escape(account.rewardReason)}</strong></span>` : ''}
      ${nextEvent(account)}
      ${account.calendarError ? `<span class="reward-info">${escape(account.calendarError)}</span>` : ''}
      ${game?.lastFrameAt ? `<span>最近上报 <strong class="data">${time(game.lastFrameAt)}</strong></span>` : ''}
      ${game?.rating != null ? `<span>酒馆评分 <strong class="data">${escape(game.rating)}</strong></span>` : ''}
      ${account.pvpRate != null || account.currentTask?.mode === 'PVP' ? `<span>佣兵 PVP <strong class="data">${escape(account.pvpRate ?? '未知')}</strong></span>` : ''}
      ${account.classicRate || ['标准', '狂野', '经典', '幻变'].includes(account.currentTask?.mode) ? `<span>天梯段位 <strong>${escape(account.classicRate || '未知')}</strong></span>` : ''}
      ${game?.matches != null ? `<span>本次结算 <strong class="data">${escape(game.matches)} 场</strong></span>` : ''}
      ${game?.errorCode ? `<span>错误码 <strong>${escape(game.errorCode)}</strong></span>` : ''}
      ${account.todayStats?.unknownXp ? `<span>今日来源未知 <strong class="data">${escape(account.todayStats.unknownXp)} XP</strong></span>` : ''}
    </div>
    <div class="schedule-title"><h3>每日时段</h3><span>${account.tasks.length} 段编排</span></div>${timeline(account.tasks, now)}
    <ol class="schedule-list">${account.tasks.map((t, i) => `<li><button data-action="edit-task" data-index="${i}"><span class="data">${escape(range(t))}</span><strong>${escape(t.mode)}</strong><small>${escape(t.mode === '酒馆' ? '酒馆模式' : `${t.teamName} · ${t.strategyName}`)}</small></button></li>`).join('')}</ol>
    ${account.switchTask ? '<p class="switch-note">已启用达标后自动换模式</p>' : ''}
    ${account.wakeTime && new Date(account.wakeTime).getFullYear() > 2000 && account.currentTask?.mode === '挂机收菜' ? `<p class="switch-note">收菜唤醒 ${time(account.wakeTime)}</p>` : ''}
    <div class="account-actions"><button data-action="${account.enable ? 'disable' : 'enable'}" class="${account.enable ? '' : 'primary'}">${toggle}</button><button data-action="start" ${suspended ? 'disabled title="封禁暂停期间不能启动"' : safeMode ? 'disabled title="安全模式不启动游戏"' : ''}>启动一次</button><button data-action="pause" ${suspended ? 'disabled title="封禁暂停期间不能缩短为 8 小时"' : ''}>暂停 8 小时</button></div>
    <details class="maintenance"><summary>插件与维护</summary><div><button data-action="deploy" ${safeMode ? 'disabled' : ''}>部署插件配置</button><button data-action="backup">备份插件配置</button><button data-action="disable-plugin" ${safeMode ? 'disabled' : ''}>关闭插件</button><button data-action="reset-xp">重置经验效率</button><button data-action="delete" class="danger quiet">移除账号</button></div></details>`;
  if (focusedAction) [...$('account-detail').querySelectorAll('button[data-action]')].find(el => el.dataset.action === focusedAction && el.dataset.index === focusedIndex)?.focus({ preventScroll: true });
  else if (focusedSummary) $('account-detail').querySelector('.maintenance summary')?.focus({ preventScroll: true });
}
export function filteredLogs(logs) {
  switch ($('log-filter').value) {
    case 'all': return logs;
    case 'Error': return logs.filter(l => l.level === 'Error');
    default: return logs.filter(l => l.level === 'Info' || l.level === 'Error');
  }
}
export function renderLogs(logs, autoScroll) {
  const filtered = filteredLogs(logs);
  $('log-status').textContent = `显示 ${filtered.length} / ${logs.length} 条${autoScroll ? '' : ' · 已暂停滚动，继续接收'}`;
  $('log-download').disabled = !filtered.length;
  const names = { Info: '信息', Error: '错误', Debug: '调试' };
  $('log-lines').innerHTML = filtered.length ? filtered.map(l => `<li class="log-line ${l.level === 'Error' ? 'log-error' : ''}"><time>${time(l.time)}</time><span class="log-level">${names[l.level] || escape(l.level)}</span><span>${escape(l.message)}</span></li>`).join('') : '<li class="log-empty">当前没有符合条件的运行记录。</li>';
  if (autoScroll) { const container = $('log-lines').parentElement; container.scrollTop = container.scrollHeight; }
}
