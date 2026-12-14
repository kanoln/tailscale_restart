const byId = id => document.getElementById(id);
let key = sessionStorage.getItem('access') || '';
let busy = false;
let pending = null;

async function request(path, post = false) {
  const response = await fetch(path, {
    method: post ? 'POST' : 'GET',
    headers: { Authorization: 'Bearer ' + key, 'X-Reconnect-Action': 'confirm' },
    redirect: 'error',
    signal: AbortSignal.timeout(post ? 125000 : 10000)
  });
  if (response.status === 401) {
    const attempted = Boolean(key);
    logout();
    throw Error(attempted ? '密钥无效，请重新输入。' : '');
  }
  const result = await response.json();
  if (!response.ok) throw Error(result.message || '操作失败，请刷新。');
  return result;
}

function logout() {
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
  byId('logout').hidden = data.demo;
  byId('mode').textContent = data.demo ? '本地演示 · 模拟操作' : '设备管理';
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
    row.innerHTML = '<span class="icon" aria-hidden="true"></span><div><strong></strong><small></small></div><button></button>';
    row.querySelector('.icon').textContent = Array.from(target.name)[0];
    row.querySelector('strong').textContent = target.name;
    const status = row.querySelector('small');
    status.className = target.state;
    status.textContent = { running: '运行中', stopped: '未运行', unknown: '状态未知' }[target.state]
      + ' · ' + (target.mode === 'service' ? '系统服务' : '桌面程序');
    const action = target.state === 'stopped' ? '启动' : '重启';
    const button = row.querySelector('button');
    button.textContent = action;
    button.onclick = () => {
      pending = target;
      byId('question').textContent = action + '「' + target.name + '」？';
      byId('detail').textContent = '设备 · ' + data.deviceName + (data.demo ? '（模拟操作）' :
        action === '重启' ? '。该应用当前的连接可能会中断。' : '');
      byId('submit').textContent = '确认' + action;
      byId('confirm').returnValue = 'cancel';
      byId('confirm').showModal();
    };
    list.append(row);
  }
}

async function refresh(message = '') {
  setBusy(true);
  byId('retry').hidden = true;
  try {
    const data = await request('/api/status');
    if (key && !data.demo) sessionStorage.setItem('access', key);
    byId('key').value = '';
    render(data);
    byId('message').textContent = message;
  } catch (error) {
    byId('panel').hidden = true;
    byId('message').textContent = byId('login').hidden ?
      (message + ' 设备暂时不可达，请稍后刷新。') : error.message;
    byId('retry').hidden = !byId('login').hidden;
  } finally { setBusy(false); }
}

byId('confirm').onclose = async () => {
  if (busy || byId('confirm').returnValue !== 'ok') return;
  setBusy(true);
  byId('message').textContent = '正在操作 ' + pending.name + '…';
  let result;
  try {
    result = (await request('/api/targets/' + encodeURIComponent(pending.id) + '/restart', true)).message;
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
byId('refresh').onclick = byId('retry').onclick = () => refresh();
refresh();
