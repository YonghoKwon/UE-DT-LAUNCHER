import {spawn} from 'node:child_process';
import {readFile, readdir, writeFile} from 'node:fs/promises';
import {resolve} from 'node:path';
import {pathToFileURL} from 'node:url';
import {setTimeout as delay} from 'node:timers/promises';

const [executable, output] = process.argv.slice(2);
const chrome = spawn(executable, [
  '--headless', '--disable-background-networking', '--disable-component-update',
  '--disable-sync', '--no-first-run', '--no-proxy-server',
  '--host-resolver-rules=MAP * ~NOTFOUND', '--remote-debugging-port=0',
  '--user-data-dir=' + resolve('browser'), 'about:blank'
], {windowsHide: true, stdio: 'ignore'});
let socket;
try {
  let port;
  for (let attempt = 0; attempt < 100 && !port; attempt++) {
    try { port = (await readFile('browser/DevToolsActivePort', 'utf8')).split('\n')[0]; }
    catch { await delay(100); }
  }
  if (!port) throw Error('Chromium did not open an isolated DevTools port.');
  const tabs = await (await fetch('http://127.0.0.1:' + port + '/json/list')).json();
  socket = new WebSocket(tabs.find(t => t.type === 'page').webSocketDebuggerUrl);
  await new Promise((resolveOpen, reject) => {
    socket.onopen = resolveOpen;
    socket.onerror = reject;
  });
  const pending = new Map();
  const requests = [];
  let sequence = 0, onLoad;
  socket.onmessage = ({data}) => {
    const response = JSON.parse(data);
    if (response.method === 'Network.requestWillBeSent') requests.push(response.params.request.url);
    if (response.method === 'Page.loadEventFired') onLoad?.();
    if (pending.has(response.id)) {
      const [accept, reject] = pending.get(response.id);
      pending.delete(response.id);
      if (response.error) reject(Error(JSON.stringify(response.error)));
      else accept(response.result);
    }
  };
  const call = (method, params = {}) => new Promise((accept, reject) => {
    const id = ++sequence;
    pending.set(id, [accept, reject]);
    socket.send(JSON.stringify({id, method, params}));
  });
  await call('Page.enable');
  await call('Network.enable');
  await call('Network.emulateNetworkConditions', {offline:true, latency:0, downloadThroughput:0, uploadThroughput:0});
  const fontCss = await readFile('font.css', 'utf8');
  for (const name of (await readdir('.')).filter(name => name.endsWith('.svg')).sort()) {
    const mobile = name.includes('-phone');
    const width = mobile ? 360 : 900;
    const height = mobile ? 1400 : 850;
    const svg = (await readFile(name, 'utf8')).replace(/^[\s\S]*?(?=<svg\b)/, '');
    const legend = name.startsWith("overview-") ? '<aside>보라색 점선은 담당자 작업 · 붉은색 점선은 서명 검증 · 회청색 실선은 자동 처리 · 녹색 실선은 배포 목록과 파일 응답</aside>' : "";
    const bg = name.includes("dark") ? "#101a2a" : "#edf6fa";
    const fg = name.includes("dark") ? "#d9e8fa" : "#243952";
    const layout = '<!doctype html><html lang="ko"><meta charset="utf-8"><title>UE-DT Launcher</title>'
      + '<style>html,body{margin:0}body>svg{display:block;width:100vw!important;height:auto!important;max-width:none!important}'
      + 'aside{font:12px/1.5 "Noto Sans KR Offline",sans-serif;padding:8px 16px;background:' + bg + ';color:' + fg + '}'
      + fontCss + '</style>' + svg + legend;
    await writeFile('capture.html', layout);
    requests.length = 0;
    await call('Emulation.setDeviceMetricsOverride', {width, height, deviceScaleFactor:2, mobile:false});
    const loaded = new Promise(accept => { onLoad = accept; });
    await call('Page.navigate', {url:pathToFileURL(resolve('capture.html')).href});
    await Promise.race([loaded, delay(5000).then(() => {throw Error('Page load timed out: ' + name);})]);
    const evaluation = await call('Runtime.evaluate', {
      expression: 'document.fonts.ready.then(() => (' + checkLayout.toString() + ')())',
      awaitPromise:true, returnByValue:true
    });
    if (evaluation.exceptionDetails) throw Error(JSON.stringify(evaluation.exceptionDetails));
    const metrics = evaluation.result.value;
    const externalRequests = requests.filter(url => /^https?:/i.test(url));
    if (externalRequests.length) throw Error('External request while rendering ' + name);
    if (metrics.cut.length || metrics.smallestTextPx < 12) throw Error("Text outside its frame: " + JSON.stringify({name,...metrics}));
    const clip = {x:0, y:0, width:metrics.width, height:metrics.height, scale:1};
    const frame = await call('Page.captureScreenshot', {format:'png', clip, captureBeyondViewport:true});
    const png = Buffer.from(frame.data, 'base64');
    const path = resolve(output, name.replace(/\.svg$/, '.png'));
    await writeFile(path, png);
    console.log(JSON.stringify({name, bytes:png.length, ...metrics, externalRequests:externalRequests.length}));
  }
} finally {
  socket?.close();
  chrome.kill();
}

