import { GROUPS, CUES, ORIGINAL, blankProfile, clamp, roundTime, validateProfile,
  versionSettings, effectiveCue, cueWithinTrack, versionKey } from './profile.mjs';
import { PreviewPlayer, MatchPreview, matchTimeline } from './audio.mjs';
import { Timeline, timecode } from './timeline.mjs';

const $ = id => document.getElementById(id);
const player = new PreviewPlayer();
const matchPreview = new MatchPreview();
const timeline = new Timeline($('waveform'), moveMarker);
const timingFields = ['start', 'end', 'fadeIn', 'fadeOut'];
const firstAttackCue = new Map([['attack.setup_next', 'attack.setup'], ['attack.start_next', 'attack.start']]);
const copyCueChoices = new Map();
const effectTimingFields = [
  ['from', 'Od (s)', .001], ['to', 'Do (s)', .001],
  ['fadeIn', 'Fade in efektu (s)', .001], ['fadeOut', 'Fade out efektu (s)', .001],
];
const effectFields = {
  lowpass: [...effectTimingFields, ['amount', 'Mezní frekvence (Hz)', 1]],
  echo: [...effectTimingFields, ['amount', 'Hlasitost ozvěny (0–0,8)', .01],
    ['delay', 'Zpoždění (s)', .001], ['feedback', 'Dozvuk (0–0,7)', .01]],
};
let profile = blankProfile(), tracks = [], trackId = ORIGINAL, cueId = 'menu', token = '';
let dirty = false, writing = false, revision = 0, requestSerial = 0, timelineDirty = true, lastTime = -1;
let savedInSession = false;
let saveError = '';
let effectFadeSupport = false;
let multipleSources = false, uploading = false, uploadVersion = null;
let audioId = null, draftSource = '';
let resumeRange = null;
let gameTiming = null, timingUnavailable = false;
let matchSteps = [], matchButtons = [], matchPhase = -1;
const timingVariant = new Map();
const timingPlan = new Map();
const listeners = new Map();
const durations = new Map();
const shared = () => $('scope').value === 'shared';
const ownList = create => shared() ? profile.shared : versionSettings(profile, trackId, create)?.cues;
const ownCue = () => ownList(false)?.find(row => row.id === cueId);
const cueInScope = id => shared() ? profile.shared.find(row => row.id === id && row.enabled)
  : effectiveCue(profile, trackId, id);
const visibleCue = () => shared() ? ownCue() : cueInScope(cueId);
const selectedVersion = () => tracks.find(item => item.id === trackId);
const sourceFor = (source, version = selectedVersion()) => source
  ? version?.sources?.find(item => item.source.toLowerCase() === source.toLowerCase()) : version;
const selectedSource = () => shared() ? '' : visibleCue()?.source ?? draftSource;
const lengthOf = cue => roundTime(cue.end - cue.start);
const canPreview = cue => audioId === sourceFor(cue?.source)?.id && cueWithinTrack(cue, timeline.duration);
const timingChoices = () => gameTiming?.cues[cueId] ?? [];
const selectedTiming = (choices = timingChoices()) => choices[timingVariant.get(cueId)] ?? choices[0];
function currentTiming(timing = selectedTiming()) {
  if (!timing?.planning) return timing;
  const { initial, after } = timing.planning;
  const active = timingPlan.get(cueId) ?? initial;
  return { ...timing, duration: roundTime(active + after.at(-1).at),
    marks: [...timing.marks, ...after.map(mark => ({ ...mark, at: roundTime(active + mark.at) }))] };
}
const formatSeconds = value => roundTime(value).toLocaleString('cs-CZ') + ' s';

function message(text, error = false) {
  $('status').textContent = text;
  $('status').classList.toggle('error', error);
}

function markChanged() {
  stopMatch();
  saveError = '';
  dirty = true;
  revision++;
  timelineDirty = true;
}

function resetPreview() {
  if (player.active?.range) player.stop();
  resumeRange = null;
}

function renderTrackOptions(items) {
  for (const select of [$('track'), $('copy-from')]) {
    select.replaceChildren();
    if (select.id === 'copy-from') select.add(new Option('Sdílené časování', '@shared'));
    for (const track of items) {
      if (select.id === 'copy-from' && track.id === trackId) continue;
      select.add(new Option(track.label, track.id));
    }
  }
  $('track').value = trackId;
  const kit = $('match-potg-kit');
  const oldKit = kit.value;
  kit.replaceChildren(new Option('Stejný jako zápas', ''), ...items.map(track => new Option(track.label, track.id)));
  kit.value = items.some(track => track.id === oldKit) ? oldKit : '';
}

