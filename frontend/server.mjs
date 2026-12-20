import { createServer } from 'node:http';
import { readFile } from 'node:fs/promises';
import { Readable } from 'node:stream';

const upstream = new URL(process.env.POWERLIMIT_API ?? 'http://localhost:5258');
const assets = new Map([
  ['/', ['index.html', 'text/html; charset=utf-8']],
  ['/app.js', ['app.js', 'text/javascript; charset=utf-8']],
  ['/chart.js', ['chart.js', 'text/javascript; charset=utf-8']],
  ['/styles.css', ['styles.css', 'text/css; charset=utf-8']],
]);
const endpoints = new Map([
  ['/api/state', ['GET']],
  ['/api/history', ['GET']],
  ['/api/history/warnings', ['GET']],
  ['/api/settings', ['GET', 'PUT']],
]);

async function proxy(request, response, url) {
  const headers = {};
  if (request.method === 'PUT') {
    headers['content-type'] = 'application/json';
    if (request.headers.authorization) headers.authorization = request.headers.authorization;
  }
  const result = await fetch(new URL(url.pathname + url.search, upstream), {
    method: request.method,
    headers,
    body: request.method === 'PUT' ? request : undefined,
    duplex: 'half',
    redirect: 'error',
    signal: AbortSignal.timeout(4500),
  });
  const type = result.headers.get('content-type');
  if (type) response.setHeader('content-type', type);
  response.statusCode = result.status;
  if (result.body) Readable.fromWeb(result.body).pipe(response);
  else response.end();
}

const port = Number(process.env.POWERLIMIT_PORT ?? 5173);
createServer(async (request, response) => {
  response.setHeader('cache-control', 'no-store');
  response.setHeader('x-content-type-options', 'nosniff');
  try {
    const url = new URL(request.url, 'http://localhost');
    if (endpoints.get(url.pathname)?.includes(request.method)) {
      await proxy(request, response, url);
      return;
    }
    const asset = assets.get(url.pathname);
    if (request.method === 'GET' && asset) {
      response.setHeader('content-type', asset[1]);
      response.end(await readFile(new URL(asset[0], import.meta.url)));
      return;
    }
    response.writeHead(404).end();
  } catch {
    response.writeHead(502, { 'content-type': 'application/json; charset=utf-8' });
    response.end(JSON.stringify({ title: 'Не удалось связаться с API PowerLimit' }));
  }
}).listen(port, 'localhost', () => console.log('PowerLimit → http://localhost:' + port));
