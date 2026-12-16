import {spawn} from 'node:child_process';
import {once} from 'node:events';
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
const chromeExited = once(chrome, 'exit');
let socket;
let closeBrowser;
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
  closeBrowser = () => call('Browser.close');
  await call('Page.enable');
  await call('Network.enable');
  await call('Network.emulateNetworkConditions', {offline:true, latency:0, downloadThroughput:0, uploadThroughput:0});
  const fontCss = await readFile('font.css', 'utf8');
  for (const name of (await readdir('.')).filter(name => name.endsWith('.svg')).sort()) {
    const mobile = name.includes('-phone');
    const width = mobile ? 360 : 900;
    const height = mobile ? 1400 : 850;
    const flow = /^(deploy|company-build)-/.test(name);
    const overview = name.startsWith("overview-");
    const compact = !mobile && /^(delivery-checks|enrollment|server-update)-/.test(name);
    const centered = !mobile && /^(delivery-checks|server-update)-/.test(name);
    let svg = (await readFile(name, 'utf8')).replace(/^[\s\S]*?(?=<svg\b)/, '');
    if (flow) svg = svg.replace('<svg ', '<svg data-doc-flow="" ');
    if (overview) svg = svg.replace('<svg ', '<svg data-doc-overview="" ');
    if (compact) svg = svg.replace('<svg ', '<svg data-doc-compact="" ');
    if (centered) svg = svg.replace('<svg ', '<svg data-doc-centered="" ');
    const legend = overview
      ? '<aside><span class="dashed">FTP 업로드</span><span>서버 처리와 런처 연결</span>'
        + '<span class="teal dashed">서명 요청</span><span class="teal">목록과 파일 응답</span></aside>' : "";
    const theme = name.includes("dark") ? "dark" : "light";
    const layout = '<!doctype html><html lang="ko" data-theme="' + theme + '"><meta charset="utf-8"><title>UE-DT Launcher</title>'
      + '<style>html,body{margin:0;background:var(--doc-page)}body>svg{display:block;width:100vw!important;height:auto!important;max-width:none!important}'
      + 'aside{display:flex;flex-wrap:wrap;gap:4px 18px;font:12px/1.5 "Noto Sans KR Offline",sans-serif;'
      + 'padding:8px 16px;background:var(--doc-panel);color:var(--doc-text);border-top:1px solid var(--doc-border)}'
      + 'aside span{display:inline-flex;align-items:center;gap:7px;--line:var(--doc-navy)}'
      + 'aside span.teal{--line:var(--doc-teal)}aside span::before{content:"";width:24px;border-top:2px solid var(--line)}'
      + 'aside span.dashed::before{border-top-style:dashed}'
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
    if (metrics.cut.length || metrics.readmeTextPx < 12 ||
        (metrics.readmeTitlePx !== undefined && metrics.readmeTitlePx < 14))
      throw Error("Text outside its frame: " + JSON.stringify({name,...metrics}));
    const clip = {x:0, y:metrics.top, width:metrics.width, height:metrics.height, scale:1};
    const frame = await call('Page.captureScreenshot', {format:'png', clip, captureBeyondViewport:true});
    const png = Buffer.from(frame.data, 'base64');
    const path = resolve(output, name.replace(/\.svg$/, '.png'));
    await writeFile(path, png);
    console.log(JSON.stringify({name, bytes:png.length, ...metrics, externalRequests:externalRequests.length}));
  }
} finally {
  if (socket?.readyState === WebSocket.OPEN && closeBrowser) {
    void closeBrowser().catch(() => {});
    await Promise.race([chromeExited, delay(2000)]);
  }
  socket?.close();
  if (chrome.exitCode === null && chrome.signalCode === null) {
    chrome.kill();
    await Promise.race([chromeExited, delay(1000)]);
  }
}

