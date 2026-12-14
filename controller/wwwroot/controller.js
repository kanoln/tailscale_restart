'use strict';
const $ = id => document.getElementById(id);
const native = window.ReconnectNative;
const dialog = $('formDialog');
const pending = new Map();
let serial = 0, noticeTimer, paused = false, localDown = false;
let discovering = false, nextDiscovery = 0, probing = false, nextLocal = 0;
const defaults = { interval: 10, timeout: 5, threshold: 3, retry: 15, discovery: 60, port: 9445 };
function read(key, fallback) {
  try { return JSON.parse(localStorage.getItem(key)) ?? fallback; } catch { return fallback; }
}
const settings = { ...defaults, ...read('settings', {}) };
const devices = new Map();
const ignored = new Set(read('removed', []));
for (const saved of read('devices', []))
  devices.set(saved.url, { ...saved, failures: 0, state: '待检测', next: 0 });

function notice(message) {
  clearTimeout(noticeTimer);
  $('notice').textContent = message;
  $('notice').hidden = false;
  noticeTimer = setTimeout(() => $('notice').hidden = true, 4800);
}
function save() {
  const snapshot = [...devices.values()].map(({ url, last, data }) => ({ url, last, data }));
  try {
    localStorage.setItem('devices', JSON.stringify(snapshot));
    localStorage.setItem('removed', JSON.stringify([...ignored]));
  } catch { notice('本地存储空间不足，请清除旧日志缓存'); }
}
function address(raw) {
  const base = raw.trim().toLowerCase().replace(/\/$/, '');
  if (!/^https:\/\/[a-z0-9-]+\.[a-z0-9-]+\.ts\.net(:[1-9][0-9]{0,4})?$/.test(base))
    throw Error('请输入完整的 Tailscale Serve HTTPS 地址');
  return new URL(base).origin;
}
window.receive = (id, raw) => {
  const callback = pending.get(id);
  pending.delete(id);
  if (callback) callback(raw);
};
async function transport(payload) {
  const timeout = (payload.op === 'restart' ? 185 : settings.timeout + 2) * 1000;
  if (native) return new Promise((resolve, reject) => {
    const id = ++serial;
    const timer = setTimeout(() => { pending.delete(id); reject(Error('请求超时')); }, timeout);
    pending.set(id, raw => {
      clearTimeout(timer);
      if (raw) resolve(JSON.parse(raw));
      else reject(Error('无法连接设备'));
    });
    native.request(id, JSON.stringify(payload));
  });
  const response = await fetch('/call', {
    method: 'POST', redirect: 'error', body: JSON.stringify(payload),
    headers: {'Content-Type':'application/json','X-Reconnect-Local':'1'},
    signal: AbortSignal.timeout(timeout)
  });
  if (!response.ok) throw Error('无法连接设备');
  return response.json();
}
async function api(op, d, args = {}) {
  const reply = await transport({op, port: settings.port, timeout: settings.timeout,
    url: d?.url, key: d?.key, ...args});
  if (op === 'local') return reply;
  let data;
  try { data = JSON.parse(reply.body); } catch { data = {}; }
  if (reply.status !== 200) {
    const message = ({401:'需要密钥',403:'无访问权限',404:'请检查被控端版本'})[reply.status];
    throw Object.assign(Error(message || data?.message || '管理服务异常'), { status:reply.status });
  }
  if (op === 'status' && (data?.agent !== 'reconnect-v1' || !Array.isArray(data.targets) || !data.deviceName))
    throw Object.assign(Error('请更新被控端'), {status: 409});
  return data;
}

