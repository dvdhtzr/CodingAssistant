// Waits until a part of the project answers on its port, opens it in Chromium and prints one line about it.
// Runs in a container that shares only the closed "localhost" of the started parts. It has none of the project's files.
const { spawn } = require('node:child_process');
const fs = require('node:fs');
const port = Number(process.argv[1]);
const url = `http://localhost:${port}/`;
const sleep = (ms) => new Promise((done) => setTimeout(done, ms));
const say = (result) => {
  fs.writeSync(1, 'PICTURE ' + JSON.stringify(result) + '\n');
  process.exit(0);
};
async function answers() {
  for (const end = Date.now() + 60000; Date.now() < end; await sleep(500))
    try {
      const reply = await fetch(url, { redirect: 'manual', signal: AbortSignal.timeout(5000) });
      return reply.status;
    } catch {}
  return null;
}
void (async () => {
  const status = await answers();
  if (status === null) say({ status: null, title: '', image: null });
  const folder = fs.readdirSync('/ms-playwright').find((n) => n.startsWith('chromium_headless_shell-'));
  const chrome = spawn(`/ms-playwright/${folder}/chrome-headless-shell-linux64/chrome-headless-shell`,
    // Chromium's own sandbox needs rights this container does not have. The container is the wall here, as it is for
    // the project's own programs.
    ['--no-sandbox', '--disable-dev-shm-usage', '--disable-gpu', '--user-data-dir=/tmp/profile', '--remote-debugging-port=0', 'about:blank'],
    { stdio: ['ignore', 'ignore', 'pipe'], env: { PATH: process.env.PATH, HOME: '/tmp' } });
  const port9 = await new Promise((done) => {
    let text = '';
    chrome.stderr.on('data', (d) => {
      const found = /ws:\/\/[^:]+:(\d+)\//.exec((text += d));
      if (found) done(found[1]);
    });
  });
  const page = (await (await fetch(`http://127.0.0.1:${port9}/json`)).json()).find((t) => t.type === 'page');
  const socket = new WebSocket(page.webSocketDebuggerUrl);
  await new Promise((done) => (socket.onopen = done));
  const waiting = new Map();
  let last = 0;
  socket.onmessage = (m) => {
    const reply = JSON.parse(m.data);
    waiting.get(reply.id)?.(reply.result);
  };
  const ask = (method, params = {}) =>
    new Promise((done) => {
      waiting.set(++last, done);
      socket.send(JSON.stringify({ id: last, method, params }));
    });
  await ask('Emulation.setDeviceMetricsOverride', { width: 1280, height: 800, deviceScaleFactor: 1, mobile: false });
  await ask('Page.navigate', { url });
  await sleep(4000);
  const title = (await ask('Runtime.evaluate', { expression: 'String(document.title)', returnByValue: true })).result.value;
  let image = null;
  for (const quality of [80, 50, 20]) {
    image = (await ask('Page.captureScreenshot', { format: 'jpeg', quality })).data;
    if (image.length <= 200000) break;
    image = null;
  }
  say({ status, title: String(title).slice(0, 200), image });
})().catch(() => say({ status: null, title: '', image: null }));
setTimeout(() => say({ status: null, title: '', image: null }), 100000).unref();