function renderList() {
  if (!$('cue-list').childElementCount) {
    for (const group of GROUPS) {
      const section = document.createElement('section');
      section.className = 'group';
      const title = document.createElement('h3');
      title.textContent = group.name;
      section.append(title);
      for (const [id, label] of group.cues) {
        const button = document.createElement('button');
        button.className = 'cue-button';
        const text = document.createElement('span'), status = document.createElement('small');
        text.textContent = label;
        button.append(text, status);
        button.addEventListener('click', () => {
          cueId = id;
          draftSource = '';
          run(syncAudio);
        });
        section.append(button);
        listeners.set(id, { button, status });
      }
      $('cue-list').append(section);
    }
  }
  let count = 0;
  for (const [id, { button, status }] of listeners) {
    const cue = effectiveCue(profile, trackId, id);
    if (cue) count++;
    button.setAttribute('aria-current', id === cueId);
    const source = cue && sourceFor(cue.source);
    const duration = durations.get(source?.id);
    const problem = !source ? 'Stopa chybí' : duration && !cueWithinTrack(cue, duration) ? 'Mimo délku stopy' : '';
    status.textContent = cue ? problem ? '!' : '✓' : '';
    status.title = cue ? problem || 'Nastaveno' : '';
  }
  $('cue-count').textContent = `${count}/${CUES.size}`;
}

function renderEffect(kind, cue) {
  const effect = cue?.effects.find(item => item.kind === kind);
  const fields = $('fields-' + kind);
  $('add-' + kind).disabled = !cue;
  $('add-' + kind).hidden = !!effect;
  $('remove-' + kind).hidden = !effect;
  $('preview-' + kind).hidden = !effect;
  $('preview-' + kind).disabled = !effect || !canPreview(cue);
  fields.hidden = !effect;
  if (!effect) return;
  const spec = effectFields[kind];
  if (!fields.childElementCount) {
    fields.append(...spec.map(([key, title, step]) => {
      const label = document.createElement('label');
      label.textContent = title;
      const input = document.createElement('input');
      input.type = 'number';
      input.min = 0;
      input.step = step;
      input.id = `fx-${kind}-${key}`;
      input.addEventListener('change', () => editEffect(kind, key, input.valueAsNumber));
      label.append(input);
      return label;
    }));
  }
  for (const [key] of spec) {
    const input = $(`fx-${kind}-${key}`);
    input.disabled = key.startsWith('fade') && !effectFadeSupport;
    input.value = effect[key] ?? 0;
  }
}

function gameTimingRange(cue, duration) {
  const start = cue?.start ?? newCueStart();
  const end = roundTime(start + duration);
  const source = sourceFor(cue ? cue.source : selectedSource());
  const loaded = !!timeline.duration && audioId === source?.id;
  return { start, end, loaded, fits: end <= Math.min(3600, timeline.duration) };
}

function renderGameTimingFit(cue, duration) {
  const fit = $('fit-game-timing');
  fit.hidden = duration == null;
  if (fit.hidden) return;
  const { loaded, fits } = gameTimingRange(cue, duration);
  fit.disabled = !loaded || !fits;
  fit.title = !loaded ? 'Nejdřív načti stopu.' : !fits ? 'Do konce stopy už se tento čas nevejde.'
    : cue ? '' : 'Vytvoří úsek od přehrávací značky.';
}

function renderGameTiming(cue) {
  const choices = timingChoices();
  const selected = selectedTiming(choices);
  const timing = currentTiming(selected);
  const variants = $('game-timing-variant');
  const index = choices.indexOf(selected);
  variants.hidden = choices.length < 2;
  if (variants.dataset.cue !== cueId || variants.options.length !== choices.length) {
    variants.replaceChildren(...choices.map((choice, i) => new Option(choice.label, i)));
    variants.dataset.cue = cueId;
  }
  if (index >= 0) variants.value = index;
  $('game-timing-description').textContent = timing?.description ?? (timingUnavailable
    ? 'Časy z projektu se nenačetly. Pokud editor běží od předchozí verze, ulož změny a spusť ho znovu.'
    : 'Načítám časy z projektu…');
  const plan = timing?.planning;
  $('game-timing-plan').hidden = !plan;
  if (plan) {
    const input = $('game-timing-active');
    input.max = Math.max(0, 3600 - plan.after.at(-1).at);
    if (document.activeElement !== input) input.value = timingPlan.get(cueId) ?? plan.initial;
  }
  const matchesSource = !!cue && !!timeline.duration && audioId === sourceFor(cue.source)?.id;
  $('game-timing-marks').replaceChildren(...(timing?.marks ?? []).map(mark => {
    const item = document.createElement('li');
    const time = roundTime((cue?.start ?? 0) + mark.at);
    const seekable = timing.relative && matchesSource && time <= timeline.duration;
    const content = document.createElement(seekable ? 'button' : 'span');
    const label = document.createElement('b');
    label.textContent = '+' + formatSeconds(mark.at);
    content.append(label, mark.label);
    if (seekable) {
      content.type = 'button';
      content.title = 'Najít místo ve stopě';
      content.onclick = () => {
        if (time < timeline.start || time > timeline.start + timeline.span)
          timeline.start = clamp(time - timeline.span / 2, 0, timeline.duration - timeline.span);
        moveMarker('playhead', time, true);
        render();
      };
    }
    item.append(content);
    return item;
  }));
  const duration = timing?.duration;
  const fit = $('fit-game-timing');
  renderGameTimingFit(cue, duration);
  fit.textContent = plan ? 'Nastavit konec podle scénáře' : 'Nastavit konec podle hry';
  $('game-timing-length').textContent = duration != null
    ? `${plan ? 'Délka scénáře' : 'Herní okno'} ${formatSeconds(duration)}${cue
      ? ' · délka úseku ' + formatSeconds(lengthOf(cue)) : ' · začátek úseku od přehrávací značky'}`
    : cue ? 'Délka úseku ' + formatSeconds(lengthOf(cue)) : '';
  const sync = $('game-timing-sync');
  sync.hidden = !timing || cueId === 'menu' || cueId === 'lobby';
  if (!sync.hidden)
    sync.textContent = `Časy jsou podle herních fází. Při spuštění nového úseku audio používá rezervu ${formatSeconds(gameTiming.audioDelay)}. Nástup může ovlivnit i síť nebo načtení audia.`;
}