function checkLayout() {
  const svg = document.querySelector('svg');
  const overview = Boolean(document.querySelector("aside"));
  if (overview) {
    for (const title of svg.querySelectorAll("[data-node-id] text.t-primary")) title.style.transform = "translateY(-2px)";
    for (const subtitle of svg.querySelectorAll("[data-node-id] text.t-muted")) subtitle.style.transform = "translateY(2px)";
  }
  const viewport = svg.getBoundingClientRect();
  const scale = viewport.width / svg.viewBox.baseVal.width;
  const cut = [];
  let smallest = Infinity;
  let bottom = 0;
  for (const text of svg.querySelectorAll('text')) {
    if (!text.textContent.trim() || !text.getBBox().width) continue;
    const matrix = text.getScreenCTM();
    const renderedScale = matrix ? Math.hypot(matrix.a, matrix.b) : scale;
    const monospaced = /^(?:uedt-(?:linux|server)(?: \w+)?|release\.json|incoming)$/.test(text.textContent.trim());
    if (monospaced) {
      text.style.setProperty("font-family", "Consolas, monospace", "important");
    }
    const original = Number.parseFloat(getComputedStyle(text).fontSize);
    const size = Math.max(original, 12.05 / renderedScale);
    text.style.fontSize = size + "px";
    smallest = Math.min(smallest, size * renderedScale);
    const previous = text.previousElementSibling;
    if (previous?.localName === "rect" && (previous.classList.contains("c-mask") || text.closest("[data-edge-label]"))) {
      const bounds = text.getBBox();
      for (const [field, value] of Object.entries({x:bounds.x-4,y:bounds.y-1,width:bounds.width+8,height:bounds.height+2})) {
        previous.setAttribute(field,value);
      }
    }
    const node = text.closest("[data-node-id]");
    const frame = node?.querySelector("rect");
    if (monospaced && frame) {
      const available = frame.getBBox().width - 8;
      if (text.getBBox().width > available) {
        text.setAttribute("textLength", available);
        text.setAttribute("lengthAdjust", "spacingAndGlyphs");
      }
    }
    const box = text.getBoundingClientRect();
    bottom = Math.max(bottom, box.bottom, frame?.getBoundingClientRect().bottom ?? 0);
    const boundary = frame?.getBoundingClientRect() ?? viewport;
    if (box.left < boundary.left - 1 || box.right > boundary.right + 1 ||
        box.top < boundary.top - 1 || box.bottom > boundary.bottom + 1) {
      cut.push(text.textContent.trim());
    }
  }
  const croppedHeight = Math.min(viewport.height - 2, bottom + 14);
  if (overview) svg.style.marginBottom = (croppedHeight - viewport.height) + "px";
  const totalHeight = overview ? document.body.getBoundingClientRect().height : croppedHeight;
  const captureHeight = Math.floor(totalHeight) - Number(overview);
  return {width:Math.ceil(viewport.width), height:captureHeight,
          smallestTextPx:Number(smallest.toFixed(2)), cut};
}
