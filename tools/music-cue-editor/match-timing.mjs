import { readFile } from 'node:fs/promises';
import { join } from 'node:path';
import { roundTime } from './dist/profile.mjs';

const number = /(\d*\.?\d+)f?/.source;
const seconds = value => `${roundTime(value).toLocaleString('cs-CZ')} s`;

function readNumber(source, expression) {
  const value = new RegExp(expression.replace('#', number)).exec(source)?.[1];
  if (value === undefined) throw new Error(`Časování hry neobsahuje ${expression}.`);
  return Number(value);
}

const field = (source, name) => readNumber(source, `\\b${name}\\s*=\\s*#\\b`);
const mark = (at, label) => ({ at: roundTime(at), label });
const guide = (label, description, marks = [], duration = null, relative = true) =>
  ({ label, description, marks, duration: duration === null ? null : roundTime(duration), relative });
const fixed = (label, description, duration, end) =>
  guide(label, description, [mark(duration, end)], duration);

export async function readMatchTiming(assets) {
  const read = async name => (await readFile(join(assets, 'Scripts', `${name}.cs`), 'utf8'))
    .replace(/\/\*[\s\S]*?\*\/|\/\/.*$/gm, '');
  const [capture, transition, view, push, match, adaptive, sound, figure, floor, potg, recorder, scene] = await Promise.all([
    ...['MatchManagerCapture', 'MatchManagerCaptureTransition', 'CaptureTransitionView', 'MatchManagerPush',
      'MatchManager', 'AdaptiveMusic', 'MusicCuePlayer', 'HangingFigure', 'FoldingFloor', 'PotgUI', 'PotgRecorder'].map(read),
    readFile(join(assets, 'Scenes', 'SampleScene.unity'), 'utf8'),
  ]);
  const introMusic = field(await read('GameIntroUI'), 'ShotAt');
  const setup = field(capture, 'SetupSeconds');
  const attackSeconds = field(capture, 'AttackSeconds');
  const attackLimitStep = field(capture, 'AttackLimitStep');
  const maxAttackLimit = field(capture, 'MaxAttackLimit');
  const intermission = field(capture, 'IntermissionSeconds');
  const lock = field(capture, 'UnlockNextSeconds');
  const fade = field(transition, 'CaptureTransitionSeconds');
  const overtimeGrace = field(capture, 'OvertimeGrace');
  const overtimeOnPoint = 8;
  const teleport = field(transition, 'CaptureTeleportDelay');
  const fadeIn = readNumber(view, 'age\\s*/\\s*#');
  const fadeOut = readNumber(view, '\\(duration-age\\)\\s*/\\s*#');
  const beforePotg = readNumber(match, 'WaitForSeconds\\(#\\)');
  const pushSetup = field(push, 'PushSetupSeconds');
  const pushIntermission = field(push, 'PushIntermissionSeconds');
  const pushBlack = field(push, 'PushBlackAt');
  const pushOvertimeGrace = field(push, 'PushOvertimeGrace');
  // 2. kolo tlacenice: od presunu hracu bezi odpocet prodlouzeny o zbytek zatmaveni
  const pushNextSetup = fade - teleport + pushSetup;
  const pushSwap = fade + pushIntermission;
  const nextSetup = fade - teleport + setup;
  const swap = fade + intermission;
  const fadeMarks = (start, length, move) => [
    mark(start + fadeIn, 'Úplně černá obrazovka'),
    mark(start + move, 'Přesun hráčů'),
    mark(start + length - fadeOut, 'Začíná rozjasnění'),
    mark(start + length, 'Obraz je zpátky, odpočet se rozbíhá'),
  ];

  const point = [guide('Běžný přechod',
    `Hudba začíná zabráním bodu. Po přechodu (${seconds(fade)}) běží odemykání (${seconds(lock)}).`,
    [...fadeMarks(0, fade, teleport), mark(fade + lock, 'Další bod se odemkne')], fade + lock)];
  const figureTime = ['GrabTime', 'PauseTime', 'PullTime', 'TopTime'].reduce((sum, key) => sum + field(figure, key), 0);
  const filmTail = readNumber(floor, 'HangingFigure\\.Duration\\s*\\+\\s*duration\\s*\\+\\s*#');
  const filmHold = readNumber(capture, 'film\\s*\\+\\s*#');
  const filmTransition = /CapturePresentationState\.NextPoint[\s\S]*?(\d*\.?\d+)f\s*,\s*CaptureAction\.CutsceneTeleport\s*,\s*(\d*\.?\d+)f/.exec(capture);
  if (!filmTransition) throw new Error('Časování přesunu po scénce chybí.');
  const [, filmFade, filmMove] = filmTransition.map(Number);
  const cutscenes = new Set();
  const pointFilms = new Map();
  for (const entry of scene.matchAll(/Assembly-CSharp::FoldingFloor\r?\n {2}unlockAfter: (\d+)\r?\n(?:(?!^---)[^\n]*\n){0,10}? {2}duration: (\d*\.?\d+)/gm)) {
    const [, after, change] = entry;
    const key = `${after}/${change}`;
    if (cutscenes.has(key)) continue;
    cutscenes.add(key);
    const film = figureTime + Number(change) + filmTail + filmHold;
    const total = filmFade + lock;
    pointFilms.set(Number(after), { film, total });
    point.push({
      ...guide(`Domašov · ${String.fromCharCode(64 + Number(after))} → ${String.fromCharCode(65 + Number(after))}`,
        `Po zabrání bodu běží scénka s pauzou celkem ${seconds(film)}. Hudba zazní jednou od začátku následného zatmavení.`,
        [mark(0, 'Konec scénky · nástup hudby'), ...fadeMarks(0, filmFade, filmMove),
          mark(total, 'Další bod se odemkne')], total),
      singlePass: true,
    });
  }

  const results = [guide('Výsledky', 'Začínají po POTG, případně rovnou bez záznamu. Smyčku nastavíš u úseku.')];
  const start = unlock => [guide('Jednorázový nástup', unlock, [mark(0, 'Nástup hudby')])];
  const beforeUnlock = 'Úsek se spouští v okamžiku otevření. Délku určuje nastavený hudební úsek a další herní událost jej může přerušit.';
  const potgIntro = field(potg, 'IntroSeconds');
  const potgReplay = field(recorder, 'ClipSeconds');
  const potgOutro = field(potg, 'OutroSeconds');
  const potgMaxReplay = field(recorder, 'MaxClipSeconds') + readNumber(recorder, 'seconds\\s*=\\s*sinceUlt\\s*\\+\\s*#');
  const potgFade = potgIntro + potgReplay;
  const potgTotal = potgFade + potgOutro;
  const potgWindow = guide('Průběh POTG',
    `Se začátkem úvodní scénky nastoupí hudba a ve hře zazní hláška „Play of the Game“. Na buildup máš ${seconds(potgIntro)} u každého hrdiny. Pak začíná replay, běžně na ${seconds(potgReplay)}. Podle záznamu může být kratší nebo trvat až téměř ${seconds(potgMaxReplay)}. Po replayi následuje ${seconds(potgOutro)} zatmavení.`,
    [mark(0, 'Úvodní scénka · nástup hudby a hlášky'), mark(potgIntro, 'Konec buildupu · začátek replaye'),
      mark(potgFade, 'Začátek zatmavení při běžném replayi'), mark(potgTotal, 'Konec POTG při běžném replayi')]);
  const nearEnd = roundTime(field(adaptive, 'PushNearEndFraction') * 100);
  const pushOverview = guide('Přehled od konce 1. kola',
    `Časy od konce 1. kola tlačenice. Zatmavení s výsledkem trvá ${seconds(fade)}, mezihra ${seconds(pushIntermission)}. Pak druhé zatmavení: za tmy se vymění strany a po ${seconds(teleport)} se hráči přesunou na nové základny.`,
    [mark(0, 'Konec 1. kola a začátek zatmavení'), mark(fade, 'Začíná mezihra'),
      mark(pushSwap, 'Začíná výměna stran'), mark(pushSwap + pushBlack, 'Černá obrazovka · strany vyměněny'),
      mark(pushSwap + teleport, 'Přesun hráčů a nástup odpočtové hudby'),
      mark(pushSwap + fade, 'Obraz je zpátky, odpočet běží'),
      mark(pushSwap + fade + pushSetup, 'Odemčení vozíku ve 2. kole')], null, false);
  const nextSetupGuide = guide('Odpočet po výměně stran',
    `Hudba odpočtu se spustí už při přesunu na spawn. Do běžného odpočtu zbývá ještě ${seconds(fade - teleport)} přechodu.`,
    [mark(0, 'Přesun hráčů a nástup úseku'), mark(fade - fadeOut - teleport, 'Začíná rozjasnění'),
      mark(fade - teleport, 'Začíná odpočet'), mark(nextSetup, 'Otevření útoku po výměně stran')], nextSetup);
  const roundOverview = guide('Přehled od konce předchozího kola',
    `Časy od ukončení předchozího útoku. Zatmavení po jeho skončení trvá ${seconds(fade)}. Po něm začíná úsek mezihry.`,
    [mark(0, 'Konec útoku a začátek zatmavení'), mark(fade, 'Začíná mezihra'),
      mark(swap, 'Začíná výměna stran'), mark(swap + teleport, 'Přesun hráčů a nástup odpočtové hudby'),
      mark(swap + fade, 'Začíná odpočet po výměně stran'),
      mark(swap + fade + setup, 'Otevření útoku po výměně stran')], null, false);
  const step = (label, duration, cue = null, extras = {}) =>
    ({ label, duration: roundTime(duration), cue, ...extras });
  const captureTime = readNumber(capture, 'captureSeconds\\s*=\\s*new NetworkVariable<int>\\(#\\)');
  const audioDelay = readNumber(sound, 'nextStart\\s*=\\s*now\\s*\\+\\s*#');
  const matchMusicGain = field(adaptive, 'MatchMusicGain');
  const captureMix = {
    minGain: field(adaptive, 'CaptureMinGain'),
    minCutoff: field(adaptive, 'CaptureMinCutoff'),
    power: field(adaptive, 'CaptureCurvePower'),
    fadeIn: field(adaptive, 'CaptureFadeInSeconds'),
    fadeOut: field(adaptive, 'CaptureFadeOutSeconds'),
  };
  const firstAttack = [step('Odpočet před prvním útokem', setup, 'attack.setup'),
    step('Otevření prvního útoku', 8, 'attack.start')];
  for (const [index, pointName] of [...'ABCD'].entries()) {
    if (index === 0) {
      const leaveAt = captureTime / 2;
      const stoppedAt = roundTime(leaveAt + captureMix.fadeOut);
      firstAttack.push(
        step('Dobývání bodu A', stoppedAt, 'attack.capture', { capture: { total: captureTime, leaveAt } }),
        step('Bod A bez útočníků', 3),
        step('Návrat na bod A', captureTime - leaveAt, 'attack.capture', { capture: {
          total: captureTime, progressOffset: leaveAt, played: roundTime(Math.max(0, stoppedAt - audioDelay)),
        } }),
      );
    } else firstAttack.push(step(`Dobývání bodu ${pointName}`, captureTime, 'attack.capture'));
    if (index === 3) break;
    const film = pointFilms.get(index + 1);
    if (film) firstAttack.push(step(`Scénka po zabrání bodu ${pointName}`, film.film));
    firstAttack.push(step(`Přesun a odemčení bodu ${'BCD'[index]}`, film?.total ?? fade + lock,
      'attack.point', film ? { singlePass: true } : {}));
  }
  const finish = mode => [step('Dokončení záznamu před úvodem POTG', beforePotg),
    step('Play of the Game', potgTotal, 'potg'),
    step('Výsledky zápasu', 8, `${mode}.results`)];
  return {
    audioDelay,
    matchMusicGain,
    potgMusicGain: matchMusicGain,
    captureMix,
    scenarios: [
      { id: 'attack', label: 'Dobývání · Domašov', steps: [
        ...firstAttack, step('Zatmavení po prvním útoku', fade),
        step('Mezihra do přesunu hráčů', intermission + teleport, 'attack.intermission'),
        step('Odpočet po výměně stran', nextSetup, 'attack.setup_next', { fallback: 'attack.setup' }),
        step('Otevření útoku po výměně stran', 8, 'attack.start_next'),
        step('Dobývání bodu A', captureTime, 'attack.capture'),
        step('Přesun a odemčení bodu B', fade + lock, 'attack.point'),
        step('Prodloužení a závěrečné zatmavení', overtimeOnPoint + overtimeGrace + fade, 'attack.overtime'),
        ...finish('attack'),
      ] },
      { id: 'deathmatch', label: 'Deathmatch', steps: [
        step('Start zápasu', 8, 'deathmatch.start'), step('Průběh zápasu', 8),
        step('Těsně před koncem', 12, 'deathmatch.near_end'), ...finish('deathmatch'),
      ] },
      { id: 'push', label: 'Tlačenice', steps: [
        step('Odpočet do otevření', pushSetup, 'push.setup'), step('Odemčení vozíku', 8, 'push.start'),
        step('Dosažení checkpointu', 8, 'push.checkpoint'), step('Vozík blízko cíle', 12, 'push.near_end'),
        step('Prodloužení 1. kola', 8 + pushOvertimeGrace, 'push.overtime', { fallback: 'push.near_end' }),
        step('Konec 1. kola, mezihra a výměna stran', pushSwap + teleport, 'push.intermission',
          { fallback: 'attack.intermission' }),
        step('Odpočet po výměně stran', pushNextSetup, 'push.setup'),
        step('Odemčení vozíku ve 2. kole', 8, 'push.start'),
        step('Vozík blízko cíle', 12, 'push.near_end'),
        step('Prodloužení 2. kola', 8 + pushOvertimeGrace, 'push.overtime', { fallback: 'push.near_end' }),
        ...finish('push'),
      ] },
    ],
    cues: {
      menu: [guide('Hlavní menu',
        `Při spuštění hry začíná hudba výstřelem v úvodním intru, ${seconds(introMusic)} po logu Unity (přeskočením intra hned). `
        + 'Délku určuje přechod do lobby nebo zápasu.')],
      lobby: [guide('Lobby', 'Délku určuje host spuštěním zápasu. Hudba může pokračovat z hlavního menu.')],
      'attack.setup': [
        fixed('První kolo', `Odpočet končí otevřením bodu. Klasický útok začíná s ${seconds(attackSeconds)} na stranu a přidává čas za body. Vlastní Čas útoků celkem (${seconds(attackLimitStep)} až ${seconds(maxAttackLimit)}) se dělí napůl. Počítá jen aktivní hru a končí bez bonusů za body či prodloužení.`, setup, 'Otevření bodu · start kola'),
        roundOverview,
      ],
      'attack.setup_next': [nextSetupGuide],
      'attack.intermission': [
        guide('Mezihra do přesunu hráčů',
          `Začíná po úvodním zatmavení (${seconds(fade)}). Mezihra trvá ${seconds(intermission)} a hudba pokračuje až do přesunu hráčů.`,
          [mark(intermission, 'Začíná zatmavení při výměně stran'), mark(intermission + fadeIn, 'Úplně černá obrazovka'),
            mark(intermission + teleport, 'Přesun hráčů · odpočet po výměně stran')], intermission + teleport),
        roundOverview,
      ],
      'attack.start': start(beforeUnlock),
      'attack.start_next': start('Vlastní nástup při otevření útoku po výměně stran. Spustí se po skončení odpočtu.'),
      'attack.point': point,
      'attack.capture': [guide('Dobývání',
        `Při zabírání bodu hudba sílí a vyjasňuje se. Náběh trvá ${seconds(captureMix.fadeIn)}, doznění ${seconds(captureMix.fadeOut)}. Po návratu ke stejnému bodu hudba naváže tam, kde dozněla. V simulaci to uslyšíš u bodu A.`)],
      'attack.overtime': [{
        ...guide('Konec po odchodu útočníků',
          `Zadej, jak dlouho po vypršení času zůstanou útočníci na bodu. Po odchodu posledního běží ještě ${seconds(overtimeGrace)} rezervy a potom ${seconds(fade)} zatmavení, během kterého hudba dál hraje. Při zabrání bodu se průběh řídí přechodem na další bod nebo koncem útoku.`,
          [mark(0, 'Začátek prodloužení')]),
        planning: {
          initial: overtimeOnPoint,
          after: [
            mark(0, 'Poslední útočník opustí bod'),
            mark(overtimeGrace, 'Začátek zatmavení'),
            mark(overtimeGrace + fade, 'Konec hudby prodloužení'),
          ],
        },
      }],
      'attack.results': results,
      'deathmatch.start': start('Hraje při spuštění zápasu. Deathmatch nemá pevný odpočet před otevřením.'),
      'deathmatch.near_end': [guide('Těsně před koncem', 'Začne, když vedoucímu týmu zbývá nejvýše čtvrtina cíle zaokrouhlená nahoru, maximálně 3 body. Délku určuje průběh hry.')],
      'deathmatch.results': results,
      'push.setup': [
        fixed('První odpočet', 'Od začátku odpočtu do okamžiku, kdy se aktivuje vozík a spouští se úsek Start kola.', pushSetup, 'Odemčení vozíku · start kola'),
        guide('Odpočet po výměně stran',
          `Ve 2. kole se úsek spustí už při přesunu hráčů na nové základny, ještě ve tmě. Do běžného odpočtu (${seconds(pushSetup)}) zbývá ${seconds(fade - teleport)} přechodu.`,
          [mark(0, 'Přesun hráčů a nástup úseku'), mark(fade - fadeOut - teleport, 'Začíná rozjasnění'),
            mark(fade - teleport, 'Obraz je zpátky, odpočet běží'), mark(pushNextSetup, 'Odemčení vozíku · start 2. kola')], pushNextSetup),
        pushOverview,
      ],
      'push.start': start(`${beforeUnlock} Hraje při probuzení Honzy v 1. i ve 2. kole.`),
      'push.checkpoint': [guide('Checkpoint', `Úsek zazní při dosažení checkpointu. ${seconds(field(push, 'PushCheckpointBonus'))} je bonus do časovače kola. Checkpoint hru nezastavuje ani neposouvá spawn.`)],
      'push.near_end': [guide('Vozík blízko cíle', `Začne od ${nearEnd} % cesty kteréhokoli Yarisu do cíle kola, v obou kolech. Délku určuje průběh zápasu. Ve 2. kole může zápas skončit kdykoli dřív: jakmile tým vede o víc, než kolik soupeř ještě může dotlačit do cíle.`)],
      'push.overtime': [guide('Prodloužení', `Celková délka závisí na hře. Po odchodu prohrávajícího týmu zbývá rezerva ${seconds(pushOvertimeGrace)}. Po 1. kole pak hned začíná úsek Konec 1. kola a výměna stran, po 2. kole konec zápasu. 2. kolo (a zápas) končí i předčasně, když už soupeř nemůže dohnat.`)],
      'push.intermission': [
        guide('Konec 1. kola a výměna stran',
          `Začíná koncem 1. kola (vypršel čas, nebo Yaris dojel do cíle). Zatmavení s výsledkem ${seconds(fade)}, mezihra ${seconds(pushIntermission)} (hráči stojí), pak zatmavení výměny stran. Úsek hraje až do přesunu hráčů, potom převezme Odpočet do otevření. Když úsek chybí, hraje Mezihra z dobývání.`,
          [mark(fadeIn, 'Úplně černá obrazovka · výsledek 1. kola'), mark(fade - fadeOut, 'Začíná rozjasnění'),
            mark(fade, 'Obraz je zpátky · mezihra'), mark(pushSwap, 'Začíná zatmavení při výměně stran'),
            mark(pushSwap + pushBlack, 'Černá obrazovka · strany vyměněny'),
            mark(pushSwap + teleport, 'Přesun hráčů · odpočet 2. kola')],
          pushSwap + teleport),
        pushOverview,
      ],
      'push.results': results,
      potg: [potgWindow],
    },
  };
}