function copyCueMessage(text = '', error = false) {
  const status = $('copy-cue-status');
  status.textContent = text;
  status.classList.toggle('error', error);
}

function renderCueCopy() {
  const select = $('copy-cue-from');
  const groups = GROUPS.flatMap(group => {
    const available = group.cues.filter(([id]) => id !== cueId && cueInScope(id));
    if (!available.length) return [];
    const options = document.createElement('optgroup');
    options.label = group.name;
    options.append(...available.map(([id, label]) => new Option(label, id)));
    return [options];
  });
  select.replaceChildren(new Option(groups.length ? 'Vyber zdrojovou událost' : 'Žádná další událost s nastaveným úsekem', ''), ...groups);
  select.disabled = !groups.length;
  select.value = copyCueChoices.get(cueId) ?? firstAttackCue.get(cueId) ?? '';
  if (select.selectedIndex < 0) select.value = '';
  const source = cueInScope(select.value);
  const timingDisabled = !source || !timeline.duration;
  $('copy-cue-timing').disabled = timingDisabled;
  $('copy-cue-both').disabled = timingDisabled;
  $('copy-cue-effects').disabled = !source?.effects.length || !visibleCue();
}

function copyCueParts(copyTiming, copyEffects) {
  const source = cueInScope($('copy-cue-from').value);
  const target = visibleCue();
  if (!source || (!copyTiming && !target)) return;
  const range = copyTiming ? source : target;
  if (copyTiming && !cueWithinTrack(range, timeline.duration)) {
    copyCueMessage('Rozsah zdroje se nevejde do cílové stopy.', true);
    return;
  }
  const effects = copyEffects ? source.effects : target?.effects ?? [];
  if (effects.some(effect => effect.to > range.end - range.start + .000001)) {
    copyCueMessage(copyTiming
      ? 'Stávající efekty se do nového rozsahu nevejdou. Použij Časování i efekty nebo uprav jejich délku.'
      : 'Efekty se do cílového úseku nevejdou. Použij Časování i efekty nebo úsek prodluž.', true);
    return;
  }
  const cue = editCue(copyTiming);
  if (!cue) return;
  if (copyTiming) for (const field of timingFields) cue[field] = source[field];
  if (copyEffects) cue.effects = structuredClone(effects);
  resetPreview();
  markChanged();
  render();
  copyCueMessage(copyTiming && copyEffects ? 'Časování i efekty převzaty.'
    : copyTiming ? 'Časování převzato.' : 'Efekty převzaty.');
}

function render() {
  const cue = visibleCue();
  const local = ownCue();
  const version = versionSettings(profile, trackId);
  const supported = !!timeline.duration;
  const hasShared = version?.useShared ?? trackId !== ORIGINAL;
  const source = selectedSource();
  const sourceTrack = sourceFor(source);
  const sources = selectedVersion()?.sources ?? [];
  const sourceSelect = $('cue-source');
  sourceSelect.replaceChildren(new Option('Hlavní stopa', ''),
    ...sources.map(item => new Option(item.label, item.source)));
  if (source && !sourceTrack) sourceSelect.add(new Option('Chybí stopa ' + source, source));
  sourceSelect.value = sourceTrack?.source ?? source;
  sourceSelect.disabled = shared() || !multipleSources || !token || !sources.length && !source;
  $('upload').disabled = uploading || !token;
  $('upload-source').disabled = uploading || !token || !multipleSources;
  $('cue-title').textContent = CUES.get(cueId).label;
  $('cue-description').textContent = source && !sourceTrack ? 'Přidej chybějící stopu nebo vyber jinou.'
    : cue && supported && !canPreview(cue) ? 'Úsek přesahuje délku vybrané stopy.' : '';
  $('inheritance').textContent = shared() ? 'Sdílené časování používá hlavní stopu každé verze.'
    : local ? local.enabled ? 'Vlastní časování této verze.' : 'Sdílený úsek je pro tuto verzi vypnutý.'
      : cue ? 'Sdílený úsek. První změna vytvoří vlastní kopii.' : 'Pro tuto verzi zatím není nastavený úsek.';
  $('use-shared').checked = hasShared;
  $('add-cue').hidden = !!cue;
  $('add-cue').disabled = !supported || timeline.duration < .01;
  $('remove-cue').hidden = !cue;
  $('match-menu').hidden = cueId !== 'lobby' || shared() || !effectiveCue(profile, trackId, 'menu');
  $('reset-cue').hidden = shared() || !local;
  $('range-fields').hidden = !cue;
  $('preview').disabled = !canPreview(cue);
  $('zoom-cue').disabled = !canPreview(cue);
  for (const button of ['play', 'stop', 'zoom-in', 'zoom-out', 'zoom-all', 'pan', 'playhead']) $(button).disabled = !supported;
  $('pan').value = timeline.duration > timeline.span ? timeline.start / (timeline.duration - timeline.span) : 0;
  $('total').textContent = supported ? '/ ' + timecode(timeline.duration) : '';
  $('save').disabled = writing || !dirty || !token;
  const saveState = $('save-state');
  saveState.dataset.dirty = dirty;
  saveState.textContent = writing ? 'Ukládám…' : saveError || (dirty ? 'Neuložené změny' : savedInSession ? 'Uloženo' : '');
  if (cue) {
    for (const key of timingFields) $(key).value = cue[key];
    $('loop').disabled = !!currentTiming()?.singlePass;
    $('loop').checked = !$('loop').disabled && cue.loop;
  }
  $('effect-hint').textContent = cue ? 'Časy efektů se počítají od začátku úseku.' : 'Nejdřív nastav úsek.';
  $('effect-restart').hidden = !token || effectFadeSupport;
  for (const kind of Object.keys(effectFields)) renderEffect(kind, cue);
  renderGameTiming(cue);
  renderCueCopy();
  renderList();
  timelineDirty = true;
}

