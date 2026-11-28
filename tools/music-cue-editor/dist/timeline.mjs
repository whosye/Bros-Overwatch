import { clamp, roundTime } from './profile.mjs';

const effectColors = { lowpass: '#b8abff', echo: '#ffbb83' };

export function timecode(seconds) {
  const ms = Math.max(0, Math.round(seconds * 1000));
  return `${Math.floor(ms / 60000)}:${String(Math.floor(ms / 1000) % 60).padStart(2, '0')}.${String(ms % 1000).padStart(3, '0')}`;
}

export class Timeline {
  duration = 0;
  start = 0;
  span = 0;
  samples = null;
  peaks = null;

  constructor(canvas, update) {
    this.canvas = canvas;
    this.update = update;
    this.context = canvas.getContext('2d');
    let pointer = null;
    canvas.addEventListener('pointerdown', event => {
      if (!this.duration || event.button !== 0) return;
      const time = this.point(event);
      const threshold = this.span * 13 / canvas.clientWidth;
      const y = event.clientY - canvas.getBoundingClientRect().top;
      const handle = this.handles
        .map(handle => ({ ...handle, distance: Math.abs(handle.time - time) }))
        .filter(handle => handle.distance < threshold && y >= handle.top && y < handle.bottom)
        .sort((a, b) => b.top - a.top || a.distance - b.distance)[0];
      pointer = handle?.key ?? 'playhead';
      canvas.setPointerCapture(event.pointerId);
      this.update(pointer, time, !handle);
    });
    canvas.addEventListener('pointermove', event => {
      if (pointer) this.update(pointer, this.point(event), false);
    });
    const release = event => {
      if (pointer === 'playhead') this.update(pointer, this.point(event), true);
      pointer = null;
    };
    canvas.addEventListener('pointerup', release);
    canvas.addEventListener('lostpointercapture', () => { pointer = null; });
  }

  point(event) {
    return roundTime(clamp(this.start + (event.clientX - this.canvas.getBoundingClientRect().left)
      / this.canvas.clientWidth * this.span, 0, this.duration));
  }

  load(buffer) {
    this.duration = buffer?.duration ?? 0;
    this.start = 0;
    this.span = this.duration;
    this.samples = buffer ? Array.from({ length: Math.min(buffer.numberOfChannels, 2) }, (_, c) => buffer.getChannelData(c)) : null;
    if (!this.samples) { this.peaks = null; return; }
    const step = Math.max(1, Math.ceil(buffer.length / 16000));
    const peaks = new Float32Array(Math.ceil(buffer.length / step) * 2);
    for (let bin = 0; bin < peaks.length / 2; bin++) {
      let low = 0, high = 0;
      for (const channel of this.samples) {
        const end = Math.min(channel.length, (bin + 1) * step);
        for (let i = bin * step; i < end; i++) {
          low = Math.min(low, channel[i]);
          high = Math.max(high, channel[i]);
        }
      }
      peaks[bin * 2] = low;
      peaks[bin * 2 + 1] = high;
    }
    this.peaks = peaks;
  }

  zoom(factor, at) {
    if (!this.duration) return;
    const relative = clamp((at - this.start) / this.span, 0, 1);
    this.span = clamp(this.span * factor, Math.min(1, this.duration), this.duration);
    this.start = clamp(at - relative * this.span, 0, this.duration - this.span);
  }

