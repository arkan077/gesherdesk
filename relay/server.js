// GesherDesk relay server.
// Hosts register and get a stable 9-digit ID. A controller asks to connect to an ID;
// the relay forwards the request to the host, which checks the password and asks the
// person at the machine for consent. Only after the host accepts are the two sockets
// paired, and from then on the relay just forwards traffic between them.
//
// Message types (JSON text):
//   host -> relay:        {type:"register", id?, token?}  {type:"accept"}  {type:"reject", reason}
//   controller -> relay:  {type:"connect", id, password, name}
//   relay -> host:        {type:"registered", id, token}  {type:"request", password, name}  {type:"ended"}
//   relay -> controller:  {type:"accepted"}  {type:"rejected", reason}  {type:"error", code}  {type:"ended"}
//   either side, while paired: {type:"end"} ends the session; any other text is forwarded.
//   Binary messages (screen frames) are forwarded host -> controller only.

import { WebSocketServer } from 'ws';
import crypto from 'node:crypto';
import fs from 'node:fs';
import http from 'node:http';

const PORT = Number(process.env.PORT || 8080);
const DATA_FILE = process.env.DATA_FILE || './ids.json';
const SUPPORT_PAGE = fs.readFileSync(new URL('./support.html', import.meta.url), 'utf8');
const MAX_BUFFERED = 1024 * 1024;        // drop frames when the controller is slow
const CONNECT_LIMIT_PER_MIN = 10;            // connect attempts per IP per minute

// id -> sha256(token). Lets a host keep its ID across restarts and stops anyone else
// from claiming it while the host is offline.
let owners = {};
try { owners = JSON.parse(fs.readFileSync(DATA_FILE, 'utf8')); } catch { owners = {}; }
const saveOwners = () => fs.writeFile(DATA_FILE, JSON.stringify(owners), () => {});

const hosts = new Map();          // id -> host socket (online)
const attempts = new Map();       // ip -> [timestamps]

const sha = (s) => crypto.createHash('sha256').update(String(s)).digest('hex');
const send = (ws, obj) => { if (ws && ws.readyState === 1) ws.send(JSON.stringify(obj)); };

function newId() {
  let id;
  do { id = String(crypto.randomInt(100_000_000, 1_000_000_000)); } while (owners[id] || hosts.has(id));
  return id;
}

function rateLimited(ip) {
  const now = Date.now();
  const list = (attempts.get(ip) || []).filter((t) => now - t < 60_000);
  list.push(now);
  attempts.set(ip, list);
  return list.length > CONNECT_LIMIT_PER_MIN;
}

function unpair(ws, notifySelf) {
  const peer = ws.peer;
  ws.peer = null;
  if (peer) {
    peer.peer = null;
    send(peer, { type: 'ended' });
  }
  if (notifySelf) send(ws, { type: 'ended' });
}

function cleanup(ws) {
  if (ws.role === 'host') {
    if (hosts.get(ws.id) === ws) hosts.delete(ws.id);
    if (ws.pending) { send(ws.pending, { type: 'rejected', reason: 'host_offline' }); ws.pending.pendingHost = null; ws.pending = null; }
  }
  if (ws.role === 'controller' && ws.pendingHost) {
    if (ws.pendingHost.pending === ws) ws.pendingHost.pending = null;
    ws.pendingHost = null;
  }
  unpair(ws, false);
}

export function startServer(port = PORT) {
  // Plain HTTP answers health checks (hosting platforms probe "/"); WebSockets upgrade on the same port.
  const server = http.createServer((req, res) => {
    const pathname = new URL(req.url || '/', 'http://localhost').pathname;
    if (req.method === 'GET' && (pathname === '/support' || pathname === '/support/')) {
      res.writeHead(200, { 'content-type': 'text/html; charset=utf-8', 'cache-control': 'no-store' });
      res.end(SUPPORT_PAGE);
      return;
    }
    res.writeHead(200, { 'content-type': 'text/plain' });
    res.end('GesherDesk relay OK\\n');
  });
  const wss = new WebSocketServer({ server, maxPayload: 16 * 1024 * 1024 });
  server.listen(port);
  wss.on('close', () => server.close());

  wss.on('connection', (ws, req) => {
    ws.ip = req.headers['x-forwarded-for']?.split(',')[0].trim() || req.socket.remoteAddress;
    ws.isAlive = true;
    ws.on('pong', () => { ws.isAlive = true; });

    ws.on('message', (data, isBinary) => {
      // Paired: forward traffic.
      if (ws.peer) {
        if (isBinary) {
          if (ws.role === 'host' && ws.peer.bufferedAmount < MAX_BUFFERED) ws.peer.send(data, { binary: true });
          return;
        }
        let m; try { m = JSON.parse(data.toString()); } catch { return; }
        if (m.type === 'ping') return;
        if (m.type === 'end') { unpair(ws, true); return; }
        ws.peer.send(data.toString());
        return;
      }
      if (isBinary) return;

      let msg; try { msg = JSON.parse(data.toString()); } catch { return; }

      switch (msg.type) {
        case 'register': {
          if (ws.role) return;
          let id = typeof msg.id === 'string' && /^\d{9}$/.test(msg.id) ? msg.id : null;
          let token = typeof msg.token === 'string' ? msg.token : null;
          const owned = id && owners[id] && token && owners[id] === sha(token);
          if (!owned || hosts.has(id)) {
            id = newId();
            token = crypto.randomBytes(24).toString('hex');
            owners[id] = sha(token);
            saveOwners();
          }
          ws.role = 'host';
          ws.id = id;
          hosts.set(id, ws);
          send(ws, { type: 'registered', id, token });
          break;
        }

        case 'connect': {
          if (ws.role && ws.role !== 'controller') return;
          ws.role = 'controller';
          if (rateLimited(ws.ip)) return send(ws, { type: 'error', code: 'rate_limited' });
          const host = hosts.get(String(msg.id || '').replace(/\s/g, ''));
          if (!host) return send(ws, { type: 'error', code: 'not_found' });
          if (host.peer || host.pending) return send(ws, { type: 'error', code: 'busy' });
          host.pending = ws;
          ws.pendingHost = host;
          send(host, {
            type: 'request',
            password: String(msg.password || ''),
            name: String(msg.name || 'unknown').slice(0, 64),
          });
          break;
        }

        case 'accept': {
          if (ws.role !== 'host') return;
          // The controller gave up while the host was deciding: tell the host there is no session.
          if (!ws.pending) return send(ws, { type: 'ended' });
          const c = ws.pending;
          ws.pending = null;
          c.pendingHost = null;
          ws.peer = c;
          c.peer = ws;
          send(c, { type: 'accepted' });
          break;
        }

        case 'reject': {
          if (ws.role !== 'host' || !ws.pending) return;
          const c = ws.pending;
          ws.pending = null;
          c.pendingHost = null;
          send(c, { type: 'rejected', reason: String(msg.reason || 'declined') });
          break;
        }
      }
    });

    ws.on('close', () => cleanup(ws));
    ws.on('error', () => {});
  });

  // Drop dead connections.
  const timer = setInterval(() => {
    for (const ws of wss.clients) {
      if (!ws.isAlive) { ws.terminate(); continue; }
      ws.isAlive = false;
      ws.ping();
    }
  }, 30_000);
  wss.on('close', () => clearInterval(timer));

  return wss;
}

if (process.argv[1] && import.meta.url.endsWith(process.argv[1].split(/[\\/]/).pop())) {
  startServer();
  console.log(`GesherDesk relay listening on :${PORT}`);
}