const newCueStart = () => roundTime(clamp(player.time, 0, Math.max(0, timeline.duration - .01)));

function editCue(makeNew = false, start = newCueStart()) {
  let cue = ownCue();
  if (cue?.enabled) return cue;
  const existing = visibleCue();
  if (!existing && !makeNew) return null;
  cue = existing ? structuredClone(existing) : { id: cueId, enabled: true, start,
    end: roundTime(Math.min(timeline.duration, start + 10)), loop: CUES.get(cueId).loop,
    fadeIn: 0, fadeOut: 0, effects: [] };
  if (!existing && !shared() && draftSource) cue.source = draftSource;
  const list = ownList(true);
  const index = list.findIndex(item => item.id === cueId);
  if (index < 0) list.push(cue);
  else list[index] = cue;
  return cue;
}

function clampEffectFades(effect) {
  const duration = effect.to - effect.from;
  effect.fadeIn ??= 0;
  effect.fadeOut ??= 0;
  if (effect.fadeIn > duration + .000001) effect.fadeIn = duration;
  if (effect.fadeIn + effect.fadeOut > duration + .000001)
    effect.fadeOut = Math.max(0, duration - effect.fadeIn);
}

function adjustRange(cue, key, time) {
  if (key === 'start') cue.start = roundTime(clamp(time, 0, Math.min(timeline.duration - .01, cue.end - .01)));
  else cue.end = roundTime(clamp(time, Math.min(timeline.duration, cue.start + .01), timeline.duration));
  if (cue.start >= cue.end - .009999) cue.start = roundTime(Math.max(0, cue.end - .01));
  const length = lengthOf(cue);
  cue.fadeIn = Math.min(cue.fadeIn, length);
  cue.fadeOut = roundTime(Math.min(cue.fadeOut, length - cue.fadeIn));
  cue.effects = cue.effects.filter(effect => effect.from < length);
  for (const effect of cue.effects) {
    effect.to = Math.min(effect.to, length);
    clampEffectFades(effect);
  }
}

function moveMarker(key, time, seek) {
  if (key === 'playhead') {
    if (seek) {
      const wasPlaying = !!player.active;
      player.stop(time);
      if (resumeRange && (time < resumeRange.start || time >= resumeRange.end)) resumeRange = null;
      if (wasPlaying) run(() => player.play(time, resumeRange));
    } else if (!player.active) player.playhead = time;
    timelineDirty = true;
    return;
  }
  if (key.startsWith('effect:')) {
    const cue = visibleCue();
    const [, kind, boundary] = key.split(':');
    if (cue) editEffect(kind, boundary, time - cue.start);
  } else editBoundary(key, time);
}

function editBoundary(key, value, newStart) {
  if (!Number.isFinite(value) || !timeline.duration) { render(); return; }
  const cue = editCue(newStart !== undefined, newStart);
  if (!cue) return;
  resetPreview();
  if (key === 'start' || key === 'end') adjustRange(cue, key, value);
  else cue[key] = roundTime(clamp(value, 0, Math.max(0, lengthOf(cue) - cue[key === 'fadeIn' ? 'fadeOut' : 'fadeIn'])));
  markChanged();
  render();
}

function editEffect(kind, key, value) {
  if (!Number.isFinite(value)) { render(); return; }
  const cue = editCue(), effect = cue?.effects.find(item => item.kind === kind);
  if (!effect) return;
  resetPreview();
  const duration = roundTime(effect.to - effect.from);
  const bounds = {
    from: [0, effect.to - .001], to: [effect.from + .001, lengthOf(cue)],
    fadeIn: [0, Math.max(0, duration - (effect.fadeOut ?? 0))],
    fadeOut: [0, Math.max(0, duration - (effect.fadeIn ?? 0))],
    amount: effect.kind === 'lowpass' ? [100, 16000] : [0, .8], delay: [.02, 1], feedback: [0, .7],
  };
  effect[key] = roundTime(clamp(value, ...bounds[key]));
  clampEffectFades(effect);
  markChanged();
  render();
}

