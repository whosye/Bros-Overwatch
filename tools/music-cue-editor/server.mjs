import { createServer } from 'node:http';
import { createReadStream, createWriteStream } from 'node:fs';
import { copyFile, readFile, readdir, rename, rm, stat, writeFile } from 'node:fs/promises';
import { constants } from 'node:fs';
import { randomBytes } from 'node:crypto';
import { spawn } from 'node:child_process';
import { resolve, extname, basename, join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { pipeline } from 'node:stream/promises';
import { Transform } from 'node:stream';
import { setTimeout as wait } from 'node:timers/promises';
import { AUDIO_EXTENSIONS, ORIGINAL, TRACK_PREFIX, trackName, trackParts, validSource, validTrack,
  validateProfile, versionKey } from './dist/profile.mjs';
import { readMatchTiming } from './match-timing.mjs';

const tool = fileURLToPath(new URL('.', import.meta.url));
const assets = resolve(tool, '../../OverwatchBros/Assets');
const music = join(assets, 'Audio/Music');
const theme = join(music, 'Bros Overwatch Theme');
const profilePath = join(theme, 'cues.json');
const originalTrack = join(music, 'bros_overwatch_live_improv.ogg');
const duplicateOriginal = (TRACK_PREFIX + 'Original.mp3').toLowerCase();
const token = randomBytes(24).toString('hex');
const portFlag = process.argv.indexOf('--port');
const port = portFlag === -1 ? 4317 : Number(process.argv[portFlag + 1]);
const mime = {
  '.html': 'text/html; charset=utf-8', '.css': 'text/css; charset=utf-8', '.mjs': 'text/javascript; charset=utf-8',
  '.mp3': 'audio/mpeg', '.ogg': 'audio/ogg', '.wav': 'audio/wav', '.aiff': 'audio/aiff', '.aif': 'audio/aiff',
};
const pages = new Set(['/index.html', '/style.css', '/app.mjs', '/profile.mjs', '/audio.mjs', '/timeline.mjs']);
const uploadLimit = 150 * 1024 * 1024;
const errorWithStatus = (status, message) => Object.assign(new Error(message), { status });
let writes = Promise.resolve();

function queueWrite(task) {
  const pending = writes.then(task);
  writes = pending.catch(() => {});
  return pending;
}

async function audioFiles() {
  const files = await readdir(theme, { withFileTypes: true });
  return files.filter(file => file.isFile() && file.name.toLowerCase() !== duplicateOriginal && validTrack(file.name))
    .map(file => file.name).sort();
}

async function tracks() {
  const files = await audioFiles();
  const original = { id: ORIGINAL, label: 'Originál · syntezátory', file: basename(originalTrack), sources: [] };
  const versions = new Map([[ORIGINAL, original]]);
  for (const file of files) {
    const key = versionKey(file);
    if (trackParts(file).source === null && !versions.has(key))
      versions.set(key, { id: file, label: trackName(file), file, sources: [] });
  }
  for (const file of files) {
    const { source } = trackParts(file);
    const version = versions.get(versionKey(file));
    if (source !== null && version && !version.sources.some(item => item.source.toLowerCase() === source.toLowerCase()))
      version.sources.push({ id: file, source, label: source.replaceAll('_', ' ').trim(), file });
  }
  const alternatives = [...versions.values()].slice(1).sort((a, b) => a.label.localeCompare(b.label, 'cs'));
  return [original, ...alternatives];
}

function json(response, status, data) {
  response.writeHead(status, { 'Content-Type': 'application/json; charset=utf-8', 'Cache-Control': 'no-store' });
  response.end(JSON.stringify(data));
}

async function streamFile(response, path) {
  const file = await stat(path);
  response.writeHead(200, {
    'Content-Type': mime[extname(path).toLowerCase()] ?? 'application/octet-stream',
    'Content-Length': file.size, 'Cache-Control': 'no-store',
  });
  await pipeline(createReadStream(path), response);
}

async function saveProfile(request, response) {
  const chunks = [];
  let size = 0;
  for await (const chunk of request) {
    size += chunk.length;
    if (size > 512 * 1024) throw errorWithStatus(413, 'JSON je příliš velký.');
    chunks.push(chunk);
  }
  let data;
  try {
    data = validateProfile(JSON.parse(Buffer.concat(chunks).toString('utf8')));
  } catch (error) {
    throw errorWithStatus(400, error.message);
  }
  await queueWrite(async () => {
    const temp = join(theme, `.${randomBytes(8).toString('hex')}.tmp`);
    try {
      await writeFile(temp, JSON.stringify(data, null, 2) + '\n', { flag: 'wx' });
      for (const delay of [50, 150, 400, 0]) {
        try {
          await rename(temp, profilePath);
          return;
        } catch (error) {
          if (!['EBUSY', 'EPERM', 'EACCES'].includes(error.code)) throw error;
          if (!delay) throw errorWithStatus(503, 'Soubor cues.json je zamčený nebo k němu chybí právo zápisu. Zkus uložení znovu.');
          await wait(delay);
        }
      }
    } finally {
      await rm(temp, { force: true }).catch(error => console.warn('Dočasný soubor časování se nepodařilo odstranit:', error.code));
    }
  });
  json(response, 200, { saved: true });
}

async function upload(request, response, url) {
  const sourceName = url.searchParams.get('name') ?? '';
  const versionId = url.searchParams.get('version');
  let name = sourceName.startsWith(TRACK_PREFIX) ? sourceName : TRACK_PREFIX + sourceName;
  if (versionId !== null) {
    const version = (await tracks()).find(track => track.id === versionId);
    if (!version) throw errorWithStatus(404, 'Vybraná verze soundtracku už není ve složce.');
    const extension = extname(sourceName);
    const source = sourceName.slice(0, -extension.length).trim();
    if (!AUDIO_EXTENSIONS.test(extension) || !validSource(source))
      throw errorWithStatus(400, 'Použij krátký název stopy a soubor MP3, WAV, OGG nebo AIFF.');
    const stem = versionId === ORIGINAL ? ORIGINAL : trackParts(versionId).version;
    name = TRACK_PREFIX + stem + '__' + source + extension;
  }
  if (!validTrack(name)) throw errorWithStatus(400, 'Použij název verze a soubor MP3, WAV, OGG nebo AIFF.');
  if (name.toLowerCase() === duplicateOriginal)
    throw errorWithStatus(409, 'Původní nahrávka už je v nabídce jako Originál · syntezátory. Pro jinou verzi zvol jiný název.');
  if (versionId === null && trackParts(name).source !== null)
    throw errorWithStatus(400, 'Dvojité podtržítko je vyhrazené pro doplňkové stopy.');
  const { source } = trackParts(name);
  if (Number(request.headers['content-length']) > uploadLimit) throw errorWithStatus(413, 'Maximum je 150 MB na skladbu.');
  const clip = join(theme, name);
  const temp = join(theme, `.${randomBytes(8).toString('hex')}.tmp`);
  let bytes = 0;
  try {
    await pipeline(request, new Transform({
      transform(chunk, encoding, done) {
        bytes += chunk.length;
        done(bytes <= uploadLimit ? null : errorWithStatus(413, 'Maximum je 150 MB na skladbu.'), chunk);
      },
    }), createWriteStream(temp, { flags: 'wx' }));
    if (bytes === 0) throw errorWithStatus(400, 'Soubor je prázdný.');
    await queueWrite(async () => {
      const files = await audioFiles();
      if (files.some(file => versionKey(file) === versionKey(name) &&
          trackParts(file).source?.toLowerCase() === source?.toLowerCase()))
        throw errorWithStatus(409, 'Tento název už ve složce je. Použij jiný název souboru.');
      await copyFile(temp, clip, constants.COPYFILE_EXCL);
    });
  } catch (error) {
    if (error.code === 'EEXIST') throw errorWithStatus(409, 'Tato verze už ve složce existuje. Použij jiný název souboru.');
    throw error;
  } finally { await rm(temp, { force: true }); }
  json(response, 201, { id: name, source, tracks: await tracks() });
}

const server = createServer(async (request, response) => {
  try {
    const address = server.address();
    const allowedHosts = [`127.0.0.1:${address.port}`, `localhost:${address.port}`];
    if (!allowedHosts.includes(request.headers.host)) throw errorWithStatus(403, 'Editor je dostupný jen lokálně.');
    const origin = `http://${request.headers.host}`;
    const url = new URL(request.url, origin);
    const method = request.method;
    response.setHeader('X-Content-Type-Options', 'nosniff');
    response.setHeader('Content-Security-Policy', "default-src 'self'; style-src 'self'; connect-src 'self'; media-src 'self' blob:; frame-ancestors 'none'");
    if (['PUT', 'POST'].includes(method) && (request.headers['x-editor-token'] !== token ||
        (request.headers.origin && request.headers.origin !== origin)))
      throw errorWithStatus(403, 'Stránku obnov a zkus akci znovu.');
    if (method === 'GET' && url.pathname === '/api/library') {
      const contents = await readFile(profilePath, 'utf8');
      json(response, 200, { token, effectFades: true, multipleSources: true, tracks: await tracks(),
        profile: validateProfile(JSON.parse(contents.replace(/^\uFEFF/, ''))) });
    } else if (method === 'GET' && url.pathname === '/api/game-timing') {
      json(response, 200, await readMatchTiming(assets));
    } else if (method === 'PUT' && url.pathname === '/api/profile') {
      await saveProfile(request, response);
    } else if (method === 'POST' && url.pathname === '/api/tracks') {
      await upload(request, response, url);
    } else if (method === 'GET' && url.pathname === '/api/audio') {
      const id = url.searchParams.get('id');
      if (id === ORIGINAL) await streamFile(response, originalTrack);
      else if (id === '@potg-intro') await streamFile(response, join(assets, 'Resources/Audio/potg_intro.mp3'));
      else if (validTrack(id) && (await audioFiles()).includes(id))
        await streamFile(response, join(theme, id));
      else throw errorWithStatus(404, 'Skladba ve složce nebyla nalezena.');
    } else if (method === 'GET' && (url.pathname === '/' || pages.has(url.pathname))) {
      await streamFile(response, join(tool, 'dist', url.pathname === '/' ? 'index.html' : basename(url.pathname)));
    } else throw errorWithStatus(404, 'Stránka nebyla nalezena.');
  } catch (error) {
    if (response.headersSent || response.destroyed) return;
    const status = error.status ?? (error.code === 'ENOENT' ? 404 : error instanceof SyntaxError ? 400 : 500);
    json(response, status, { error: error.message });
  }
});

server.on('error', error => {
  console.error(error.code === 'EADDRINUSE' ? 'Editor už běží. Otevři http://127.0.0.1:4317/' : error.message);
  process.exitCode = 1;
});
server.listen(port, '127.0.0.1', () => {
  const url = `http://127.0.0.1:${server.address().port}/`;
  console.log(`Bros Overwatch · Hudební editor\n${url}`);
  if (process.argv.includes('--open') && process.platform === 'win32') {
    const child = spawn('rundll32.exe', ['url.dll,FileProtocolHandler', url], { detached: true, stdio: 'ignore', windowsHide: true });
    child.on('error', () => console.log('Otevři adresu v prohlížeči.'));
    child.unref();
  }
});
