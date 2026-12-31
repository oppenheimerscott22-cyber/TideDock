// Offline contract checks. Only built-in Node APIs; no requests leave the process.
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import worker from './tide.mjs';

const site = 'https://tide-link.my-account.workers.dev';
const token = 'AB'.repeat(32);
const bearer = 'Bearer ' + token;
const pair = 'Pair ' + token;
const sizes = new WeakMap();
globalThis.FixedLengthStream = class extends TransformStream {
  constructor(length) {
    let count = 0;
    super({
      transform(chunk, controller) {
        count += chunk.byteLength;
        if (count > length) throw Error('long upload');
        controller.enqueue(chunk);
      },
      flush() { if (count !== length) throw Error('short upload'); }
    });
    sizes.set(this.readable, length);
  }
};
let external = 0, calls = 0, tests = 0;
globalThis.fetch = () => { external++; throw Error('public fetch prohibited'); };
function send(path, method = 'GET', auth = bearer, body, length = body?.byteLength, host = site, extra = {}) {
  const headers = { Cookie: 'test=1', 'X-Forwarded-Host': 'not-the-service', Origin: 'https://other.example', ...extra };
  if (auth) headers.Authorization = auth;
  if (length !== undefined) headers['Content-Length'] = String(length);
  return new Request(host + path, { method, headers, body });
}
async function check(req, status, forward, reply = () => new Response(null, { status: 204 })) {
  tests++;
  const before = calls;
  let seen;
  const res = await worker.fetch(req, { TIDE: { async fetch(url, init) {
    calls++;
    seen = { url, ...init };
    if (init.body) seen.bytes = new Uint8Array(await new Response(init.body).arrayBuffer());
    return reply();
  } } });
  assert.equal(res.status, status, req.method + ' ' + req.url);
  assert.match(res.headers.get('Cache-Control'), /no-store/);
  assert.equal(calls - before, forward ? 1 : 0);
  if (forward) {
    assert.equal(seen.url, req.url.replace('https:', 'http:'));
    assert.equal(seen.redirect, 'manual');
    assert.equal(seen.method, req.method);
    for (const h of seen.headers.keys()) assert.ok(['authorization', 'content-type', 'accept-encoding','x-tide-fast'].includes(h));
  }
  return { res, seen };
}
for (const path of ['/', '/origin-check/' + token.slice(0,32), '/locator/' + token.slice(0,32)]) {
  const { seen } = await check(send(path), 204, true);
  assert.equal(seen.headers.has('authorization'), false);
}
for (const path of ['/status', '/link/state', '/link/task?bar=1', '/link/list', '/link/file', '/link/offer?ticket=x']) {
  const { seen } = await check(send(path), 204, true);
  assert.equal(seen.headers.get('authorization'), bearer);
}
for (const action of ['request', 'accept', 'task?approve=1', 'music?dir=-1', 'close?files=1', 'conversations?source=agy'])
  await check(send('/link/' + action, 'POST', bearer, new Uint8Array()), 204, true);
const ids = [...readFileSync(new URL('../TideWake/Targets.cs', import.meta.url), 'utf8').matchAll(/\["([a-z0-9]+)"\]\s*=\s*new\(/g)];
assert.ok(ids.length > 0);
for (const [, id] of ids) await check(send('/start/' + id, 'POST'), 204, true);
const data = new Uint8Array([0, 73, 10, 255]);
for (const [name, limit] of [['mobile',65536], ['text',1024], ['task',12582912], ['file',33554432]]) {
  const path = '/link/' + name + '?name=%E6%B5%8B%20a%2Fb%3D&kind=test';
  const { seen } = await check(send(path, 'POST', bearer, data), 204, true);
  assert.equal(sizes.get(seen.body), data.length);
  assert.deepEqual(seen.bytes, data);
  await check(send(path, 'POST', bearer, data, limit + 1), 413, false);
}
const { res, seen } = await check(send('/pair','POST',pair), 200, true, () => new Response('ok', {
  headers: { 'Set-Cookie':'no', 'Location':'/no', 'Access-Control-Allow-Origin':'*', 'Content-Length':'2',
    'Content-Security-Policy':"default-src 'none'", 'X-Tide-Pair':'keep', 'Content-Type':'text/plain' }
}));
assert.equal(seen.headers.get('Authorization'), pair);
assert.equal(res.headers.get('x-tide-pair'), 'keep');
assert.equal(res.headers.get('content-length'), '2');
assert.equal(res.headers.get('content-security-policy'), "default-src 'none'");
for (const key of ['set-cookie','location','access-control-allow-origin']) assert.ok(!res.headers.has(key));
assert.equal(await res.text(), 'ok');
const state = await check(send('/link/state'), 200, true, () => new Response(data, { headers: { 'X-Tide-Route': 'test' } }));
assert.equal(state.res.headers.get('x-tide-route'), 'test');
const backup = await check(send('/link/state','GET',bearer,undefined,undefined,site,{'X-Tide-Fast':'1'}),200,true,()=>new Response(null,{headers:{'X-Tide-Reserve':'fixture'}}));
assert.equal(backup.seen.headers.get('x-tide-fast'),'1');
assert.equal(backup.res.headers.get('x-tide-reserve'),'fixture');
assert.deepEqual(new Uint8Array(await state.res.arrayBuffer()), data);
for (const host of ['http://tide.a.workers.dev', site + '.example', site + ':8443', 'https://test.workers.dev',
    'https://preview--tide.a.workers.dev','https://one.two.three.workers.dev', 'https://127.0.0.1'])
  await check(send('/', 'GET', '', undefined, undefined, host), 404, false);
for (const [path, method] of [['/pair','GET'],['/','POST'],['/link/file','DELETE'],['/link/task','PUT'],
  ['/link/state','POST'],['/link/conversations','GET'],['/start/other','POST'],['/start/codex','GET'],
  ['/link/%73tate','GET'],['/origin-check/123','GET'],['/locator/' + token,'GET'],['//example.org/','GET']])
  await check(send(path,method), 404, false);
for (const auth of ['', pair, bearer + '0', 'Bearer ' + 'G'.repeat(64)]) await check(send('/link/state','GET',auth),401,false);
await check(send('/pair','POST',bearer),401,false);
await check(send('/link/task','POST',bearer,data,1),502,true);
await check(send('/link/task','POST',bearer,data,5),502,true);
await check(send('/link/task','POST',bearer,data,'bad'),400,false);
await check(send('/link/task','POST',bearer,data,4,site,{'Content-Encoding':'gzip'}),415,false);
const chunked = send('/link/task','POST',bearer,data);
chunked.headers.delete('Content-Length');
await check(chunked,411,false);
await check(send('/link/state'),403,true,()=>new Response(null,{status:403}));
await check(send('/pair','POST',pair),502,true,()=>Response.redirect(site));
await check(send('/link/task','POST',bearer,data),502,true,()=>{throw Error('VPC offline');});
assert.equal((await worker.fetch(send('/'), {})).status,503);
assert.equal(external,0);
console.log('PASS: ' + tests + ' route cases, ' + ids.length + ' app IDs; no external requests');