async function api(url, options = {}) {
  const response = await fetch(url, options);
  if (!response.ok) {
    const problem = await response.json().catch(() => ({}));
    throw new Error(problem.error ?? `Chyba ${response.status}.`);
  }
  return response;
}

const run = task => Promise.resolve().then(task).catch(error => message(error.message, true));

async function refreshGameTiming() {
  try {
    gameTiming = await (await api('/api/game-timing')).json();
    timingUnavailable = false;
    delete $('game-timing-variant').dataset.cue;
  } catch {
    gameTiming = null;
    timingUnavailable = true;
  }
  const modes = $('match-mode');
  const mode = modes.value;
  modes.replaceChildren(...(gameTiming?.scenarios ?? []).map(item => new Option(item.label, item.id)));
  if ([...modes.options].some(option => option.value === mode)) modes.value = mode;
  renderMatch();
  render();
}

function stopMatch(position = 0) {
  matchPreview.stop(position);
  $('match-stop').disabled = true;
  $('match-status').textContent = '';
}

function renderMatch() {
  stopMatch();
  const scenario = gameTiming?.scenarios?.find(item => item.id === $('match-mode').value);
  matchSteps = scenario ? matchTimeline(scenario) : [];
  matchButtons = matchSteps.map((step, index) => {
    const row = document.createElement('li');
    const button = document.createElement('button');
    const time = document.createElement('time');
    time.textContent = timecode(step.start);
    button.append(time, step.label);
    button.title = 'Přehrát od 4 sekund před touto fází';
    button.onclick = () => run(() => playMatch(Math.max(0, step.start - 4)));
    row.append(button);
    return row;
  });
  matchPhase = -1;
  $('match-steps').replaceChildren(...matchButtons);
  $('match-play').disabled = !matchSteps.length;
  if (!matchSteps.length) $('match-status').textContent = 'Pro simulaci spusť znovu hudební editor.';
}

async function playMatch(position) {
  if (!matchSteps.length) return;
  player.stop();
  resumeRange = null;
  stopMatch(position);
  const request = matchPreview.serial;
  $('match-stop').disabled = false;
  $('match-status').textContent = 'Načítám hudbu…';
  const potgKit = $('match-potg-kit').value || trackId;
  const buffers = new Map();
  const getBuffer = id => {
    if (!buffers.has(id)) buffers.set(id, id === audioId && player.buffer
      ? Promise.resolve(player.buffer)
      : api('/api/audio?id=' + encodeURIComponent(id)).then(response => response.arrayBuffer())
        .then(bytes => matchPreview.decode(bytes)));
    return buffers.get(id);
  };
  const steps = matchSteps;
  matchPreview.context ??= player.context ?? new AudioContext();
  try {
    await matchPreview.context.resume();
    const playback = await Promise.all(steps.map(async step => {
      if (!step.cue || step.end <= position) return step;
      const potg = step.cue === 'potg';
      const kit = potg ? potgKit : trackId;
      const version = tracks.find(item => item.id === kit);
      for (const id of [step.cue, step.fallback].filter(Boolean)) {
        const cue = effectiveCue(profile, kit, id);
        if (!cue) continue;
        const track = sourceFor(cue.source, version);
        const buffer = track && await getBuffer(track.id).catch(() => null);
        if (buffer && cue.start < buffer.duration && cue.end <= buffer.duration + .1) return { ...step, playback: {
          cue: { ...cue, end: Math.min(cue.end, buffer.duration), loop: cue.loop && !step.singlePass },
          buffer, volume: potg ? gameTiming.potgMusicGain ?? 1 : gameTiming.matchMusicGain ?? 1,
        } };
      }
      if (potg) {
        const buffer = await getBuffer('@potg-intro').catch(() => null);
        if (buffer) return { ...step, playback: {
          cue: { start: 0, end: buffer.duration, fadeIn: 0, fadeOut: 0, loop: false, effects: [] }, buffer, volume: .9,
        }, fallbackPlayed: true };
      }
      return { ...step, missing: true };
    }));
    if (matchPreview.serial !== request) return;
    const missing = new Set(playback.filter(step => step.missing).map(step => step.cue)).size;
    $('match-status').textContent = [
      missing ? `Ticho u ${missing} nenastavených nebo nedostupných úseků.` : '',
      playback.some(step => step.fallbackPlayed) ? 'POTG použije původní znělku.' : '',
    ].filter(Boolean).join(' ');
    matchPreview.start(playback, position, gameTiming.audioDelay, gameTiming.captureMix);
  } catch (error) {
    if (matchPreview.serial !== request) return;
    stopMatch(position);
    throw error;
  }
}

$('match-mode').onchange = renderMatch;
$('match-potg-kit').onchange = () => stopMatch();
$('match-play').onclick = () => run(() => playMatch(0));
$('match-stop').onclick = () => stopMatch();
$('match-preview').ontoggle = () => { if (!$('match-preview').open) stopMatch(); };

function chooseTrack(id, decoded = null) {
  stopMatch();
  trackId = id;
  draftSource = '';
  $('scope').value = 'version';
  renderTrackOptions(tracks);
  return syncAudio(decoded);
}

