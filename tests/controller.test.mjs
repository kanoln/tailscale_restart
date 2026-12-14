import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { createContext, runInContext } from 'node:vm';
import { test } from 'node:test';

// A tiny DOM double keeps the polling and click tests offline and independent of browser tooling.
class Element {
  children = [];
  parts = new Map();
  value = '';
  append(...nodes) { this.children.push(...nodes); }
  prepend(...nodes) { this.children.unshift(...nodes); }
  replaceChildren(...nodes) { this.children = nodes; }
  querySelector(selector) {
    if (!this.parts.has(selector)) this.parts.set(selector, new Element());
    return this.parts.get(selector);
  }
  find(text) {
    if (this.textContent === text) return this;
    for (const child of this.children) {
      const found = child.find?.(text);
      if (found) return found;
    }
  }
  showModal() { this.open = true; }
  close() { this.open = false; this.onclose?.(); }
  remove() {}
}
const first = 'https://one.example.ts.net:9445';
const second = 'https://two.example.ts.net:9445';
const flush = () => new Promise(resolve => setImmediate(resolve));
for (const mobile of [false, true]) test((mobile ? 'Android' : 'Windows') + ' logs require a click', async () => {
  const requests = [];
  let offline = false;
  const memory = new Map([['devices',JSON.stringify([{url:first}])]]);
  const root = new Element();
  const document = {
    getElementById: name => root.querySelector(name),
    createElement: () => new Element(), createTextNode: value => value, body: root,
    addEventListener() {}
  };
  const get = document.getElementById;
  let scans = 0;
  function response(raw) {
    const req = JSON.parse(raw);
    requests.push(req);
    if (req.op === 'local') return mobile ? {network:true, vpn:!offline} : {connected:!offline, urls:[]};
    const payload = {
      discovery:{urls:[second,'https://stranger.other.ts.net:9445']},
      status:{agent:'reconnect-v1', deviceName:req.url, health:'组网通信正常',targets:[]},
      logs:{fetched:new Date(), entries:[{type:'网络',date:'2026-01-01',time:'10:00:00',message:'测试'}]}
    }[req.op];
    return {status:200,body:JSON.stringify(payload)};
  }
  const window = {addEventListener() {}};
  if (mobile) window.ReconnectNative = {
    scan() { scans++; },
    request(id, raw) { queueMicrotask(() => window.receive(id, JSON.stringify(response(raw)))); }
  };
  const context = createContext({document, window, URL, AbortSignal, setTimeout, clearTimeout,
    setInterval() {}, localStorage:{getItem:k => memory.get(k), setItem:(k,v) => memory.set(k,v)},
    fetch:async (_,req) => ({ok:true,json:async () => response(req.body)})});
  for (const file of ['src/wwwroot/shared/logs.js','controller/wwwroot/controller.js'])
    runInContext(readFileSync(file,'utf8'),context);
  await flush();
  const logs = () => requests.filter(r => r.op === 'logs');
  assert.equal(get('devices').children.length,2);
  assert(!requests.some(r => r.url?.includes('stranger')));
  if (mobile) {
    const before = requests.length;
    get('add').onclick();
    get('alternate').onclick();
    assert.equal(scans,1);
    const address = () => get('fields').children.at(-1).children[0];
    address().value = first;
    window.scanned('', '相机权限未开启');
    assert.equal(get('error').textContent, '相机权限未开启');
    assert.equal(address().value, first);
    window.scanned('https://example.org');
    assert.match(get('error').textContent,/二维码/);
    get('formDialog').close();
    window.scanned(second + '/', '');
    assert.equal(get('formDialog').open, true);
    assert.equal(address().value, second);
    assert.equal(requests.length, before, 'scan must wait for confirmation');
    get('formDialog').close();
  }
  await get('refresh').onclick();
  await get('find').onclick();
  await flush();
  assert.equal(logs().length,0);
  get('devices').children[0].find('详情').onclick();
  assert.equal(logs().length,0);
  get('formDialog').close();
  get('devices').children[0].find('查看日志').onclick();
  await flush();
  const viewer = root.children.at(-1);
  assert.equal(logs().length,1);
  assert.equal(logs()[0].url,first);
  viewer.querySelector('select').value='网络';
  await get('refresh').onclick();
  assert.equal(logs().length,1);
  await viewer.querySelector('form').onsubmit({preventDefault(){}});
  assert.equal(logs().length,2);
  assert.equal(logs()[1].type,'网络');
  viewer.close();
  window.setPaused(true);
  const count = requests.length;
  await get('refresh').onclick();
  assert.equal(requests.length,count);
  offline=true;
  window.setPaused(false);
  await flush();
  get('devices').children[0].find('查看日志').onclick();
  assert.match(root.children.at(-1).querySelector('.log-meta').textContent,/上次缓存/);
  assert.equal(logs().length,2);
  root.children.at(-1).close();
  offline=false;
  await get('refresh').onclick();
  await flush();
  assert.equal(logs().length,2);
});
