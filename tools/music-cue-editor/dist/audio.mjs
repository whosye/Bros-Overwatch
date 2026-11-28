import { clamp, roundTime } from './profile.mjs';

const gainAt = (cue, time) => {
  const length = cue.end - cue.start;
  return Math.min(cue.fadeIn > 0 ? clamp(time / cue.fadeIn, 0, 1) : 1,
    cue.fadeOut > 0 ? clamp((length - time) / cue.fadeOut, 0, 1) : 1);
};

function effectStrength(effect, time) {
  if (time < effect.from || time >= effect.to) return 0;
  return Math.min(
    effect.fadeIn > 0 ? clamp((time - effect.from) / effect.fadeIn, 0, 1) : 1,
    effect.fadeOut > 0 ? clamp((effect.to - time) / effect.fadeOut, 0, 1) : 1);
}

export function captureMixAt(progress, settings, bypass) {
  const intensity = clamp(progress, 0, 1) ** settings.power;
  return {
    gain: settings.minGain + (1 - settings.minGain) * intensity,
    cutoff: settings.minCutoff * (bypass / settings.minCutoff) ** intensity,
  };
}

function scheduleEffect(param, effect, offset, at, bypass, target, exponential = false) {
  const fadeIn = effect.fadeIn ?? 0, fadeOut = effect.fadeOut ?? 0;
  const attackEnd = effect.from + fadeIn;
  const releaseStart = Math.max(attackEnd, effect.to - fadeOut);
  const strength = offset < effect.from ? 0 : Math.min(
    fadeIn > 0 ? clamp((offset - effect.from) / fadeIn, 0, 1) : 1,
    fadeOut > 0 ? clamp((effect.to - offset) / fadeOut, 0, 1) : 1);
  const mix = exponential ? bypass * Math.pow(target / bypass, strength) : bypass + (target - bypass) * strength;
  const timeFor = point => at + point - offset;
  param.setValueAtTime(mix, at);
  if (offset < effect.from) param.setValueAtTime(fadeIn > 0 ? bypass : target, timeFor(effect.from));
  const ramp = (value, point) => {
    if (exponential) param.exponentialRampToValueAtTime(value, timeFor(point));
    else param.linearRampToValueAtTime(value, timeFor(point));
  };
  if (fadeIn > 0 && offset < attackEnd) ramp(target, attackEnd);
  if (fadeOut > 0) {
    if (offset < releaseStart && releaseStart - attackEnd > .000001)
      param.setValueAtTime(target, timeFor(releaseStart));
    ramp(bypass, effect.to);
  } else param.setValueAtTime(bypass, timeFor(effect.to));
}

export class PreviewPlayer {
  context = null;
  buffer = null;
  playhead = 0;
  active = null;
  voices = new Set();
  timer = 0;
  serial = 0;

  async decode(bytes) {
    this.context ??= new AudioContext();
    return this.context.decodeAudioData(bytes);
  }

  load(buffer) {
    this.stop(0);
    this.buffer = buffer;
  }

  get time() {
    if (!this.active) return this.playhead;
    const { cue, startTime, position, loop } = this.active;
    const elapsed = Math.max(0, this.context.currentTime - startTime);
    const head = position + elapsed;
    if (loop && head >= cue.end) return cue.start + (head - cue.end) % (cue.end - cue.start);
    return Math.min(cue.end, head);
  }

  async play(position = this.playhead, range = null) {
    if (!this.buffer) return;
    this.stop(position);
    const request = this.serial;
    await this.context.resume();
    if (request !== this.serial) return;
    const cue = range ?? { start: 0, end: this.buffer.duration, fadeIn: 0, fadeOut: 0, loop: false, effects: [] };
    const at = this.context.currentTime + .025;
    position = position < cue.start || position >= cue.end ? cue.start : position;
    this.active = { cue, range, loop: cue.loop, startTime: at, position, nextAt: at };
    this.schedule(position);
    this.timer = setInterval(() => {
      if (!this.active) return;
      if (cue.loop && this.active.nextAt < this.context.currentTime + .12) this.schedule(cue.start);
      if (!cue.loop && this.context.currentTime >= this.active.nextAt) this.stop(cue.end);
    }, 20);
  }

  schedule(position) {
    const { cue, nextAt } = this.active;
    this.scheduleVoice(this.buffer, cue, position, nextAt);
    this.active.nextAt = nextAt + cue.end - position;
  }