async function syncAudio(decoded = null) {
  copyCueMessage();
  resetPreview();
  const source = selectedSource();
  const id = sourceFor(source)?.id;
  if (id && id === audioId && player.buffer) { render(); return; }
  const request = ++requestSerial;
  audioId = id;
  player.load(null);
  timeline.load(null);
  $('wave-message').textContent = id ? 'Načítám stopu…' : 'Stopa ve složce chybí.';
  $('wave-message').hidden = false;
  render();
  if (!id) return;
  try {
    const buffer = decoded ?? await player.decode(await (await api('/api/audio?id=' + encodeURIComponent(id))).arrayBuffer());
    if (request !== requestSerial) return;
    durations.set(id, buffer.duration);
    player.load(buffer);
    timeline.load(buffer);
    $('wave-message').hidden = true;
    render();
  } catch (error) {
    if (request !== requestSerial) return;
    $('wave-message').textContent = 'Stopu se nepodařilo přehrát. Zkus WAV, MP3 nebo OGG.';
    throw error;
  }
}

$('track').addEventListener('change', () => run(() => chooseTrack($('track').value)));
$('scope').addEventListener('change', () => { draftSource = ''; run(syncAudio); });
$('cue-source').onchange = () => {
  const source = $('cue-source').value;
  const cue = editCue();
  if (cue) {
    if (source) cue.source = source;
    else delete cue.source;
    markChanged();
  } else draftSource = source;
  run(syncAudio);
};
$('match-menu').onclick = () => {
  const menu = effectiveCue(profile, trackId, 'menu');
  if (!menu || cueId !== 'lobby' || shared()) return;
  const prior = visibleCue();
  const lobby = { ...structuredClone(menu), id: 'lobby', effects: [] };
  const length = lengthOf(lobby);
  if (prior) {
    lobby.fadeIn = Math.min(prior.fadeIn, length);
    lobby.fadeOut = roundTime(Math.min(prior.fadeOut, length - lobby.fadeIn));
    lobby.effects = structuredClone(prior.effects.filter(effect => effect.from < length));
    for (const effect of lobby.effects) {
      effect.to = Math.min(effect.to, length);
      clampEffectFades(effect);
    }
  }
  const list = ownList(true);
  const old = list.findIndex(item => item.id === 'lobby');
  if (old < 0) list.push(lobby);
  else list[old] = lobby;
  draftSource = '';
  markChanged();
  run(syncAudio);
};
$('add-cue').onclick = () => { editCue(true); markChanged(); render(); };
$('copy-cue-from').onchange = event => {
  copyCueChoices.set(cueId, event.target.value);
  copyCueMessage();
  renderCueCopy();
};
$('copy-cue-timing').onclick = () => copyCueParts(true, false);
$('copy-cue-effects').onclick = () => copyCueParts(false, true);
$('copy-cue-both').onclick = () => copyCueParts(true, true);
$('game-timing-variant').onchange = event => {
  timingVariant.set(cueId, Number(event.target.value));
  resetPreview();
  render();
};
$('fit-game-timing').onclick = () => {
  const cue = visibleCue(), duration = currentTiming()?.duration;
  if (duration == null) return;
  const { start, end, loaded, fits } = gameTimingRange(cue, duration);
  if (loaded && fits) editBoundary('end', end, start);
  else renderGameTimingFit(cue, duration);
};
$('game-timing-active').onchange = event => {
  const input = event.target;
  const plan = selectedTiming()?.planning;
  if (!plan) return;
  const active = Number.isFinite(input.valueAsNumber) ? roundTime(clamp(input.valueAsNumber, 0, Number(input.max)))
    : timingPlan.get(cueId) ?? plan.initial;
  timingPlan.set(cueId, active);
  input.value = active;
  render();
};
$('remove-cue').onclick = () => {
  const list = ownList(true);
  const index = list.findIndex(item => item.id === cueId);
  if (index >= 0) list.splice(index, 1);
  if (!shared()) list.push({ id: cueId, enabled: false });
  draftSource = '';
  markChanged(); run(syncAudio);
};
$('reset-cue').onclick = () => {
  const version = versionSettings(profile, trackId, true);
  version.useShared = true;
  version.cues = version.cues.filter(item => item.id !== cueId);
  draftSource = '';
  markChanged(); run(syncAudio);
};
for (const key of timingFields) $(key).addEventListener('change', () => editBoundary(key, $(key).valueAsNumber));
$('loop').onchange = () => {
  const cue = editCue();
  if (!cue) return;
  cue.loop = $('loop').checked;
  resetPreview();
  markChanged(); render();
};
for (const kind of Object.keys(effectFields)) {
  $('add-' + kind).onclick = () => {
    const cue = editCue();
    if (!cue || cue.effects.some(effect => effect.kind === kind)) return;
    const timing = { kind, from: 0, to: lengthOf(cue), fadeIn: 0, fadeOut: 0 };
    cue.effects.push(kind === 'lowpass' ? { ...timing, amount: 1250 }
      : { ...timing, amount: .2, delay: .24, feedback: .28 });
    resetPreview();
    markChanged(); render();
  };
  $('remove-' + kind).onclick = () => {
    const cue = editCue();
    if (!cue) return;
    cue.effects = cue.effects.filter(effect => effect.kind !== kind);
    resetPreview();
    markChanged(); render();
  };
  $('preview-' + kind).onclick = () => run(() => {
    const cue = visibleCue();
    const effect = cue?.effects.find(item => item.kind === kind);
    if (effect) return previewCue(cue, cue.start + Math.max(0, effect.from - 1));
  });
}
$('use-shared').onchange = () => {
  versionSettings(profile, trackId, true).useShared = $('use-shared').checked;
  draftSource = '';
  markChanged(); run(syncAudio);
};
$('copy').onclick = () => {
  const source = $('copy-from').value;
  const cues = source === '@shared' ? profile.shared.filter(cue => CUES.has(cue.id))
    : [...CUES.keys()].map(id => effectiveCue(profile, source, id)).filter(Boolean);
  const version = versionSettings(profile, trackId, true);
  const unavailable = new Set(cues.filter(cue => cue.source && !sourceFor(cue.source)).map(cue => cue.id));
  const transferable = cues.filter(cue => !unavailable.has(cue.id));
  version.cues = [...structuredClone(transferable), ...version.cues.filter(cue => !CUES.has(cue.id) || unavailable.has(cue.id))];
  version.useShared = false;
  $('scope').value = 'version';
  draftSource = '';
  markChanged(); run(syncAudio);
  message(`Zkopírováno ${transferable.length} úseků.` +
    (unavailable.size ? ` Přeskočeno ${unavailable.size} úseků s chybějící stopou.` : ''));
};