function active() { return !paused && !document.hidden; }
function online(d) { return !localDown && d.state === '在线'; }
async function check(d, candidate = false) {
  if (d.checking || d.busy) return;
  const start = Date.now();
  d.checking = true;
  try {
    const data = await api('status', d);
    if (candidate) {
      if (ignored.has(d.url) || devices.has(d.url)) return;
      devices.set(d.url, d);
    }
    d.data = data;
    d.ms = Date.now() - start;
    d.last = Date.now();
    d.state = '在线';
    d.failures = 0;
    save();
  } catch (err) {
    if (candidate || localDown) return;
    if (err.status) {
      d.state = [401,403,404,409].includes(err.status) ? err.message : '管理服务异常';
      if (err.status === 401) d.key = '';
    } else {
      d.failures++;
      d.state = d.failures >= settings.threshold ? '暂不可达' : '正在重试';
    }
  } finally {
    d.checking = false;
    d.next = Date.now() + (online(d) ? settings.interval : settings.retry) * 1000;
    if (devices.has(d.url)) render();
  }
}
async function localCheck() {
  if (probing) return;
  probing = true;
  try {
    const info = await api('local');
    const before = localDown;
    localDown = info.network === false || info.connected === false || info.vpn === false;
    $('network').textContent = info.network === false ? '本机网络不可用 · 已保留上次状态' :
      info.connected === false ? '本机 Tailscale 未连接 · 已保留上次状态' :
      info.connected ? '本机 Tailscale 已连接' :
      info.vpn ? '本机 VPN 已连接' : '未检测到 VPN，请连接 Tailscale';
    if (before !== localDown) {
      for (const d of devices.values()) { d.state = '待检测'; d.next = 0; d.failures = 0; }
      nextDiscovery = 0;
    }
    return info.urls || [];
  } catch {
    $('network').textContent = '本机组网状态未知';
    return [];
  } finally {
    probing = false;
    nextLocal = Date.now() + 1000 * settings.interval;
    render();
  }
}
async function discover(localUrls, manual) {
  if (discovering || !active() || localDown) return;
  discovering = true;
  $('find').disabled = true;
  const before = devices.size;
  try {
    const candidates = new Set(localUrls);
    for (const d of devices.values()) {
      if (!active() || !online(d) || d.data.monitor) continue;
      try {
        const info = await api('discovery', d);
        if (!Array.isArray(info.urls)) continue;
        const tail = new URL(d.url).hostname.split('.').slice(1).join('.');
        for (const url of info.urls) {
          const peer = new URL(address(url));
          if (peer.hostname.endsWith('.' + tail) && Number(peer.port || 443) === settings.port)
            candidates.add(peer.origin);
        }
        if (info.urls.length) break;
      } catch {}
    }
    const queue = [...candidates].map(address).filter(url => !devices.has(url) && !ignored.has(url));
    async function worker() {
      while (active() && !localDown && queue.length) await check({url:queue.shift()}, true);
    }
    await Promise.all(Array.from({length:4}, worker));
    if (manual) notice(devices.size > before ? '已添加 ' + (devices.size - before) + ' 台设备' :
      !devices.size && native ? '请先扫码或输入一台被控端的地址' : '未发现新的在线被控端');
  } finally {
    nextDiscovery = Date.now() + settings.discovery * 1000;
    $('find').disabled = false;
    discovering = false;
  }
}
async function tick(force = false, find = false) {
  if (!active()) return;
  const due = Date.now() >= nextDiscovery || find;
  const urls = due || force || Date.now() >= nextLocal ? await localCheck() : [];
  if (!active() || localDown) return;
  const checks = [...devices.values()].filter(d => force || Date.now() >= d.next).map(d => check(d));
  if (due) {
    nextDiscovery = Date.now() + settings.discovery * 1000;
    await Promise.all(checks);
    await discover(urls, find);
  }
}
function el(tag, text, css) {
  const node = document.createElement(tag);
  if (text != null) node.textContent = text;
  if (css) node.className = css;
  return node;
}
function button(text, css, click) {
  const b = el('button', text, css);
  b.type = 'button';
  b.onclick = click;
  return b;
}
const time = value => value ? new Date(value).toLocaleString('zh-CN', {hour12:false}) : '暂无';
function deviceName(d) { return d.data?.deviceName || new URL(d.url).hostname.split('.')[0]; }
function render() {
  $('count').textContent = localDown ? '显示缓存' : [...devices.values()].filter(online).length + ' / ' + devices.size + ' 在线';
  $('empty').hidden = devices.size !== 0;
  const cards = [];
  for (const d of devices.values()) {
    const card = el('article');
    const up = online(d);
    const health = d.data?.health;
    const normal = health === '组网通信正常';
    const state = localDown ? '状态未知' : d.busy ? '操作中' : d.state;
    const color = up ? normal ? 'up' : 'warn' : localDown ? '' : d.state === '暂不可达' ? 'down' : 'warn';
    const title = el('div', null, 'row');
    title.append(el('h2', deviceName(d)), el('span', state, 'badge end ' + color));
    card.append(title);
    const desc = up ? (d.data.monitor ? '只读 · ' : '') + health + ' · ' + d.ms + ' ms' :
      d.last ? '以下为上次状态 · ' + time(d.last) : '尚未取得设备状态';
    card.append(el('p', desc, 'health'));
    if (d.state === '需要密钥') card.append(button('输入本机访问密钥', 'text', () => unlock(d)));
    for (const t of d.data?.targets || []) {
      const row = el('div', null, 'row app');
      const info = el('div');
      info.append(el('b', t.name));
      for (const [label, value] of [['系统服务', t.serviceState], ['桌面程序', t.desktopState]]) {
        if (!value) continue;
        const text = {running:'运行中', stopped:'未运行'}[value] || '状态未知';
        info.append(el('small',label + ' · ' + text, 'state ' + (up ? value : '')));
      }
      row.append(el('span', Array.from(t.name)[0], 'tile'), info);
      if (!d.data.monitor) {
        const action = t.state === 'stopped' ? '启动' : '重启';
        const b = button(action, 'end', () => restart(d,t,action));
        b.disabled = !up || !!d.busy;
        row.append(b);
      }
      card.append(row);
    }
    const foot = el('footer',null,'row');
    foot.append(el('small', up ? new Date(d.last).toLocaleTimeString('zh-CN') + ' 更新' : '实时状态不可用'));
    foot.append(button('查看日志','text end', () => showLogs(deviceName(d), d.url,
      (date,type) => api('logs',d,{date,type}), up)));
    foot.append(button('详情','text', () => details(d)));
    card.append(foot);
    cards.push(card);
  }
  $('devices').replaceChildren(...cards);
}

