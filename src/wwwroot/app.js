const byId = id => document.getElementById(id);
let key = '';
let busy = false;
let pending = null;
let refreshTimer;
let monitorInterval;

async function request(path, method = 'GET', body) {
  const headers = {};
  if (key) headers.Authorization = 'Bearer ' + key;
  if (method === 'POST') headers['X-Reconnect-Action'] = 'confirm';
  if (body) headers['Content-Type'] = 'application/json';
  const response = await fetch(path, {
    method, headers, body: JSON.stringify(body),
    redirect: 'error',
    signal: AbortSignal.timeout(method === 'POST' ? 180000 : 10000)
  });
  if (response.status === 401) {
    if (!key && path === '/api/status' && sessionStorage.getItem('access')) {
      key = sessionStorage.getItem('access');
      return request(path);
    }
    const attempted = Boolean(key);
    logout();
    throw Error(attempted ? '密钥无效，请重新输入。' : '');
  }
  const result = await response.json();
  if (!response.ok) throw Error(result.message || '操作失败，请刷新。');
  return result;
}

function logout() {
  localStorage.removeItem('reconnect.events.v1:' + location.origin);
  clearTimeout(refreshTimer);
  monitorInterval = null;
  byId('editor').close();
  key = '';
  sessionStorage.removeItem('access');
  byId('login').hidden = false;
  byId('panel').hidden = byId('logout').hidden = true;
  byId('message').textContent = byId('key').value = '';
  byId('key').focus();
}

function setBusy(value) {
  busy = value;
  document.querySelectorAll('main button, select, #logout').forEach(el => el.disabled = value);
}

function render(data) {
  byId('login').hidden = true;
  byId('panel').hidden = false;
  byId('logout').hidden = data.keyless;
  byId('pair').hidden = !data.pairable;
  byId('logs').onclick = () => showLogs(data.deviceName, data.demo ? 'demo' : location.origin, (date, type) => {
    const filters = new URLSearchParams();
    if (date) filters.set('date', date);
    if (type) filters.set('type', type);
    return request('/api/logs?' + filters);
  });
  byId('mode').textContent = data.demo ? '本地演示 · 模拟操作' : data.monitor ? '监控测试' :
    data.foreground ? '前台管理' : '设备管理';
  const devices = byId('devices');
  devices.replaceChildren(new Option(data.deviceName, ''));
  for (const device of data.devices) devices.add(new Option(device.name, device.url));
  byId('health').textContent = 'Tailscale · ' + data.health;
  byId('health').classList.toggle('ok', data.health === '组网通信正常');
  byId('updated').textContent = new Date().toLocaleTimeString('zh-CN') + ' 更新';
  const list = byId('targets');
  list.replaceChildren();
  if (!data.targets.length) {
    const empty = document.createElement('p');
    empty.textContent = '请在这台电脑的配置中启用需要管理的应用。';
    list.append(empty);
  }
  for (const target of data.targets) {
    const row = document.createElement('article');
    row.innerHTML = '<span class="icon" aria-hidden="true"></span><div><strong></strong></div><button></button>';
    row.querySelector('.icon').textContent = Array.from(target.name)[0];
    row.querySelector('strong').textContent = target.name;
    function addStatus(state, label) {
      const status = document.createElement('small');
      status.className = state;
      status.textContent = { running: '运行中', stopped: '未运行', unknown: '状态未知' }[state] + ' · ' + label;
      row.querySelector('div').append(status);
    }
    if (target.mode !== 'process') addStatus(target.serviceState ?? target.state, '系统服务');
    if (target.mode !== 'service') addStatus(target.desktopState ?? target.state, '桌面程序');
    const action = target.state === 'stopped' ? '启动' : '重启';
    const button = row.querySelector('button');
    button.hidden = data.monitor;
    button.textContent = action;
    button.onclick = () => {
      pending = target;
      byId('question').textContent = action + '「' + target.name + '」？';
      byId('detail').textContent = '设备 · ' + data.deviceName +
        (target.mode === 'both' ? '。将同时管理系统服务和桌面程序。' : '。') +
        (data.demo ? '（模拟操作）' : action === '重启' ? '该应用当前的连接可能会中断。' : '');
      byId('submit').textContent = '确认' + action;
      byId('confirm').returnValue = 'cancel';
      byId('confirm').showModal();
    };
    list.append(row);
  }
}

