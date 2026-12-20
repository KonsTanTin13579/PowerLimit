const clock = new Intl.DateTimeFormat('ru-RU', { timeStyle: 'medium' });
const numbers = new Intl.NumberFormat('ru-RU', { maximumFractionDigits: 2 });

export function drawChart(canvas, readings, from, to, limit) {
  const { width, height } = canvas.getBoundingClientRect();
  if (!width || !height) return [];
  const ratio = window.devicePixelRatio || 1;
  canvas.width = Math.round(width * ratio);
  canvas.height = Math.round(height * ratio);
  const ctx = canvas.getContext('2d');
  ctx.scale(ratio, ratio);

  const maximum = Math.max(1, limit ?? 0, ...readings.map(point => point.value ?? 0));
  const top = 18;
  const bottom = height - 31;
  const left = Math.max(44, ctx.measureText(numbers.format(maximum)).width + 20);
  const right = width - 18;
  const x = time => left + (time - from) / (to - from) * (right - left);
  const y = value => bottom - (value / maximum) / 1.12 * (bottom - top);

  ctx.font = '12px "Segoe UI", sans-serif';
  ctx.textBaseline = 'middle';
  ctx.textAlign = 'right';
  ctx.fillStyle = '#a4b5c7';
  ctx.strokeStyle = '#304457';
  for (let index = 0; index <= 4; index += 1) {
    const value = maximum / 4 * index;
    const lineY = y(value);
    ctx.beginPath();
    ctx.moveTo(left, lineY);
    ctx.lineTo(right, lineY);
    ctx.stroke();
    ctx.fillText(numbers.format(value), left - 8, lineY);
  }
  ctx.textAlign = 'center';
  for (let index = 0; index <= 4; index += 1) {
    const time = from + (to - from) * index / 4;
    const labelX = Math.min(right - 15, Math.max(left, x(time)));
    ctx.fillText(clock.format(time), labelX, bottom + 18);
  }

  if (Number.isFinite(limit)) {
    ctx.strokeStyle = '#ffd37b';
    ctx.setLineDash([6, 5]);
    ctx.beginPath();
    ctx.moveTo(left, y(limit));
    ctx.lineTo(right, y(limit));
    ctx.stroke();
    ctx.setLineDash([]);
  }

  const points = [];
  let previous = null;
  ctx.lineWidth = 2;
  ctx.strokeStyle = '#6de4d0';
  ctx.fillStyle = '#6de4d0';
  ctx.beginPath();
  for (const point of readings) {
    if (!Number.isFinite(point.value)) {
      previous = null;
      continue;
    }
    const position = { ...point, x: x(point.time), y: y(point.value) };
    if (previous && point.time - previous.time <= 10_000) ctx.lineTo(position.x, position.y);
    else ctx.moveTo(position.x, position.y);
    points.push(position);
    previous = point;
  }
  ctx.stroke();
  for (const [index, point] of points.entries()) {
    const before = points[index - 1];
    const after = points[index + 1];
    if ((!before || point.time - before.time > 10_000) && (!after || after.time - point.time > 10_000)) {
      ctx.beginPath();
      ctx.arc(point.x, point.y, 3, 0, Math.PI * 2);
      ctx.fill();
    }
  }
  return points;
}