function checkLayout() {
  const svg = document.querySelector('svg');
  const flow = svg.hasAttribute('data-doc-flow');
  const compact = svg.hasAttribute('data-doc-compact');
  const overview = Boolean(document.querySelector("aside"));
  svg.style.setProperty("background", document.documentElement.dataset.theme === "dark" ? "#0d1117" : "#fff", "important");
  if (overview) {
    for (const title of svg.querySelectorAll("[data-node-id] text.t-primary")) title.style.transform = "translateY(-2px)";
    for (const subtitle of svg.querySelectorAll("[data-node-id] text.t-muted")) subtitle.style.transform = "translateY(2px)";
  }
  const viewport = svg.getBoundingClientRect();
  const scale = viewport.width / svg.viewBox.baseVal.width;
  const readmeWidth = viewport.width > 360 ? 838 : 326;
  const readmeScale = readmeWidth / viewport.width;
  const cut = [];
  let smallest = Infinity;
  let smallestTitle = Infinity;
  let bottom = 0;
  let top = Infinity;
  for (const text of svg.querySelectorAll('text')) {
    if (!text.textContent.trim() || !text.getBBox().width || getComputedStyle(text).visibility === "hidden") continue;
    const matrix = text.getScreenCTM();
    const renderedScale = matrix ? Math.hypot(matrix.a, matrix.b) : scale;
    const monospaced = /^(?:uedt-(?:linux|server)(?: \w+)?|release\.json|incoming)$/.test(text.textContent.trim());
    if (monospaced) {
      text.style.setProperty("font-family", "Consolas, monospace", "important");
    }
    const original = Number.parseFloat(getComputedStyle(text).fontSize);
    const title = text.matches("[data-node-id] text.t-primary");
    const size = Math.max(original, (title ? 14.05 : 12.05) / (renderedScale * readmeScale));
    text.style.fontSize = size + "px";
    smallest = Math.min(smallest, size * renderedScale);
    if (title) smallestTitle = Math.min(smallestTitle, size * renderedScale);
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
    const frameBox = frame?.getBoundingClientRect();
    bottom = Math.max(bottom, box.bottom, frameBox?.bottom ?? 0);
    top = Math.min(top, box.top, frameBox?.top ?? Infinity);
    const boundary = frame?.getBoundingClientRect() ?? viewport;
    if (box.left < boundary.left - 1 || box.right > boundary.right + 1 ||
        box.top < boundary.top - 1 || box.bottom > boundary.bottom + 1) {
      cut.push(text.textContent.trim());
    }
  }
  if (overview) {
    for (const frame of svg.querySelectorAll('rect[data-composition-frame-kind="region"]')) {
      const box = frame.getBoundingClientRect();
      const id = frame.dataset.compositionFrameId;
      const label = svg.querySelector(`g[data-composition-frame-id="${id}"] text[data-boundary-label]`);
      if (label) {
        const title = label.getBoundingClientRect();
        if (title.left < box.left || title.top < box.top || title.right > box.right || title.bottom > box.bottom)
          cut.push(label.textContent.trim());
        for (const node of svg.querySelectorAll('[data-node-context]')) {
          if (node.dataset.nodeContext !== label.textContent.trim()) continue;
          const member = node.querySelector('rect')?.getBoundingClientRect();
          if (member && title.bottom >= member.top && title.left < member.right && title.right > member.left)
            cut.push(label.textContent.trim());
        }
      }
      top = Math.min(top, box.top);
      bottom = Math.max(bottom, box.bottom);
    }
  }
  if (compact) {
    for (const frame of svg.querySelectorAll('rect[data-graph-role="structural-frame"]')) {
      const box = frame.getBoundingClientRect();
      top = Math.min(top, box.top);
      bottom = Math.max(bottom, box.bottom);
    }
  }
  if (flow) {
    for (const node of svg.querySelectorAll('[data-node-id]')) {
      const title = node.querySelector('text.t-primary');
      const subtitle = node.querySelector('text.t-muted');
      if (title && subtitle && title.getBoundingClientRect().bottom > subtitle.getBoundingClientRect().top)
        cut.push(title.textContent.trim());
    }
  }
  const croppedHeight = Math.min(viewport.height - 2, bottom + 14);
  if (overview) svg.style.marginBottom = (croppedHeight - viewport.height) + "px";
  const totalHeight = overview ? document.body.getBoundingClientRect().height : croppedHeight;
  const cropTop = (flow || overview || compact) && viewport.width > 360 ? Math.max(0, Math.floor(top) - 20) : 0;
  const captureHeight = Math.floor(totalHeight) - Number(overview) - cropTop;
  return {width:Math.ceil(viewport.width), height:captureHeight, top:cropTop,
          smallestTextPx:Number(smallest.toFixed(2)),
          readmeWidth, readmeTextPx:Number((smallest * readmeScale).toFixed(2)),
          ...(Number.isFinite(smallestTitle) && {
            smallestTitlePx:Number(smallestTitle.toFixed(2)),
            readmeTitlePx:Number((smallestTitle * readmeScale).toFixed(2))
          }), cut};
}