function modal(title, action, submit, alternate, other) {
  $('title').textContent = title;
  $('fields').replaceChildren();
  $('error').textContent = '';
  $('submit').textContent = action;
  $('alternate').hidden = !alternate;
  $('alternate').textContent = alternate || '';
  $('alternate').onclick = other;
  $('form').onsubmit = event => {
    event.preventDefault();
    try { submit(); } catch (e) { $('error').textContent = e.message; }
  };
  if (!dialog.open) dialog.showModal();
}
function field(label, type, value = '') {
  const wrapper = el('label', label);
  const input = el('input');
  input.type = type;
  input.value = value;
  input.autocomplete = 'off';
  input.required = true;
  wrapper.append(input);
  $('fields').append(wrapper);
  return input;
}
function add(value = '') {
  modal('添加设备','添加', () => {
    const url = address(input.value);
    ignored.delete(url);
    if (!devices.has(url)) devices.set(url, {url, failures:0, next:0, state:'待检测'});
    save();
    dialog.close();
    render();
    nextDiscovery = 0;
    tick(true);
  }, native && '扫码添加', () => native.scan());
  const input = field('被控端的 HTTPS 地址','url',value);
  input.placeholder = 'https://pc.example.ts.net:9445/';
  $('fields').prepend(el('p', native
    ? '在被控电脑浏览器中打开启动窗口里的绿色 HTTPS 地址，点击应用列表下方的“手机扫码添加”。也可直接粘贴该地址。'
    : '粘贴被控电脑启动窗口里显示的完整 HTTPS 管理地址。'));
}
window.scanned = (value, error) => {
  if (!dialog.open) add();
  if (error) { $('error').textContent = error; return; }
  try { add(address(value)); } catch { $('error').textContent = '请扫描被控端生成的二维码'; }
};
function unlock(d) {
  modal('连接 ' + deviceName(d), '连接', () => {
    d.key = input.value.trim();
    input.value = '';
    dialog.close();
    tick(true);
  });
  $('fields').append(el('p', d.url + ' · 仅在本次运行中使用，请先确认地址。'));
  const input = field('安装版访问密钥', 'password');
}
function details(d) {
  modal('设备详情','关闭', () => dialog.close(), '移除设备', () => {
    modal('从本机移除设备？','移除', () => {
      ignored.add(d.url);
      devices.delete(d.url);
      localStorage.removeItem('reconnect.events.v1:' + d.url);
      save();
      render();
      dialog.close();
    });
    $('fields').append(el('p', '将删除本机上的 ' + deviceName(d) + ' 和日志缓存。可通过手动添加恢复自动连接。'));
  });
  const list = el('dl');
  const s = d.data;
  const age = s && Math.max(0, Math.floor((new Date(s.observedAt || d.last) - Date.parse(s.started))/60000));
  for (const [label,value] of [
    ['设备名称', deviceName(d)], ['管理地址',d.url], ['上次通信', time(d.last)],
    ['系统',s?.system], ['Agent 版本', s?.agent], ['Agent 运行', s && Math.floor(age/60) + ' 小时 ' + (age%60) + ' 分钟'],
    ['外网探测', s?.internetState], ['组网状态',s?.health], ['上次巡检',time(s?.lastCheck)],
    ['巡检间隔',s && s.refreshSeconds + ' 秒'], ['下次定时检查',time(s?.nextCheck)],
    ['本次运行恢复',s && s.recoveries + ' 次'], ['上次执行恢复',time(s?.lastRecovery)]
  ]) if (value) list.append(el('dt',label),el('dd',value));
  if (!online(d)) $('fields').append(el('p','设备当前不可达，以下为本机保存的信息。'));
  $('fields').append(list);
  if (online(d)) $('fields').append(button('修改名称','text',() => {
    modal('修改设备名称','保存',() => {
      dialog.close();
      act(d, 'rename', {name:input.value.trim()});
    });
    const input = field('此名称将同步到其他控制端','text',deviceName(d));
    input.maxLength = 64;
  }));
}
function restart(d,t,action) {
  modal(action + '「' + t.name + '」？', '确认' + action, () => {
    dialog.close();
    act(d, 'restart', { id:t.id, confirm:true });
  },'取消', () => dialog.close());
  $('fields').append(el('p', deviceName(d) + ' · ' + d.url));
  $('fields').append(el('p', (t.mode === 'both' ? '将同时操作服务和桌面客户端。' : '') +
    '操作可能中断当前远程连接，请确认目标设备。'));
}
async function act(d, op, args) {
  if (d.busy || !online(d)) return notice('设备暂不可用');
  d.busy = true;
  render();
  try {
    const reply = await api(op, d, args);
    notice(deviceName(d) + ' · ' + (reply.message || '已更新名称'));
  } catch (err) { notice(err.status ? err.message : '请求中断，操作结果未知，请刷新确认'); }
  finally { d.busy = false; if (active()) await check(d); }
}
$('settings').onclick = () => {
  const fields = {};
  modal('控制端设置','保存', () => {
    for (const [key,input] of Object.entries(fields)) settings[key] = Number(input.value);
    localStorage.setItem('settings', JSON.stringify(settings));
    dialog.close();
    tick(true,true);
  });
  for (const [key,label,min,max] of [
    ['interval','状态刷新间隔（秒）',5,3600], ['timeout','请求超时（秒）',2,30],
    ['threshold','连续失败次数',1,10], ['retry','失联重试间隔（秒）',5,3600],
    ['discovery','自动发现间隔（秒）',30,3600],['port','发现用 Serve 端口',1,65535]]) {
    fields[key] = field(label,'number',settings[key]);
    fields[key].min = min;
    fields[key].max = max;
  }
};
dialog.querySelector('.close').onclick = () => dialog.close();
dialog.onclose = () => { if (!dialog.open) $('fields').replaceChildren(); };
$('add').onclick = $('first').onclick = () => add();
$('refresh').onclick = () => tick(true);
$('find').onclick = () => tick(true,true);
window.setPaused = value => {
  if (paused === value) return;
  paused = value;
  if (!paused) tick(true);
};
document.addEventListener('visibilitychange', () => { if (active()) tick(true); });
window.addEventListener('online', () => tick(true));
render();
tick();
setInterval(tick,1000);
