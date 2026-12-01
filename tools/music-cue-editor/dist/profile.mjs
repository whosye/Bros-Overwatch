export const GROUPS = [
  { name: 'Menu', cues: [['menu', 'Hlavní menu', true], ['lobby', 'Lobby', true]] },
  { name: 'Dobývání', cues: [
    ['attack.setup', 'Odpočet před prvním útokem', true], ['attack.start', 'Otevření prvního útoku'],
    ['attack.intermission', 'Mezihra do přesunu hráčů', true], ['attack.setup_next', 'Odpočet po výměně stran', true],
    ['attack.start_next', 'Otevření útoku po výměně stran'],
    ['attack.point', 'Přesun a odemčení dalšího bodu', true], ['attack.capture', 'Probíhá dobývání', true],
    ['attack.overtime', 'Prodloužení', true],
    ['attack.results', 'Výsledky zápasu'],
  ] },
  { name: 'Deathmatch', cues: [
    ['deathmatch.start', 'Start zápasu'], ['deathmatch.near_end', 'Těsně před koncem', true],
    ['deathmatch.results', 'Výsledky zápasu'],
  ] },
  { name: 'Tlačenice', cues: [
    ['push.setup', 'Odpočet do otevření', true], ['push.start', 'Start kola'],
    ['push.checkpoint', 'Dosažení checkpointu'], ['push.near_end', 'Vozík blízko cíle', true],
    ['push.overtime', 'Prodloužení', true],
    ['push.intermission', 'Konec 1. kola a výměna stran', true],
    ['push.results', 'Výsledky zápasu'],
  ] },
  { name: 'Play of the Game', cues: [['potg', 'Play of the Game']] },
];

export const CUES = new Map(GROUPS.flatMap(group => group.cues).map(([id, label, loop]) => [id, { id, label, loop: !!loop }]));
// Round-trip sections from older profiles even though the game no longer plays them.
const savedCueIds = new Set([...CUES.keys(), 'attack.end', 'deathmatch.end', 'push.end']);
export const ORIGINAL = '@original';
export const TRACK_PREFIX = 'Bros Overwatch Theme_';
export const AUDIO_EXTENSIONS = /\.(wav|mp3|ogg|aiff?)$/i;
export const blankProfile = () => ({ schemaVersion: 1, shared: [], versions: [] });
export const clamp = (n, min, max) => Math.min(max, Math.max(min, n));
export const roundTime = n => Math.round(n * 1000) / 1000;

export function trackName(filename) {
  const suffix = filename.replace(AUDIO_EXTENSIONS, '').slice(TRACK_PREFIX.length);
  return suffix.replaceAll('_', ' ').trim();
}

