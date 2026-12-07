document.addEventListener('DOMContentLoaded', function () {
    updateChart('ALL');
});

function updateChart(range) {
    const line = document.getElementById('equityLine');
    const area = document.getElementById('equityArea');
    if (!line || !area) return;

    const snapshots = (window.equityHistory || [])
        .map(snapshot => ({
            timestamp: new Date(snapshot.timestamp ?? snapshot.Timestamp),
            equity: Number(snapshot.totalEquity ?? snapshot.TotalEquity)
        }))
        .filter(snapshot =>
            Number.isFinite(snapshot.timestamp.getTime()) &&
            Number.isFinite(snapshot.equity));

    const cutoff = range === '1W'
        ? Date.now() - 7 * 24 * 60 * 60 * 1000
        : range === '1M'
            ? Date.now() - 30 * 24 * 60 * 60 * 1000
            : Number.NEGATIVE_INFINITY;
    const history = snapshots.filter(
        snapshot => snapshot.timestamp.getTime() >= cutoff);

    if (history.length === 0) {
        line.setAttribute('points', '');
        area.setAttribute('points', '');
        return;
    }

    const width = 1000;
    const height = 300;
    const padding = 12;
    let minEquity = Math.min(...history.map(snapshot => snapshot.equity));
    let maxEquity = Math.max(...history.map(snapshot => snapshot.equity));
    const hasEquityChange = minEquity !== maxEquity;
    if (minEquity === maxEquity) {
        minEquity -= 1;
        maxEquity += 1;
    }

    const plotWidth = width - padding * 2;
    const plotHeight = height - padding * 2;
    const points = history.map((snapshot, index) => {
        const x = history.length === 1
            ? (index === 0 ? padding : width - padding)
            : padding + index / (history.length - 1) * plotWidth;
        const y = height - padding -
            (snapshot.equity - minEquity) /
            (maxEquity - minEquity) * plotHeight;
        return { x, y };
    });

    if (points.length === 1) {
        points.push({ x: width - padding, y: points[0].y });
    }

    const pointList = points
        .map(point => `${point.x},${point.y}`)
        .join(' ');
    line.setAttribute('points', pointList);
    area.setAttribute(
        'points',
        hasEquityChange
            ? `${padding},${height - padding} ${pointList} ` +
              `${width - padding},${height - padding}`
            : '');

    const colorName =
        history[history.length - 1].equity >= history[0].equity
            ? '--up'
            : '--dn';
    const color = getComputedStyle(document.documentElement)
        .getPropertyValue(colorName)
        .trim();
    line.style.stroke = color;
    area.style.fill = color;
}