async function previewCue(cue, startAt) {
  if (!canPreview(cue)) return;
  stopMatch();
  resumeRange = structuredClone(cue);
  if (currentTiming()?.singlePass) resumeRange.loop = false;
  resumeRange.end = Math.min(resumeRange.end, player.buffer.duration);
  await player.play(startAt, resumeRange);
}
$('preview').onclick = () => run(() => {
  const cue = visibleCue();
  if (cue) return previewCue(cue, cue.start);
});
$('play').onclick = () => run(async () => {
  stopMatch();
  if (player.active) { player.stop(); return; }
  if (resumeRange && player.time >= resumeRange.end) resumeRange = null;
  await player.play(player.playhead, resumeRange);
});
$('stop').onclick = () => { player.stop(resumeRange?.start ?? 0); resumeRange = null; timelineDirty = true; };
$('playhead').onchange = () => {
  const value = $('playhead').valueAsNumber;
  moveMarker('playhead', Number.isFinite(value) ? clamp(value, 0, timeline.duration) : player.time, true);
};
$('zoom-in').onclick = () => { timeline.zoom(.5, player.time); render(); };
$('zoom-out').onclick = () => { timeline.zoom(2, player.time); render(); };
$('zoom-all').onclick = () => { timeline.start = 0; timeline.span = timeline.duration; render(); };
$('zoom-cue').onclick = () => {
  const cue = visibleCue();
  if (!canPreview(cue)) return;
  timeline.span = Math.min(timeline.duration, Math.max(1, (cue.end - cue.start) * 1.15));
  timeline.start = clamp((cue.start + cue.end - timeline.span) / 2, 0, timeline.duration - timeline.span);
  render();
};
$('pan').oninput = () => { timeline.start = (timeline.duration - timeline.span) * Number($('pan').value); timelineDirty = true; };
document.addEventListener('keydown', event => {
  if (event.code === 'Space' && !event.target.matches('input, button, select, summary')) {
    event.preventDefault(); $('play').click();
  }
});