  scheduleVoice(buffer, cue, position, nextAt, duration = cue.end - position, volume = 1, capture = null) {
    const ctx = this.context;
    const offset = position - cue.start;
    const length = cue.end - cue.start;
    const source = ctx.createBufferSource();
    source.buffer = buffer;
    const filter = ctx.createBiquadFilter();
    filter.type = 'lowpass';
    filter.Q.value = 0;
    filter.frequency.value = ctx.sampleRate / 2;
    const dry = ctx.createGain();
    if (capture) {
      // Progress follows the phase clock, even when the soundtrack loops or playback starts mid-phase.
      const bypass = Math.min(22000, ctx.sampleRate / 2);
      const authoredFilter = cue.effects.find(effect => effect.kind === 'lowpass');
      const sampleCount = Math.ceil(duration * 60) + 1;
      const gains = new Float32Array(sampleCount);
      const cutoffs = new Float32Array(sampleCount);
      for (let i = 0; i < sampleCount; i++) {
        const t = i * duration / (sampleCount - 1);
        const phaseTime = capture.elapsed + t;
        const progressTime = capture.progressOffset + Math.min(phaseTime, capture.leaveAt);
        const mix = captureMixAt(progressTime / capture.total, capture.settings, bypass);
        const entry = clamp((capture.entryElapsed + t) / capture.settings.fadeIn, 0, 1);
        const exit = 1 - clamp((phaseTime - capture.leaveAt) / capture.settings.fadeOut, 0, 1);
        const authoredCutoff = authoredFilter
          ? bypass * (Math.min(authoredFilter.amount, bypass) / bypass) ** effectStrength(authoredFilter, offset + t)
          : bypass;
        gains[i] = volume * gainAt(cue, offset + t) * mix.gain * Math.min(entry, exit);
        cutoffs[i] = Math.min(authoredCutoff, mix.cutoff);
      }
      dry.gain.setValueCurveAtTime(gains, nextAt, duration);
      filter.frequency.setValueCurveAtTime(cutoffs, nextAt, duration);
    } else {
      dry.gain.setValueAtTime(volume * gainAt(cue, offset), nextAt);
      if (cue.fadeIn > offset) dry.gain.linearRampToValueAtTime(volume, nextAt + cue.fadeIn - offset);
      if (cue.fadeOut > 0) {
        if (length - cue.fadeOut > offset) dry.gain.setValueAtTime(volume, nextAt + length - cue.fadeOut - offset);
        dry.gain.linearRampToValueAtTime(0, nextAt + length - offset);
      }
    }

    source.connect(filter).connect(dry).connect(ctx.destination);
    const nodes = [source, filter, dry];
    for (const effect of cue.effects) {
      if (effect.to <= offset) continue;
      if (effect.kind === 'lowpass') {
        const bypass = ctx.sampleRate / 2;
        if (!capture) scheduleEffect(filter.frequency, effect, offset, nextAt, bypass, Math.min(effect.amount, bypass), true);
      } else {
        const delay = ctx.createDelay(1);
        const feedback = ctx.createGain();
        const wet = ctx.createGain();
        delay.delayTime.value = effect.delay;
        feedback.gain.value = effect.feedback;
        wet.gain.value = 0;
        scheduleEffect(wet.gain, effect, offset, nextAt, 0, effect.amount);
        dry.connect(delay).connect(wet).connect(ctx.destination);
        delay.connect(feedback).connect(delay);
        nodes.push(delay, feedback, wet);
      }
    }
    this.voices.add(nodes);
    source.onended = () => this.dispose(nodes);
    source.start(nextAt, position, duration);
  }

  dispose(nodes) {
    for (const node of nodes) node.disconnect();
    this.voices.delete(nodes);
  }

  stop(position = this.time) {
    ++this.serial;
    clearInterval(this.timer);
    this.active = null;
    for (const nodes of [...this.voices]) {
      nodes[0].onended = null;
      nodes[0].stop();
      this.dispose(nodes);
    }
    this.playhead = clamp(position, 0, this.buffer?.duration ?? 0);
  }
}

export function matchTimeline(scenario) {
  let at = 0;
  return scenario.steps.map(step => {
    const start = at;
    at = roundTime(start + step.duration);
    return { ...step, start, end: at };
  });
}

export class MatchPreview extends PreviewPlayer {
  started = null;
  end = 0;

  get time() {
    return this.started === null ? this.playhead
      : Math.min(this.end, Math.max(this.playhead, this.context.currentTime - this.started));
  }

  stop(position = 0) {
    super.stop();
    this.playhead = position;
    this.started = null;
  }

  start(steps, position, delay, captureMix = null) {
    this.stop(position);
    this.end = steps.at(-1).end;
    this.started = this.context.currentTime + .08 - position;
    let next = position;
    let index = 0;
    const tick = () => {
      const now = this.context.currentTime;
      if (now >= this.started + this.end) { this.stop(this.end); return; }
      while (index < steps.length && this.started + next < now + .12) {
        const { start, end, playback, cue: cueId, capture: captureStep } = steps[index];
        if (!playback || next >= end) {
          next = Math.max(next, end);
          index++;
          continue;
        }
        const { cue, buffer, volume } = playback;
        const onset = start + delay;
        const length = cue.end - cue.start;
        next = Math.max(next, onset, now + .005 - this.started);
        const entryElapsed = next - onset;
        const elapsed = entryElapsed + (captureStep?.played ?? 0);
        if (next >= end || (!cue.loop && elapsed >= length)) {
          next = end;
          index++;
          continue;
        }
        // Keep the cue's phase when entering in the middle of a game phase.
        const offset = cue.loop ? elapsed % length : elapsed;
        const duration = Math.min(end - next, length - offset);
        const capture = captureMix?.fadeIn > 0 && captureMix.fadeOut > 0 && cueId === 'attack.capture' ? {
          settings: captureMix, elapsed: next - start, entryElapsed,
          total: captureStep?.total ?? end - start,
          progressOffset: captureStep?.progressOffset ?? 0,
          leaveAt: captureStep?.leaveAt ?? Math.max(0, end - start - captureMix.fadeOut),
        } : null;
        if (duration > .00001) this.scheduleVoice(buffer, cue, cue.start + offset, this.started + next, duration, volume, capture);
        next += Math.max(duration, .00001);
      }
    };
    this.timer = setInterval(tick, 20);
    tick();
  }
}