  draw(cue, playhead, timingMarks = []) {
    const c = this.canvas;
    const ctx = this.context;
    const width = c.clientWidth, height = c.clientHeight;
    const ratio = Math.min(2, window.devicePixelRatio || 1);
    if (c.width !== Math.round(width * ratio) || c.height !== Math.round(height * ratio)) {
      c.width = Math.round(width * ratio); c.height = Math.round(height * ratio);
    }
    ctx.setTransform(ratio, 0, 0, ratio, 0, 0);
    ctx.clearRect(0, 0, width, height);
    this.handles = [];
    if (!this.duration || !width) return;
    const x = t => (t - this.start) / this.span * width;
    const effects = cue?.effects ?? [];
    const laneHeight = 19;
    const waveBottom = height - effects.length * laneHeight;
    const rowTop = 28;
    const mid = (waveBottom + rowTop) / 2;
    const intervals = [0.1, .2, .5, 1, 2, 5, 10, 15, 30, 60, 120, 300, 600, 1200, 3600];
    const tick = intervals.find(interval => interval * width / this.span >= 85) ?? 3600;
    ctx.font = '12px Consolas, monospace';
    for (let t = Math.ceil(this.start / tick) * tick; t < this.start + this.span; t += tick) {
      ctx.fillStyle = '#7e91a9';
      const label = timecode(t);
      ctx.fillText(tick >= 1 ? label.split('.')[0] : label, x(t) + 5, 17);
      ctx.fillStyle = '#233448';
      ctx.fillRect(Math.floor(x(t)), rowTop, 1, height - rowTop);
    }
    if (cue) {
      ctx.fillStyle = 'rgba(58, 206, 166, .12)';
      ctx.fillRect(x(cue.start), rowTop, x(cue.end) - x(cue.start), height - rowTop);
    }
    ctx.fillStyle = '#33485d';
    ctx.fillRect(0, mid, width, 1);
    const n = this.peaks.length / 2;
    const zoomPeaks = this.span / this.duration * n >= width;
    for (let px = 0; px < width; px += 2) {
      const time = this.start + px * this.span / width;
      let low = 0, high = 0;
      const temporalSpan = 2 * this.span / width;
      if (zoomPeaks) {
        const first = Math.floor(time / this.duration * n), last = Math.min(n, Math.ceil((time + temporalSpan) / this.duration * n));
        for (let j = first; j < last; j++) {
          low = Math.min(this.peaks[j * 2], low); high = Math.max(this.peaks[j * 2 + 1], high);
        }
      } else {
        const total = this.samples[0].length;
        const first = Math.floor(time / this.duration * total), last = Math.min(total, Math.ceil((time + temporalSpan) / this.duration * total));
        for (const channel of this.samples) {
          for (let j = first; j < last; j++) { low = Math.min(channel[j], low); high = Math.max(channel[j], high); }
        }
      }
      ctx.fillStyle = cue && time >= cue.start && time <= cue.end ? '#51ebbf' : '#557890';
      const amplitude = (waveBottom - rowTop) * .46;
      ctx.fillRect(px, mid - high * amplitude, 1.3, Math.max(1, (high - low) * amplitude));
    }
    if (cue) {
      ctx.strokeStyle = '#f1c480';
      ctx.setLineDash([4, 4]);
      ctx.beginPath();
      for (const mark of timingMarks) {
        const time = cue.start + mark.at, px = x(time);
        if (mark.at <= 0 || time > this.duration || px < 0 || px > width) continue;
        ctx.moveTo(px, rowTop);
        ctx.lineTo(px, waveBottom);
      }
      ctx.stroke();
      ctx.setLineDash([]);
      this.handle(x, 'start', cue.start, '#6ff0c0', rowTop, waveBottom, 'START');
      this.handle(x, 'end', cue.end, '#6ff0c0', rowTop, waveBottom, 'KONEC');
      effects.forEach((effect, index) => {
        const from = cue.start + effect.from, to = cue.start + effect.to;
        const top = waveBottom + index * laneHeight;
        const color = effectColors[effect.kind];
        ctx.fillStyle = '#33485d';
        ctx.fillRect(0, top, width, 1);
        ctx.fillStyle = color + '55';
        ctx.fillRect(x(from), top + 1, x(to) - x(from), laneHeight - 1);
        this.handle(x, `effect:${effect.kind}:from`, from, color, top, top + laneHeight, '');
        this.handle(x, `effect:${effect.kind}:to`, to, color, top, top + laneHeight, '');
      });
    }
    if (playhead >= this.start && playhead <= this.start + this.span) {
      ctx.fillStyle = '#fff2d4';
      ctx.fillRect(x(playhead), 0, 1, height);
      ctx.fillRect(x(playhead) - 3, 0, 7, 6);
    }
  }

  handle(x, key, time, color, top, bottom, label) {
    const px = x(time);
    if (px < 0 || px > this.canvas.clientWidth) return;
    const ctx = this.context;
    ctx.fillStyle = color;
    ctx.fillRect(px, top, 2, bottom - top);
    ctx.fillRect(px - 4, top, 9, 8);
    if (label) {
      ctx.fillStyle = '#122422';
      const left = key === 'end' ? px - 52 : px;
      ctx.fillRect(left, top, 52, 19);
      ctx.fillStyle = color;
      ctx.fillText(label, left + 6, top + 14);
    }
    this.handles.push({ key, time, top, bottom });
  }
}
