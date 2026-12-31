// Embedded for the self-contained Windows app. Source: TideWorker/tide.mjs.
namespace TidePanel;
internal static class WorkerScript {
    internal const string Code="""
// TIDE is a Workers VPC service bound to TideWake (HTTP 127.0.0.1:48176).
// Its destination is configured in Cloudflare, never supplied by the phone.
const reads = new Set(['/status', '/link/state', '/link/task', '/link/list', '/link/file', '/link/offer']);
const writes = new Set(['/link/task', '/link/conversations', '/link/mobile', '/link/request',
  '/link/accept', '/link/file', '/link/music', '/link/text', '/link/close']);
const launches = new Set(['buddycn', 'buddyglobal', 'zcode', 'mimo', 'ollama', 'opencode', 'dsh',
  'codex', 'agy', 'gemini', 'doubao', 'qianwen', 'kimi', 'trae', 'cherry', 'copilot', 'claude', 'bird', 'clash']);
const limits = new Map([['/link/task', 12 * 1024 * 1024], ['/link/file', 32 * 1024 * 1024],
  ['/link/text', 1024], ['/link/mobile', 65536]]);
const label = /^[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?$/;
const safe = {
  'Cache-Control': 'private, no-store, no-transform',
  'Referrer-Policy': 'no-referrer',
  'X-Content-Type-Options': 'nosniff'
};
const reject = status => new Response(null, { status, headers: safe });

export default {
  async fetch(request, env) {
    const { method, headers, url } = request;
    // Match the exact incoming path without decoding escapes or rebuilding the query.
    const target = /^https:\/\/([a-z0-9-]+)\.([a-z0-9-]+)\.workers\.dev(\/[^?#]*)(\?[^#]*)?$/.exec(url);
    if (!target || !label.test(target[1]) || !label.test(target[2]) || target[1].includes('--'))
      return reject(404);
    const path = target[3];
    const probe = method === 'GET' && (path === '/' || /^\/(?:origin-check|locator)\/[A-F0-9]{32}$/.test(path));
    const pair = method === 'POST' && path === '/pair';
    const start = method === 'POST' && path.startsWith('/start/') && launches.has(path.slice(7));
    if (!probe && !pair && !start && !(method === 'GET' && reads.has(path)) &&
        !(method === 'POST' && writes.has(path))) return reject(404);

    const outgoing = new Headers({ 'Accept-Encoding': 'identity' });
    if (!probe) {
      const auth = headers.get('Authorization') || '';
      // Only check syntax here. TideWake checks expiry, revocation and per-device grants.
      if (!(pair ? /^Pair [A-F0-9]{64}$/ : /^Bearer [A-F0-9]{64}$/).test(auth)) return reject(401);
      outgoing.set('Authorization', auth);
      if (path === '/link/state' && method === 'GET' && headers.get('X-Tide-Fast') === '1')
        outgoing.set('X-Tide-Fast', '1');
    }
    const raw = headers.get('Content-Length');
    if (raw === null && request.body !== null) return reject(411);
    if (raw !== null && !/^(0|[1-9]\d*)$/.test(raw)) return reject(400);
    const size = Number(raw);
    if (size > (method === 'POST' ? limits.get(path) || 0 : 0)) return reject(413);
    if (size && !request.body) return reject(400);
    if (headers.has('Content-Encoding')) return reject(415);
    if (typeof env.TIDE?.fetch !== 'function') return reject(503);

    try {
      const init = { method, headers: outgoing, redirect: 'manual', signal: request.signal };
      if (size) {
        // Workers derives Content-Length from the stream, not a manually set header.
        // Kestrel requires it for images, files, replies and chat submissions.
        const stream = new FixedLengthStream(size);
        init.body = stream.readable;
        outgoing.set('Content-Type', 'application/octet-stream');
        // pipeTo aborts the readable on a source error; fetch observes the failed body.
        // An early 401/403 can also cancel the pipe before the upload completes.
        request.body.pipeTo(stream.writable).catch(() => {});
      }
      // VPC sets Host from this URL. TideWake needs the public host to confirm route changes.
      const res = await env.TIDE.fetch('http:' + url.slice(6), init);
      if (res.status < 200 || (res.status >= 300 && res.status < 400)) {
        res.body?.cancel().catch(() => {});
        return reject(502);
      }
      const out = new Headers(safe);
      for (const key of ['Content-Type', 'Content-Length', 'Content-Security-Policy', 'X-Tide-Pair', 'X-Tide-Route', 'X-Tide-Reserve']) {
        const value = res.headers.get(key);
        if (value !== null) out.set(key, value);
      }
      return new Response(res.body, { status: res.status, headers: out });
    } catch {
      return reject(502);
    }
  }
};
""";
}
