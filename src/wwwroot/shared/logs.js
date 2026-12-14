// The only fetches are explicit user actions: open the log viewer or submit its filters.
function showLogs(name, cacheId, load, available = true) {
  const dialog = document.createElement('dialog');
  dialog.className = 'log-view';
  dialog.innerHTML = `
    <div class="log-head"><strong></strong><button type="button" aria-label="关闭">×</button></div>
    <form><input aria-label="日志日期" type="date"><select aria-label="日志类型">
      <option value="">全部类型</option><option>网络</option><option>组网</option>
      <option>应用</option><option>系统</option><option>操作</option>
    </select><button>查看日志</button></form>
    <div class="log-meta" role="status"></div><ol></ol>
    <div class="log-foot"><span>设备当地时间 · 最多 200 条</span><button type="button">清除缓存</button></div>`;
  const q = s => dialog.querySelector(s);
  q('strong').textContent = name + ' · 日志';
  q('.log-head button').onclick = () => dialog.close();
  const key = 'reconnect.events.v1:' + cacheId;
  function render(data, prefix) {
    const list = q('ol');
    list.replaceChildren();
    const entries = data?.entries || [];
    const note = data ? [data.date || '最近 30 天', data.type || '全部类型',
      new Date(data.fetched).toLocaleString('zh-CN') + ' 获取'].join(' · ') : '';
    q('.log-meta').textContent = prefix + note;
    for (const entry of entries) {
      const li = document.createElement('li');
      const label = document.createElement('span');
      label.textContent = entry.date + '  ' + entry.time + '  ·  ' + entry.type;
      li.append(label, document.createTextNode(entry.message));
      list.append(li);
    }
    if (!entries.length) list.textContent = data ? '没有符合条件的记录' : '暂无日志';
    list.scrollTop = 0;
  }
  function fallback(reason) {
    let data;
    try { data = JSON.parse(localStorage.getItem(key)); } catch {}
    render(data, reason + (data ? ' · 上次缓存 · ' : ''));
  }
  async function view(event) {
    event?.preventDefault();
    if (!available) return fallback('当前无法连接设备');
    const date = q('input').value;
    const type = q('select').value;
    const button = q('form button');
    if (button.disabled) return;
    button.disabled = true;
    q('.log-meta').textContent = '正在获取日志…';
    try {
      const result = await load(date, type);
      if (!dialog.open) return;
      if (!Array.isArray(result.entries)) throw Error('请更新被控端');
      const data = { ...result, date, type };
      render(data, '');
      try { localStorage.setItem(key, JSON.stringify(data)); }
      catch { q('.log-meta').textContent += ' · 未能缓存'; }
    } catch (err) {
      if (dialog.open) fallback(err instanceof TypeError ? '设备暂时不可达' : err.message || '获取失败');
    } finally { button.disabled = false; }
  }
  q('form').onsubmit = view;
  q('.log-foot button').onclick = () => {
    localStorage.removeItem(key);
    render(null, '本机日志缓存已清除');
  };
  dialog.onclose = () => dialog.remove();
  document.body.append(dialog);
  dialog.showModal();
  view();
}