export function validTrack(filename) {
  if (typeof filename !== 'string' || filename.length > 120 || !filename.startsWith(TRACK_PREFIX) ||
      !AUDIO_EXTENSIONS.test(filename) || /[<>:"/\\|?*\x00-\x1f]/.test(filename)) return false;
  const { version, source } = trackParts(filename);
  return !!version.replaceAll('_', ' ').trim() &&
    (source === null ? version.toLowerCase() !== ORIGINAL : validSource(source));
}

export const validSource = source => typeof source === 'string' && source.length <= 100 && !!source.trim() &&
  !!source.replaceAll('_', ' ').trim() && !source.includes('__') && !/[<>:"/\\|?*\x00-\x1f]/.test(source);

export function trackParts(filename) {
  const stem = filename.replace(AUDIO_EXTENSIONS, '').slice(TRACK_PREFIX.length);
  const separator = stem.indexOf('__');
  return separator < 0 ? { version: stem, source: null }
    : { version: stem.slice(0, separator), source: stem.slice(separator + 2) };
}

export const versionKey = id => id === ORIGINAL ? ORIGINAL : trackParts(id).version.toLowerCase();

export function versionSettings(profile, id, create = false) {
  const key = versionKey(id);
  let version = profile.versions.find(item => versionKey(item.id) === key);
  if (!version && create) {
    version = { id, useShared: id !== ORIGINAL, cues: [] };
    profile.versions.push(version);
  }
  return version;
}

export function effectiveCue(profile, versionId, cueId) {
  const version = versionSettings(profile, versionId);
  const own = version?.cues.find(item => item.id === cueId);
  if (own) return own.enabled ? own : null;
  return (version?.useShared ?? versionId !== ORIGINAL)
    ? profile.shared.find(item => item.id === cueId && item.enabled) ?? null
    : null;
}

const numeric = (value, min, max, label) => {
  if (typeof value !== 'number' || !Number.isFinite(value) || value < min || value > max)
    throw new Error(`Neplatná hodnota ${label}.`);
  return value;
};

function normalizeCues(items, shared = false) {
  if (!Array.isArray(items) || items.length > savedCueIds.size) throw new Error('Neplatný seznam úseků.');
  const used = new Set();
  return items.map(item => {
    if (!item || !savedCueIds.has(item.id) || used.has(item.id) || typeof item.enabled !== 'boolean')
      throw new Error('Neznámý nebo duplicitní úsek.');
    used.add(item.id);
    if (!item.enabled && !shared) return { id: item.id, enabled: false };
    const start = numeric(item.start, 0, 3600, 'začátku');
    const end = numeric(item.end, start + .009999, 3600, 'konce');
    const length = end - start;
    if (typeof item.loop !== 'boolean' || !Array.isArray(item.effects) || item.effects.length > 2)
      throw new Error('Neplatné nastavení smyčky nebo efektů.');
    const kinds = new Set();
    const effects = item.effects.map(effect => {
      if (!effect || !['lowpass', 'echo'].includes(effect.kind) || kinds.has(effect.kind))
        throw new Error('Neznámý nebo duplicitní efekt.');
      kinds.add(effect.kind);
      const from = numeric(effect.from, 0, length + .000001, 'začátku efektu');
      const to = numeric(effect.to, from + .000001, length + .000001, 'konce efektu');
      const duration = to - from;
      const fadeIn = numeric(effect.fadeIn ?? 0, 0, duration + .000001, 'náběhu efektu');
      const fadeOut = numeric(effect.fadeOut ?? 0, 0, duration + .000001, 'útlumu efektu');
      if (fadeIn + fadeOut > duration + .000001) throw new Error('Náběh a útlum se musí vejít do časového okna efektu.');
      const window = { kind: effect.kind, from, to, fadeIn, fadeOut };
      if (effect.kind === 'lowpass') return { ...window, amount: numeric(effect.amount, 100, 16000, 'filtru') };
      return { ...window, amount: numeric(effect.amount, 0, .8, 'hlasitosti ozvěny'),
        delay: numeric(effect.delay, .02, 1, 'zpoždění ozvěny'), feedback: numeric(effect.feedback, 0, .7, 'dozvuku ozvěny') };
    });
    if (item.source != null && (shared || !validSource(item.source)))
      throw new Error('Doplňková stopa patří pouze k vlastnímu úseku verze.');
    const fadeIn = numeric(item.fadeIn, 0, length + .000001, 'fade in');
    const fadeOut = numeric(item.fadeOut, 0, length + .000001, 'fade out');
    if (fadeIn + fadeOut > length + .000001) throw new Error('Součet fade in a fade out přesahuje úsek.');
    const cue = { id: item.id, enabled: true, start, end, fadeIn, fadeOut, loop: item.loop, effects };
    if (item.source != null) cue.source = item.source;
    return cue;
  });
}

export function validateProfile(data) {
  if (!data || data.schemaVersion !== 1 || !Array.isArray(data.versions) || data.versions.length > 200)
    throw new Error('Tento JSON nemá podporovaný formát časování.');
  const ids = new Set();
  const versions = data.versions.map(version => {
    if (!version || (version.id !== ORIGINAL && (!validTrack(version.id) || trackParts(version.id).source ||
        versionKey(version.id) === ORIGINAL)) || typeof version.useShared !== 'boolean' || ids.has(versionKey(version.id)))
      throw new Error('Neplatný nebo duplicitní název verze.');
    ids.add(versionKey(version.id));
    return { id: version.id, useShared: version.useShared, cues: normalizeCues(version.cues) };
  });
  return { schemaVersion: 1, shared: normalizeCues(data.shared, true), versions };
}

export function cueWithinTrack(cue, duration) {
  return cue && cue.start >= 0 && cue.end - cue.start >= .009999 && cue.end <= duration + .001;
}
