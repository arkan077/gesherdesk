// End-to-end test of the relay protocol with a fake host and controller.
import { WebSocket } from 'ws';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';

process.env.DATA_FILE = path.join(os.tmpdir(), `gd-ids-${Date.now()}.json`);
const { startServer } = await import('./server.js');
const PORT = 18080;
const wss = startServer(PORT);
const url = `ws://127.0.0.1:${PORT}`;

function client() {
  const ws = new WebSocket(url);
  const queue = [];
  const waiters = [];
  ws.on('message', (d, bin) => {
    const m = bin ? { binary: d } : JSON.parse(d.toString());
    const w = waiters.shift();
    w ? w(m) : queue.push(m);
  });
  ws.next = () => new Promise((r) => (queue.length ? r(queue.shift()) : waiters.push(r)));
  ws.json = (o) => ws.send(JSON.stringify(o));
  return new Promise((r) => ws.on('open', () => r(ws)));
}

// Host registers.
const host = await client();
host.json({ type: 'register' });
const reg = await host.next();
assert.equal(reg.type, 'registered');
assert.match(reg.id, /^\d{9}$/);

// Unknown ID.
const c0 = await client();
c0.json({ type: 'connect', id: '000000001', password: 'x' });
assert.deepEqual(await c0.next(), { type: 'error', code: 'not_found' });

// Host rejects (wrong password / declined).
c0.json({ type: 'connect', id: reg.id, password: 'wrong', name: 'tester' });
const req1 = await host.next();
assert.equal(req1.type, 'request');
assert.equal(req1.password, 'wrong');
host.json({ type: 'reject', reason: 'bad_password' });
assert.deepEqual(await c0.next(), { type: 'rejected', reason: 'bad_password' });

// Host accepts, frames and input flow, end works.
const c1 = await client();
c1.json({ type: 'connect', id: reg.id, password: 'ok', name: 'tester' });
assert.equal((await host.next()).type, 'request');
host.json({ type: 'accept' });
assert.deepEqual(await c1.next(), { type: 'accepted' });

// Busy while paired.
c0.json({ type: 'connect', id: reg.id, password: 'ok' });
assert.deepEqual(await c0.next(), { type: 'error', code: 'busy' });

host.send(Buffer.from([1, 2, 3]), { binary: true });
const frame = await c1.next();
assert.deepEqual([...frame.binary], [1, 2, 3]);

c1.json({ t: 'mm', x: 0.5, y: 0.5 });
assert.deepEqual(await host.next(), { t: 'mm', x: 0.5, y: 0.5 });

c1.send(Buffer.from([9]), { binary: true }); // controller must not send binary to host
c1.json({ type: 'end' });
assert.deepEqual(await c1.next(), { type: 'ended' });
assert.deepEqual(await host.next(), { type: 'ended' });

// Controller leaves while the host is still deciding: accepting yields "ended".
const c2 = await client();
c2.json({ type: 'connect', id: reg.id, password: 'ok', name: 'quitter' });
assert.equal((await host.next()).type, 'request');
c2.close();
await new Promise((r) => setTimeout(r, 100));
host.json({ type: 'accept' });
assert.deepEqual(await host.next(), { type: 'ended' });

// Host keeps its ID with its token after reconnecting; others cannot claim it.
host.close();
await new Promise((r) => setTimeout(r, 100));
const thief = await client();
thief.json({ type: 'register', id: reg.id, token: 'guess' });
const thiefReg = await thief.next();
assert.notEqual(thiefReg.id, reg.id);
const host2 = await client();
host2.json({ type: 'register', id: reg.id, token: reg.token });
assert.equal((await host2.next()).id, reg.id);

for (const ws of [host2, thief, c0, c1]) ws.close();
wss.close();
fs.rmSync(process.env.DATA_FILE, { force: true });
console.log('All relay tests passed');
process.exit(0);