function scheduleRefresh() {
  clearTimeout(refreshTimer);
  if (!monitorInterval) return;
  refreshTimer = setTimeout(() => {
    if (document.hidden || busy || document.querySelector('dialog[open]')) {
      scheduleRefresh();
    } else {
      refresh();
    }
  }, monitorInterval * 1000);
}

async function refresh(message = '') {
  clearTimeout(refreshTimer);
  setBusy(true);
  byId('retry').hidden = true;
  try {
    const data = await request('/api/status');
    if (data.keyless) {
      sessionStorage.removeItem('access');
      key = '';
    } else if (key) {
      sessionStorage.setItem('access', key);
    }
    byId('key').value = '';
    render(data);
    monitorInterval = data.monitor || data.foreground ? data.refreshSeconds : null;
    byId('message').textContent = message;
  } catch (error) {
    byId('panel').hidden = true;
    byId('message').textContent = error instanceof TypeError || error instanceof DOMException || error instanceof SyntaxError ?
      (message + ' 设备暂时不可达，请稍后刷新。') : error.message;
    byId('retry').hidden = !byId('login').hidden;
  } finally {
    setBusy(false);
    scheduleRefresh();
  }
}

byId('rename').onclick = () => {
  byId('rename-error').textContent = '';
  byId('device-name').value = byId('devices').options[0].text;
  byId('editor').showModal();
  byId('device-name').select();
};
byId('cancel-rename').onclick = () => byId('editor').close();
byId('editor').oncancel = event => {
  if (busy) event.preventDefault();
};
byId('rename-form').onsubmit = async event => {
  event.preventDefault();
  const deviceName = byId('device-name').value.trim();
  if (!deviceName) {
    byId('rename-error').textContent = '名称不能为空';
    return;
  }
  if (busy) return;
  setBusy(true);
  byId('save-name').disabled = byId('cancel-rename').disabled = true;
  try {
    const result = await request('/api/device-name', 'PUT', { deviceName });
    byId('devices').options[0].text = result.deviceName;
    byId('editor').close();
    byId('message').textContent = '已更新设备名称';
  } catch (error) {
    const label = byId('editor').open ? 'rename-error' : 'message';
    byId(label).textContent = error instanceof TypeError ? '连接中断，请刷新核对名称' : error.message;
  } finally {
    setBusy(false);
    byId('save-name').disabled = byId('cancel-rename').disabled = false;
  }
};

byId('confirm').onclose = async () => {
  if (busy || byId('confirm').returnValue !== 'ok') return;
  setBusy(true);
  byId('message').textContent = '正在操作 ' + pending.name + '…';
  let result;
  try {
    result = (await request('/api/targets/' + encodeURIComponent(pending.id) + '/restart', 'POST')).message;
  } catch (error) {
    result = error instanceof TypeError || error instanceof DOMException ?
      '执行结果未知，请先核对状态。' : error.message;
  }
  await refresh(pending.name + ' · ' + result);
};
byId('devices').onchange = event => {
  const url = event.target.value;
  event.target.selectedIndex = 0;
  if (url) location.assign(url);
};
byId('login').onsubmit = event => {
  event.preventDefault();
  key = byId('key').value.trim();
  refresh();
};
byId('logout').onclick = logout;
byId('pair').onclick = async () => {
  try {
    const code = await request('/api/pair');
    byId('pair-url').textContent = code.url;
    byId('code').src = 'data:image/png;base64,' + code.image;
    byId('pairing').showModal();
  } catch { byId('message').textContent = '无法获取配对二维码，请确认 Serve 地址。'; }
};
byId('refresh').onclick = byId('retry').onclick = () => refresh();
refresh();