$('save').onclick = () => run(async () => {
  const data = validateProfile(profile);
  if (!multipleSources && data.versions.some(version => version.cues.some(cue => cue.source)))
    throw new Error('Znovu spusť editor, aby se uložilo přiřazení stop. Rozpracované změny si můžeš exportovat do JSONu.');
  if (!effectFadeSupport && [data.shared, ...data.versions.map(version => version.cues)].some(cues =>
    cues.some(cue => cue.effects?.some(effect => effect.fadeIn > 0 || effect.fadeOut > 0))))
    throw new Error('Znovu spusť editor, aby se uložil i fade efektů. Rozpracované změny si můžeš exportovat do JSONu.');
  const savedRevision = revision;
  saveError = '';
  writing = true;
  render();
  try {
    if (gameTiming && !gameTiming.cues['attack.start_next'] &&
        [data.shared, ...data.versions.map(version => version.cues)].some(cues => cues.some(cue => cue.id === 'attack.start_next')))
      throw new Error('Běží stará verze editoru. Exportuj rozpracované změny do JSONu a spusť editor znovu.');
    await api('/api/profile', { method: 'PUT', headers: { 'Content-Type': 'application/json', 'X-Editor-Token': token },
      body: JSON.stringify(data) });
    dirty = revision !== savedRevision;
    savedInSession = true;
    message(dirty ? 'Uložena předchozí verze. Novější úpravy ještě nejsou uložené.' : 'Časování uloženo do hry.');
  } catch (error) {
    saveError = 'Neuloženo';
    throw error;
  } finally { writing = false; render(); }
});
$('import').onclick = () => $('json-file').click();
$('json-file').onchange = () => run(async () => {
  const file = $('json-file').files[0];
  $('json-file').value = '';
  if (!file) return;
  const imported = validateProfile(JSON.parse(await file.text()));
  profile = imported;
  draftSource = '';
  markChanged();
  await syncAudio();
  message('JSON je načtený. Pro použití v Unity klikni na Uložit do hry.');
});
$('export').onclick = () => run(() => {
  const url = URL.createObjectURL(new Blob([JSON.stringify(validateProfile(profile), null, 2) + '\n'], { type: 'application/json' }));
  const link = document.createElement('a');
  link.href = url; link.download = 'cues.json'; link.click();
  setTimeout(() => URL.revokeObjectURL(url), 1000);
});
$('refresh').onclick = () => run(async () => {
  void refreshGameTiming();
  const info = await (await api('/api/library')).json();
  token = info.token;
  effectFadeSupport = info.effectFades === true;
  multipleSources = info.multipleSources === true;
  tracks = info.tracks;
  if (!dirty) profile = info.profile;
  const match = tracks.find(item => versionKey(item.id) === versionKey(trackId));
  if (match?.id !== trackId) await chooseTrack(match?.id ?? ORIGINAL);
  else { renderTrackOptions(tracks); await syncAudio(); }
  message(`Ve složce je ${tracks.length - 1} dalších verzí.`);
});
$('upload').onclick = () => { uploadVersion = null; $('audio-file').click(); };
$('upload-source').onclick = () => { uploadVersion = trackId; $('audio-file').click(); };
$('audio-file').onchange = () => run(async () => {
  const file = $('audio-file').files[0];
  const target = uploadVersion;
  $('audio-file').value = '';
  if (!file) return;
  if (file.size > 150 * 1024 * 1024) throw new Error('Maximum je 150 MB na stopu.');
  uploading = true;
  render();
  message('Importuji stopu…');
  try {
    const buffer = await player.decode(await file.arrayBuffer());
    const query = new URLSearchParams({ name: file.name });
    if (target !== null) query.set('version', target);
    const info = await (await api('/api/tracks?' + query, {
      method: 'POST', headers: { 'X-Editor-Token': token }, body: file,
    })).json();
    tracks = info.tracks;
    if (target === null) {
      await chooseTrack(info.id, buffer);
      message(`Verze ${selectedVersion().label} je ve složce hry.`);
    } else {
      durations.set(info.id, buffer.duration);
      const version = tracks.find(item => item.id === target);
      if (target === trackId && sourceFor(selectedSource())?.id === info.id) await syncAudio(buffer);
      else render();
      message(`Stopa ${info.source} byla přidaná do verze ${version.label}. Přiřadíš ji přes Stopa pro tuto událost.`);
    }
  } finally { uploading = false; render(); }
});

window.addEventListener('beforeunload', event => {
  if (dirty) { event.preventDefault(); event.returnValue = ''; }
});
new ResizeObserver(() => { timelineDirty = true; }).observe($('waveform'));
function repaint() {
  const matchTime = matchPreview.time;
  if ($('match-preview').open) {
    const clock = timecode(matchTime);
    if ($('match-clock').textContent !== clock) $('match-clock').textContent = clock;
    const phase = matchPreview.started === null ? -1 : matchSteps.findIndex(step => matchTime >= step.start && matchTime < step.end);
    if (phase !== matchPhase) {
      matchButtons[matchPhase]?.firstChild.removeAttribute('aria-current');
      matchButtons[phase]?.firstChild.setAttribute('aria-current', 'true');
      matchPhase = phase;
    }
    if (matchPreview.started === null && matchTime > 0 && matchTime === matchSteps.at(-1)?.end) $('match-stop').disabled = true;
  }
  const time = player.time;
  if (timelineDirty || Math.abs(time - lastTime) > .005) {
    const cue = visibleCue();
    const timing = currentTiming();
    if (!cue) renderGameTimingFit(cue, timing?.duration);
    timeline.draw(cue, time, timing?.relative ? timing.marks : []);
    $('timecode').textContent = timecode(time);
    if (document.activeElement !== $('playhead')) $('playhead').value = roundTime(time);
    lastTime = time;
    timelineDirty = false;
  }
  const playLabel = player.active ? 'Ⅱ Pozastavit'
    : resumeRange && time < resumeRange.end ? '▶ Pokračovat v náhledu' : '▶ Přehrát stopu';
  if ($('play').textContent !== playLabel) $('play').textContent = playLabel;
  const range = player.active?.range;
  const activeEffects = range?.effects.filter(effect => time - range.start >= effect.from && time - range.start < effect.to);
  const mode = !player.active ? '' : !range ? 'Přehrávání stopy bez efektů'
    : activeEffects.length ? 'Právě zní ' + activeEffects.map(effect => effect.kind === 'lowpass' ? 'tlumení' : 'ozvěna').join(' a ')
      : 'Náhled úseku · mimo časová okna efektů';
  if ($('preview-mode').textContent !== mode) $('preview-mode').textContent = mode;
  requestAnimationFrame(repaint);
}
render();
requestAnimationFrame(repaint);
void refreshGameTiming();
run(async () => {
  const info = await (await api('/api/library')).json();
  token = info.token;
  effectFadeSupport = info.effectFades === true;
  multipleSources = info.multipleSources === true;
  tracks = info.tracks;
  profile = info.profile;
  await chooseTrack(ORIGINAL);
});
