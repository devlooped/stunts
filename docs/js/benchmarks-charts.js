import * as Plot from "https://cdn.jsdelivr.net/npm/@observablehq/plot@0.6/+esm";

// 3-sample medians from artifacts/benchmarks/20261221-191421-757378fb/summary.csv
// (Stunts vs Castle.Core 5.2.1)
const LIBS = ["Stunts (Compiled)", "Castle.DynamicProxy"];
const LIB_KEY_TO_NAME = {
    stunts: "Stunts (Compiled)",
    castle: "Castle.DynamicProxy"
};

const SCALES = ["100-types", "1000-types", "corpus-6k"];
const SCALE_LABELS = {
    "100-types": "100 types",
    "1000-types": "1,000 types",
    "corpus-6k": "corpus-6k (6,363)"
};

const SCALE_METRICS = {
    processWall: {
        label: "Process wall",
        axisLabel: "Wall time (ms)",
        unit: "ms",
        note: "Lower is better · full dotnet process wall time",
        rows: [
            { scale: "100-types", stunts: 198.808, castle: 308.988 },
            { scale: "1000-types", stunts: 922.279, castle: 5240.295 },
            { scale: "corpus-6k", stunts: 877.888, castle: 5128.490 }
        ]
    },
    firstUseMs: {
        label: "FirstUse (ms)",
        axisLabel: "FirstUse total (ms)",
        unit: "ms",
        note: "Lower is better · cold first pass (includes Castle Reflection.Emit & JIT)",
        rows: [
            { scale: "100-types", stunts: 100.102, castle: 203.375 },
            { scale: "1000-types", stunts: 736.254, castle: 4990.085 },
            { scale: "corpus-6k", stunts: 367.202, castle: 4599.399 }
        ]
    },
    firstUseMb: {
        label: "FirstUse (MB)",
        axisLabel: "Allocated (MB)",
        unit: "mb",
        note: "Lower is better · exact managed allocations during cold first pass",
        rows: [
            { scale: "100-types", stunts: 1791968 / 1048576, castle: 10070088 / 1048576 },
            { scale: "1000-types", stunts: 17899136 / 1048576, castle: 100773096 / 1048576 },
            { scale: "corpus-6k", stunts: 3139792 / 1048576, castle: 116700776 / 1048576 }
        ]
    },
    startupMs: {
        label: "Startup (ms)",
        axisLabel: "Startup time (ms)",
        unit: "ms",
        note: "Lower is better · process start to Main entry (includes [ModuleInitializer])",
        rows: [
            { scale: "100-types", stunts: 50.444, castle: 47.441 },
            { scale: "1000-types", stunts: 56.456, castle: 46.495 },
            { scale: "corpus-6k", stunts: 74.669, castle: 52.988 }
        ]
    },
    steadyMs: {
        label: "Steady (ms)",
        axisLabel: "Steady total (ms)",
        unit: "ms",
        note: "Lower is better · warmed batch after GC",
        rows: [
            { scale: "100-types", stunts: 1.388, castle: 7.324 },
            { scale: "1000-types", stunts: 16.800, castle: 74.594 },
            { scale: "corpus-6k", stunts: 6.419, castle: 13.270 }
        ]
    },
    steadyMb: {
        label: "Steady (MB)",
        axisLabel: "Allocated (MB)",
        unit: "mb",
        note: "Lower is better · exact managed allocations during warmed batch",
        rows: [
            { scale: "100-types", stunts: 1264192 / 1048576, castle: 3660352 / 1048576 },
            { scale: "1000-types", stunts: 12652200 / 1048576, castle: 36746320 / 1048576 },
            { scale: "corpus-6k", stunts: 1574824 / 1048576, castle: 5887440 / 1048576 }
        ]
    }
};

const CORPUS_PANELS = [
    {
        title: "FirstUse:Create — Time",
        subtitle: "Creating 1,356 real-world interfaces on cold start",
        unit: "ms",
        values: { stunts: 272.786, castle: 4251.564 }
    },
    {
        title: "FirstUse:Create — Allocations",
        subtitle: "Managed memory for cold creation of 1,356 interfaces",
        unit: "mb",
        values: { stunts: 1835904 / 1048576, castle: 109530552 / 1048576 }
    },
    {
        title: "Steady:Create — Time",
        subtitle: "Warmed creation of 1,356 real-world interfaces",
        unit: "ms",
        values: { stunts: 5.428, castle: 6.548 }
    },
    {
        title: "Steady:Create — Allocations",
        subtitle: "Managed memory for warmed creation of 1,356 interfaces",
        unit: "mb",
        values: { stunts: 631656 / 1048576, castle: 3176272 / 1048576 }
    },
    {
        title: "FirstUse:Invoke — Time",
        subtitle: "First intercepted ToString() across 1,356 interfaces",
        unit: "ms",
        values: { stunts: 20.493, castle: 55.353 }
    },
    {
        title: "Steady:Invoke — Time",
        subtitle: "Warmed intercepted ToString() across 1,356 interfaces",
        unit: "ms",
        values: { stunts: 0.126, castle: 0.361 }
    }
];

const BUILD_DATA = {
    cold: [
        { scale: "100-types", stunts: { total: 2.619, csc: 1.683, gen: 0.273 }, castle: { total: 2.109, csc: 1.168, gen: 0 } },
        { scale: "1000-types", stunts: { total: 6.934, csc: 5.997, gen: 0.389 }, castle: { total: 3.281, csc: 2.349, gen: 0 } },
        { scale: "corpus-6k", stunts: { total: 54.243, csc: 53.095, gen: 1.228 }, castle: { total: 8.239, csc: 7.157, gen: 0 } }
    ],
    warm: [
        { scale: "100-types", stunts: { total: 2.558, csc: 1.670, gen: 0.249 }, castle: { total: 2.098, csc: 1.177, gen: 0 } },
        { scale: "1000-types", stunts: { total: 6.744, csc: 5.792, gen: 0.363 }, castle: { total: 3.307, csc: 2.386, gen: 0 } },
        { scale: "corpus-6k", stunts: { total: 55.856, csc: 54.673, gen: 0.762 }, castle: { total: 8.136, csc: 7.035, gen: 0 } }
    ],
    dllMb: [
        { scale: "100-types", stunts: 290816 / 1048576, castle: 124416 / 1048576 },
        { scale: "1000-types", stunts: 2906112 / 1048576, castle: 1171456 / 1048576 },
        { scale: "corpus-6k", stunts: 26295808 / 1048576, castle: 1546752 / 1048576 }
    ]
};

const SCENARIO_ORDER = ["Stub", "Forwarding", "Pipeline", "Async", "ClassProxy", "RefOut", "Mixin"];

const SCENARIO_CREATE = {
    firstUseMs: {
        label: "FirstUse (ms)",
        axisLabel: "Cold creation time (ms)",
        unit: "ms",
        note: "Lower is better · cold creation of 568–572 proxies per scenario (142–143 distinct types)",
        rows: [
            { scenario: "Stub", stunts: 36.107, castle: 117.677 },
            { scenario: "Forwarding", stunts: 26.894, castle: 291.114 },
            { scenario: "Pipeline", stunts: 30.441, castle: 474.874 },
            { scenario: "Async", stunts: 42.861, castle: 677.763 },
            { scenario: "ClassProxy", stunts: 27.939, castle: 837.840 },
            { scenario: "RefOut", stunts: 29.558, castle: 1072.041 },
            { scenario: "Mixin", stunts: 36.992, castle: 844.373 }
        ]
    },
    firstUseMb: {
        label: "FirstUse (MB)",
        axisLabel: "Cold creation allocations (MB)",
        unit: "mb",
        note: "Lower is better · managed memory for cold proxy creation per scenario",
        rows: [
            { scenario: "Stub", stunts: 283280 / 1048576, castle: 5755224 / 1048576 },
            { scenario: "Forwarding", stunts: 340272 / 1048576, castle: 10050112 / 1048576 },
            { scenario: "Pipeline", stunts: 438792 / 1048576, castle: 10072800 / 1048576 },
            { scenario: "Async", stunts: 513920 / 1048576, castle: 10978944 / 1048576 },
            { scenario: "ClassProxy", stunts: 294032 / 1048576, castle: 11350344 / 1048576 },
            { scenario: "RefOut", stunts: 330648 / 1048576, castle: 13833448 / 1048576 },
            { scenario: "Mixin", stunts: 500160 / 1048576, castle: 8359832 / 1048576 }
        ]
    },
    steadyMs: {
        label: "Steady (ms)",
        axisLabel: "Steady creation time (ms)",
        unit: "ms",
        note: "Lower is better · warmed creation of 568–572 proxies per scenario",
        rows: [
            { scenario: "Stub", stunts: 0.451, castle: 8.253 },
            { scenario: "Forwarding", stunts: 0.454, castle: 7.888 },
            { scenario: "Pipeline", stunts: 0.525, castle: 7.920 },
            { scenario: "Async", stunts: 0.576, castle: 8.363 },
            { scenario: "ClassProxy", stunts: 0.484, castle: 6.008 },
            { scenario: "RefOut", stunts: 0.428, castle: 8.111 },
            { scenario: "Mixin", stunts: 0.664, castle: 10.140 }
        ]
    },
    steadyKb: {
        label: "Steady (KB)",
        axisLabel: "Steady creation allocations (KB)",
        unit: "kb",
        note: "Lower is better · managed memory for warmed proxy creation per scenario",
        rows: [
            { scenario: "Stub", stunts: 141856 / 1024, castle: 847008 / 1024 },
            { scenario: "Forwarding", stunts: 276840 / 1024, castle: 800672 / 1024 },
            { scenario: "Pipeline", stunts: 324896 / 1024, castle: 819560 / 1024 },
            { scenario: "Async", stunts: 242528 / 1024, castle: 798288 / 1024 },
            { scenario: "ClassProxy", stunts: 155584 / 1024, castle: 846552 / 1024 },
            { scenario: "RefOut", stunts: 242528 / 1024, castle: 800000 / 1024 },
            { scenario: "Mixin", stunts: 386240 / 1024, castle: 1451200 / 1024 }
        ]
    }
};

const SCENARIO_INVOKE = {
    steadyMs: {
        label: "Steady (ms)",
        axisLabel: "Steady invocation time (ms)",
        unit: "ms",
        note: "Lower is better · 22,720–22,880 warmed intercepted calls per scenario",
        rows: [
            { scenario: "Stub", stunts: 0.712, castle: 1.041 },
            { scenario: "Forwarding", stunts: 0.437, castle: 3.866 },
            { scenario: "Pipeline", stunts: 1.504, castle: 1.962 },
            { scenario: "Async", stunts: 3.621, castle: 3.278 },
            { scenario: "ClassProxy", stunts: 4.121, castle: 1.551 },
            { scenario: "RefOut", stunts: 1.860, castle: 3.748 },
            { scenario: "Mixin", stunts: 0.557, castle: 1.999 }
        ]
    },
    steadyMb: {
        label: "Steady (MB)",
        axisLabel: "Steady invocation allocations (MB)",
        unit: "mb",
        note: "Lower is better · managed memory across 22,720–22,880 warmed calls per scenario (0 B for Forwarding & Mixin)",
        rows: [
            { scenario: "Stub", stunts: 1098240 / 1048576, castle: 3477760 / 1048576 },
            { scenario: "Forwarding", stunts: 0, castle: 3667664 / 1048576 },
            { scenario: "Pipeline", stunts: 2480192 / 1048576, castle: 4209920 / 1048576 },
            { scenario: "Async", stunts: 1958528 / 1048576, castle: 3850704 / 1048576 },
            { scenario: "ClassProxy", stunts: 2379520 / 1048576, castle: 4209920 / 1048576 },
            { scenario: "RefOut", stunts: 2965248 / 1048576, castle: 7328464 / 1048576 },
            { scenario: "Mixin", stunts: 0, castle: 3638608 / 1048576 }
        ]
    },
    firstUseMs: {
        label: "FirstUse (ms)",
        axisLabel: "FirstUse invocation time (ms)",
        unit: "ms",
        note: "Lower is better · first-use invocation pass per scenario",
        rows: [
            { scenario: "Stub", stunts: 45.757, castle: 46.905 },
            { scenario: "Forwarding", stunts: 41.203, castle: 76.879 },
            { scenario: "Pipeline", stunts: 70.588, castle: 82.885 },
            { scenario: "Async", stunts: 151.644, castle: 157.130 },
            { scenario: "ClassProxy", stunts: 59.005, castle: 92.146 },
            { scenario: "RefOut", stunts: 97.323, castle: 139.666 },
            { scenario: "Mixin", stunts: 39.731, castle: 64.771 }
        ]
    }
};

function themeColors() {
    const cs = getComputedStyle(document.documentElement);
    const get = (name, fallback) => cs.getPropertyValue(name).trim() || fallback;
    return {
        fg: get("--lunet-color-foreground", "#17122e"),
        bg: get("--lunet-color-background", "#fbfaff"),
        border: get("--lunet-color-border-strong", "rgba(23, 18, 46, 0.24)"),
        stunts: get("--stunts-primary", "#512bd4"),
        cyan: get("--lunet-color-cyan", "#0a7c88"),
        castle: get("--lunet-color-yellow", "#9a5f00"),
        gen: get("--lunet-color-magenta", "#8b2fc9")
    };
}

function libRange(t) {
    return [t.stunts, t.castle];
}

function fmt(val, unit) {
    if (unit === "ms") {
        if (val >= 1000) return (val / 1000).toFixed(2) + " s";
        if (val >= 100) return val.toFixed(0) + " ms";
        if (val >= 10) return val.toFixed(1) + " ms";
        return val.toFixed(2) + " ms";
    }
    if (unit === "s") {
        return val >= 10 ? val.toFixed(1) + " s" : val.toFixed(2) + " s";
    }
    if (unit === "mb") {
        if (val === 0) return "0 B";
        if (val >= 10) return val.toFixed(1) + " MB";
        if (val >= 1) return val.toFixed(2) + " MB";
        return (val * 1024).toFixed(0) + " KB";
    }
    if (unit === "kb") {
        if (val >= 1024) return (val / 1024).toFixed(2) + " MB";
        return val.toFixed(0) + " KB";
    }
    if (unit === "x") {
        return (val >= 10 ? val.toFixed(1) : val.toFixed(2)) + "x";
    }
    return String(val);
}

function ratioBadge(stuntsVal, castleVal, unit) {
    const ratio = stuntsVal / castleVal;
    if (ratio <= 0.95) {
        const factor = castleVal / stuntsVal;
        const suffix = (unit === "mb" || unit === "kb") ? "less" : "faster";
        return { text: (factor >= 10 ? factor.toFixed(1) : factor.toFixed(2)) + "x " + suffix, cls: "is-win" };
    }
    if (ratio < 1.08) return { text: "~parity", cls: "is-neutral" };
    const suffix = (unit === "mb" || unit === "kb") ? "more" : "slower";
    return { text: (ratio >= 10 ? ratio.toFixed(1) : ratio.toFixed(2)) + "x " + suffix, cls: "is-tradeoff" };
}

function el(tag, className, text) {
    const node = document.createElement(tag);
    if (className) node.className = className;
    if (text !== undefined) node.textContent = text;
    return node;
}

function baseStyle(t) {
    return {
        background: "transparent",
        color: t.fg,
        fontSize: "12px",
        overflow: "visible"
    };
}

function renderLegend(items, noteText) {
    const legend = el("div", "stunts-chart-legend");
    for (const item of items) {
        const wrap = el("span", "stunts-legend-item");
        wrap.appendChild(el("span", "stunts-legend-swatch " + item.swatch));
        wrap.appendChild(document.createTextNode(item.label));
        legend.appendChild(wrap);
    }
    if (noteText) legend.appendChild(el("span", "stunts-chart-note", noteText));
    return legend;
}

const DEFAULT_LEGEND = [
    { swatch: "stunts-swatch-stunts", label: "Stunts (Compiled)" },
    { swatch: "stunts-swatch-castle", label: "Castle.DynamicProxy" }
];

const BUILD_LEGEND = [
    { swatch: "stunts-swatch-gen", label: "StuntGenerator" },
    { swatch: "stunts-swatch-stunts", label: "Stunts Csc" },
    { swatch: "stunts-swatch-castle", label: "Castle.DynamicProxy Csc" },
    { swatch: "stunts-swatch-msbuild", label: "MSBuild overhead" }
];

const allRefreshers = [];

function observeWidth(container, renderFn) {
    let lastWidth = 0;
    const force = () => renderFn(Math.max(320, Math.floor(container.getBoundingClientRect().width) || 680));
    const onResize = () => {
        const w = Math.max(320, Math.floor(container.getBoundingClientRect().width) || 680);
        if (w !== lastWidth) {
            lastWidth = w;
            renderFn(w);
        }
    };
    onResize();
    if (typeof ResizeObserver !== "undefined") {
        const ro = new ResizeObserver(onResize);
        ro.observe(container);
    }
    allRefreshers.push(force);
    return force;
}

function flatten(rows, groupField) {
    const out = [];
    for (const row of rows) {
        for (const key of ["stunts", "castle"]) {
            out.push({
                group: row[groupField],
                library: LIB_KEY_TO_NAME[key],
                value: row[key],
                stunts: row.stunts,
                castle: row.castle
            });
        }
    }
    return out;
}

function logFloorOf(values) {
    let min = Infinity;
    for (const v of values) {
        if (v > 0 && v < min) min = v;
    }
    const exp = Math.floor(Math.log10(min));
    return Math.pow(10, exp) * 0.5;
}

// ---------------------------------------------------------------------------
// Chart 1: Runtime & Startup Scaling (Line + Dot + Pointer Tooltips)
// ---------------------------------------------------------------------------
function mountScaleRuntime(host) {
    let activeKey = "processWall";
    let useLog = false;

    const card = el("div", "stunts-chart-card");
    const header = el("div", "stunts-chart-header");
    const titleWrap = el("div");
    titleWrap.appendChild(el("h4", "stunts-chart-title", "Runtime & startup scaling (100 → 1,000 → 6,363 types)"));
    titleWrap.appendChild(el("p", "stunts-chart-subtitle", "Hover any point for exact 3-sample medians. Switch to Log scale to compare orders of magnitude."));
    header.appendChild(titleWrap);

    const controls = el("div", "stunts-chart-controls");
    const buttons = new Map();
    for (const [key, cfg] of Object.entries(SCALE_METRICS)) {
        const btn = el("button", "stunts-chart-pill", cfg.label);
        btn.type = "button";
        btn.addEventListener("click", () => {
            activeKey = key;
            refresh();
        });
        controls.appendChild(btn);
        buttons.set(key, btn);
    }

    const logBtn = el("button", "stunts-chart-scale-btn", "Scale: Linear");
    logBtn.type = "button";
    logBtn.addEventListener("click", () => {
        useLog = !useLog;
        refresh();
    });
    controls.appendChild(logBtn);
    header.appendChild(controls);
    card.appendChild(header);

    const legendHost = el("div");
    const mount = el("div", "stunts-plot-mount");
    card.appendChild(legendHost);
    card.appendChild(mount);
    host.replaceChildren(card);

    function render(width) {
        const t = themeColors();
        for (const [k, btn] of buttons.entries()) {
            btn.classList.toggle("is-active", k === activeKey);
            btn.setAttribute("aria-pressed", k === activeKey ? "true" : "false");
        }
        logBtn.classList.toggle("is-active", useLog);
        logBtn.textContent = useLog ? "Scale: Log" : "Scale: Linear";

        const cfg = SCALE_METRICS[activeKey];
        legendHost.replaceChildren(renderLegend(DEFAULT_LEGEND, cfg.note));

        const data = flatten(cfg.rows, "scale").map(d => ({
            ...d,
            scaleLabel: SCALE_LABELS[d.group]
        }));
        const domain = SCALES.map(s => SCALE_LABELS[s]);
        const values = data.map(d => d.value);
        const yMax = Math.max(...values);

        const marks = [
            Plot.line(data, {
                x: "scaleLabel",
                y: "value",
                stroke: "library",
                strokeWidth: 2.75,
                curve: "monotone-x"
            }),
            Plot.dot(data, {
                x: "scaleLabel",
                y: "value",
                fill: "library",
                stroke: t.bg,
                strokeWidth: 2,
                r: 5.5
            }),
            Plot.text(data, {
                x: "scaleLabel",
                y: "value",
                text: d => fmt(d.value, cfg.unit),
                dy: -11,
                fill: t.fg,
                fontSize: 11,
                fontFamily: "var(--bs-font-monospace)"
            }),
            Plot.tip(data, Plot.pointer({
                x: "scaleLabel",
                y: "value",
                title: d => `${d.library}\n${d.scaleLabel}: ${fmt(d.value, cfg.unit)}`
            }))
        ];
        if (!useLog) marks.unshift(Plot.ruleY([0], { stroke: t.border }));

        const plot = Plot.plot({
            width,
            height: 300,
            marginTop: 28,
            marginRight: 42,
            marginBottom: 38,
            marginLeft: 66,
            style: baseStyle(t),
            x: {
                domain,
                label: null,
                padding: 0.25
            },
            y: {
                type: useLog ? "log" : "linear",
                domain: useLog ? [logFloorOf(values), yMax * 1.65] : [0, yMax * 1.18],
                grid: true,
                label: cfg.axisLabel,
                tickFormat: v => fmt(v, cfg.unit)
            },
            color: {
                domain: LIBS,
                range: libRange(t)
            },
            marks
        });
        mount.replaceChildren(plot);
    }

    const refresh = observeWidth(mount, render);
}

// ---------------------------------------------------------------------------
// Chart 2: Real-World 6k+ Corpus (6-panel calibrated Observable Plot grid)
// ---------------------------------------------------------------------------
function mountCorpusGrid(host) {
    let useLog = false;

    const wrap = el("div");
    const header = el("div", "stunts-chart-header");
    const legendWrap = el("div");
    legendWrap.appendChild(renderLegend(DEFAULT_LEGEND, "Lower is better · 1,356 real-world interfaces inside the 6,363-type corpus"));
    header.appendChild(legendWrap);

    const logBtn = el("button", "stunts-chart-scale-btn", "Scale: Linear");
    logBtn.type = "button";
    logBtn.addEventListener("click", () => {
        useLog = !useLog;
        drawAll();
    });
    header.appendChild(logBtn);
    wrap.appendChild(header);

    const grid = el("div", "stunts-mini-grid");
    const mounts = [];

    for (const panel of CORPUS_PANELS) {
        const card = el("div", "stunts-mini-panel");
        const head = el("div", "stunts-mini-head");
        const titleBox = el("div");
        titleBox.appendChild(el("div", "stunts-mini-title", panel.title));
        titleBox.appendChild(el("div", "stunts-chart-subtitle", panel.subtitle));
        head.appendChild(titleBox);

        const badge = ratioBadge(panel.values.stunts, panel.values.castle, panel.unit);
        head.appendChild(el("span", "stunts-ratio-badge " + badge.cls, badge.text));
        card.appendChild(head);

        const mount = el("div", "stunts-plot-mount");
        card.appendChild(mount);
        grid.appendChild(card);
        mounts.push({ panel, mount });
    }

    wrap.appendChild(grid);
    host.replaceChildren(wrap);

    function drawPanel({ panel, mount }, width) {
        const t = themeColors();
        const data = [
            { library: LIBS[0], value: panel.values.stunts },
            { library: LIBS[1], value: panel.values.castle }
        ];
        const values = data.map(d => d.value);
        const maxVal = Math.max(...values);
        const floor = logFloorOf(values);

        const marks = useLog
            ? [
                Plot.link(data, {
                    x1: () => floor,
                    x2: "value",
                    y1: "library",
                    y2: "library",
                    stroke: "library",
                    strokeWidth: 4,
                    strokeOpacity: 0.78
                }),
                Plot.dot(data, {
                    x: "value",
                    y: "library",
                    fill: "library",
                    r: 6
                }),
                Plot.text(data, {
                    x: "value",
                    y: "library",
                    text: d => fmt(d.value, panel.unit),
                    dx: 9,
                    textAnchor: "start",
                    fill: t.fg,
                    fontSize: 11,
                    fontFamily: "var(--bs-font-monospace)"
                }),
                Plot.tip(data, Plot.pointerY({
                    x: "value",
                    y: "library",
                    title: d => `${d.library}\n${fmt(d.value, panel.unit)}`
                }))
            ]
            : [
                Plot.ruleX([0], { stroke: t.border }),
                Plot.barX(data, {
                    x: "value",
                    y: "library",
                    fill: "library",
                    rx: 4
                }),
                Plot.text(data, {
                    x: "value",
                    y: "library",
                    text: d => fmt(d.value, panel.unit),
                    dx: 6,
                    textAnchor: "start",
                    fill: t.fg,
                    fontSize: 11,
                    fontFamily: "var(--bs-font-monospace)"
                }),
                Plot.tip(data, Plot.pointerY({
                    x: "value",
                    y: "library",
                    title: d => `${d.library}\n${fmt(d.value, panel.unit)}`
                }))
            ];

        const plot = Plot.plot({
            width: Math.max(260, width),
            height: 102,
            marginTop: 6,
            marginRight: 66,
            marginBottom: 28,
            marginLeft: 128,
            style: baseStyle(t),
            x: {
                type: useLog ? "log" : "linear",
                domain: useLog ? [floor, maxVal * 2.4] : [0, maxVal * 1.24],
                grid: true,
                ticks: 4,
                label: null,
                tickFormat: v => fmt(v, panel.unit)
            },
            y: {
                domain: LIBS,
                label: null,
                padding: 0.3
            },
            color: {
                domain: LIBS,
                range: libRange(t)
            },
            marks
        });
        mount.replaceChildren(plot);
    }

    const refreshers = mounts.map(item => observeWidth(item.mount, w => drawPanel(item, w)));
    function drawAll() {
        logBtn.classList.toggle("is-active", useLog);
        logBtn.textContent = useLog ? "Scale: Log" : "Scale: Linear";
        for (const r of refreshers) r();
    }
}

// ---------------------------------------------------------------------------
// Chart 3: Build Breakdown + DLL Size + Build-vs-Runtime Tradeoff Scatter
// ---------------------------------------------------------------------------
function mountBuildTradeoff(host) {
    let activeTab = "cold";

    const card = el("div", "stunts-chart-card");
    const header = el("div", "stunts-chart-header");
    const titleWrap = el("div");
    titleWrap.appendChild(el("h4", "stunts-chart-title", "Build time breakdown, assembly size & runtime tradeoff"));
    titleWrap.appendChild(el("p", "stunts-chart-subtitle", "StuntGenerator takes 0.27 s – 1.23 s cold (0.76 s warm at 6,363 types); Csc compiling generated C# accounts for the build delta."));
    header.appendChild(titleWrap);

    const tabs = [
        { key: "cold", label: "Cold rebuild" },
        { key: "warm", label: "Warm rebuild" },
        { key: "dll", label: "Output DLL size" },
        { key: "frontier", label: "Build vs Runtime" }
    ];
    const controls = el("div", "stunts-chart-controls");
    const buttons = new Map();
    for (const t of tabs) {
        const btn = el("button", "stunts-chart-pill", t.label);
        btn.type = "button";
        btn.addEventListener("click", () => {
            activeTab = t.key;
            refresh();
        });
        controls.appendChild(btn);
        buttons.set(t.key, btn);
    }
    header.appendChild(controls);
    card.appendChild(header);

    const legendHost = el("div");
    const mount = el("div", "stunts-plot-mount");
    card.appendChild(legendHost);
    card.appendChild(mount);
    host.replaceChildren(card);

    function renderStackedBuild(width, rows, labelNote) {
        const t = themeColors();
        legendHost.replaceChildren(renderLegend(BUILD_LEGEND, labelNote));
        const segs = [];
        const totals = [];

        for (const row of rows) {
            const scaleLabel = SCALE_LABELS[row.scale];
            for (const key of ["stunts", "castle"]) {
                const lib = LIB_KEY_TO_NAME[key];
                const d = row[key];
                const gen = d.gen || 0;
                const cscOnly = Math.max(0, d.csc - gen);
                const msb = Math.max(0, d.total - d.csc);

                let cursor = 0;
                if (gen > 0) {
                    segs.push({ scaleLabel, library: lib, partKey: "gen", x1: cursor, x2: cursor + gen, opacity: 1 });
                    cursor += gen;
                }
                segs.push({ scaleLabel, library: lib, partKey: key, x1: cursor, x2: cursor + cscOnly, opacity: 1 });
                cursor += cscOnly;
                segs.push({ scaleLabel, library: lib, partKey: key, x1: cursor, x2: cursor + msb, opacity: 0.35 });

                totals.push({
                    scaleLabel,
                    library: lib,
                    total: d.total,
                    csc: d.csc,
                    gen,
                    label: gen > 0 ? `${fmt(d.total, "s")} (gen ${fmt(gen, "s")})` : fmt(d.total, "s")
                });
            }
        }

        const maxVal = Math.max(...totals.map(x => x.total));
        const plot = Plot.plot({
            width,
            height: 255,
            marginTop: 14,
            marginRight: 138,
            marginBottom: 34,
            marginLeft: 132,
            style: baseStyle(t),
            fy: {
                domain: SCALES.map(s => SCALE_LABELS[s]),
                label: null
            },
            y: {
                domain: LIBS,
                label: null,
                padding: 0.25
            },
            x: {
                domain: [0, maxVal * 1.18],
                grid: true,
                label: "Rebuild wall time (s)",
                tickFormat: v => fmt(v, "s")
            },
            color: {
                domain: ["gen", "stunts", "castle"],
                range: [t.gen, t.stunts, t.castle]
            },
            marks: [
                Plot.ruleX([0], { stroke: t.border }),
                Plot.barX(segs, {
                    x1: "x1",
                    x2: "x2",
                    y: "library",
                    fy: "scaleLabel",
                    fill: "partKey",
                    fillOpacity: d => d.opacity,
                    rx: 3
                }),
                Plot.text(totals, {
                    x: "total",
                    y: "library",
                    fy: "scaleLabel",
                    text: "label",
                    dx: 6,
                    textAnchor: "start",
                    fill: t.fg,
                    fontSize: 11,
                    fontFamily: "var(--bs-font-monospace)"
                }),
                Plot.tip(totals, Plot.pointerY({
                    x: "total",
                    y: "library",
                    fy: "scaleLabel",
                    title: d => d.gen > 0
                        ? `${d.library} (${d.scaleLabel})\nWall: ${fmt(d.total, "s")}\nCsc: ${fmt(d.csc, "s")}\nStuntGenerator: ${fmt(d.gen, "s")}`
                        : `${d.library} (${d.scaleLabel})\nWall: ${fmt(d.total, "s")}\nCsc: ${fmt(d.csc, "s")}`
                }))
            ]
        });
        mount.replaceChildren(plot);
    }

    function renderDllSize(width) {
        const t = themeColors();
        legendHost.replaceChildren(renderLegend(DEFAULT_LEGEND, "Lower is better · compiled Release Bench.dll size"));
        const data = flatten(BUILD_DATA.dllMb, "scale").map(d => ({
            ...d,
            scaleLabel: SCALE_LABELS[d.group]
        }));
        const maxVal = Math.max(...data.map(d => d.value));

        const plot = Plot.plot({
            width,
            height: 245,
            marginTop: 14,
            marginRight: 78,
            marginBottom: 34,
            marginLeft: 132,
            style: baseStyle(t),
            fy: { domain: SCALES.map(s => SCALE_LABELS[s]), label: null },
            y: { domain: LIBS, label: null, padding: 0.25 },
            x: {
                domain: [0, maxVal * 1.18],
                grid: true,
                label: "Output assembly size (MB)",
                tickFormat: v => fmt(v, "mb")
            },
            color: { domain: LIBS, range: libRange(t) },
            marks: [
                Plot.ruleX([0], { stroke: t.border }),
                Plot.barX(data, { x: "value", y: "library", fy: "scaleLabel", fill: "library", rx: 3 }),
                Plot.text(data, {
                    x: "value",
                    y: "library",
                    fy: "scaleLabel",
                    text: d => fmt(d.value, "mb"),
                    dx: 6,
                    textAnchor: "start",
                    fill: t.fg,
                    fontSize: 11,
                    fontFamily: "var(--bs-font-monospace)"
                }),
                Plot.tip(data, Plot.pointerY({
                    x: "value",
                    y: "library",
                    fy: "scaleLabel",
                    title: d => `${d.library} (${d.scaleLabel})\nDLL size: ${fmt(d.value, "mb")}`
                }))
            ]
        });
        mount.replaceChildren(plot);
    }

    function renderFrontier(width) {
        const t = themeColors();
        legendHost.replaceChildren(renderLegend(DEFAULT_LEGEND, "Log–log · arrows trace Castle → Stunts at each scale (down = faster runtime, right = longer build)"));
        const points = [];
        const links = [];

        for (let i = 0; i < SCALES.length; i++) {
            const scale = SCALES[i];
            const b = BUILD_DATA.cold[i];
            const r = SCALE_METRICS.processWall.rows[i];
            const scaleLabel = SCALE_LABELS[scale];

            for (const key of ["stunts", "castle"]) {
                points.push({
                    scale: scaleLabel,
                    library: LIB_KEY_TO_NAME[key],
                    buildS: b[key].total,
                    runS: r[key] / 1000,
                    shortLabel: `${scaleLabel} · ${key === "stunts" ? "Stunts" : "Castle"}`
                });
            }
            links.push({
                scale: scaleLabel,
                x1: b.castle.total,
                y1: r.castle / 1000,
                x2: b.stunts.total,
                y2: r.stunts / 1000
            });
        }

        const plot = Plot.plot({
            width,
            height: 330,
            marginTop: 24,
            marginRight: 36,
            marginBottom: 42,
            marginLeft: 64,
            style: baseStyle(t),
            x: {
                type: "log",
                domain: [2, 100],
                grid: true,
                label: "Cold rebuild wall time (s, log scale) →",
                tickFormat: v => fmt(v, "s")
            },
            y: {
                type: "log",
                domain: [0.25, 12],
                grid: true,
                label: "↑ Process wall time (s, log scale)",
                tickFormat: v => fmt(v, "s")
            },
            color: { domain: LIBS, range: libRange(t) },
            marks: [
                Plot.link(links, {
                    x1: "x1",
                    y1: "y1",
                    x2: "x2",
                    y2: "y2",
                    stroke: t.stunts,
                    strokeWidth: 1.75,
                    strokeDasharray: "4,3",
                    markerEnd: "arrow"
                }),
                Plot.dot(points, {
                    x: "buildS",
                    y: "runS",
                    fill: "library",
                    stroke: t.bg,
                    strokeWidth: 2,
                    r: 6.5
                }),
                Plot.text(points, {
                    x: "buildS",
                    y: "runS",
                    text: "shortLabel",
                    dy: p => p.library === LIBS[0] ? 15 : -12,
                    fill: t.fg,
                    fontSize: 10.5
                }),
                Plot.tip(points, Plot.pointer({
                    x: "buildS",
                    y: "runS",
                    title: d => `${d.library} · ${d.scale}\nCold build: ${fmt(d.buildS, "s")}\nProcess wall: ${fmt(d.runS, "s")}`
                }))
            ]
        });
        mount.replaceChildren(plot);
    }

    function render(width) {
        for (const [k, btn] of buttons.entries()) {
            btn.classList.toggle("is-active", k === activeTab);
            btn.setAttribute("aria-pressed", k === activeTab ? "true" : "false");
        }
        if (activeTab === "cold") {
            renderStackedBuild(width, BUILD_DATA.cold, "Lower is better · empty StuntsCacheDir · StuntGenerator vs Csc vs MSBuild");
        } else if (activeTab === "warm") {
            renderStackedBuild(width, BUILD_DATA.warm, "Lower is better · reused StuntsCacheDir · StuntGenerator drops to 0.76 s at 6,363 types");
        } else if (activeTab === "dll") {
            renderDllSize(width);
        } else {
            renderFrontier(width);
        }
    }

    const refresh = observeWidth(mount, render);
}

// ---------------------------------------------------------------------------
// Chart 4: 7 Scenarios — Proxy Creation + Speedup Lollipop (1,000 types)
// ---------------------------------------------------------------------------
function mountScenarioCreate(host) {
    let activeKey = "firstUseMs";
    let useLog = false;

    const card = el("div", "stunts-chart-card");
    const header = el("div", "stunts-chart-header");
    const titleWrap = el("div");
    titleWrap.appendChild(el("h4", "stunts-chart-title", "Proxy creation across 7 interception scenarios (1,000 types)"));
    titleWrap.appendChild(el("p", "stunts-chart-subtitle", "Stunts leads every scenario on both cold and steady-state proxy creation. Try the Speedup lollipop or Log scale."));
    header.appendChild(titleWrap);

    const controls = el("div", "stunts-chart-controls");
    const buttons = new Map();
    const tabs = [
        ...Object.entries(SCENARIO_CREATE).map(([key, cfg]) => ({ key, label: cfg.label })),
        { key: "speedup", label: "Speedup vs Castle" }
    ];
    for (const t of tabs) {
        const btn = el("button", "stunts-chart-pill", t.label);
        btn.type = "button";
        btn.addEventListener("click", () => {
            activeKey = t.key;
            refresh();
        });
        controls.appendChild(btn);
        buttons.set(t.key, btn);
    }

    const logBtn = el("button", "stunts-chart-scale-btn", "Scale: Linear");
    logBtn.type = "button";
    logBtn.addEventListener("click", () => {
        useLog = !useLog;
        refresh();
    });
    controls.appendChild(logBtn);
    header.appendChild(controls);
    card.appendChild(header);

    const legendHost = el("div");
    const mount = el("div", "stunts-plot-mount");
    card.appendChild(legendHost);
    card.appendChild(mount);
    host.replaceChildren(card);

    function renderSpeedupLollipop(width) {
        const t = themeColors();
        const metricLegend = [
            { swatch: "stunts-swatch-stunts", label: "Steady creation speedup (× faster)" },
            { swatch: "stunts-swatch-dynamic", label: "Cold creation speedup (× faster)" },
            { swatch: "stunts-swatch-gen", label: "Cold allocation reduction (× less)" }
        ];
        legendHost.replaceChildren(renderLegend(metricLegend, "Higher is better · Castle.DynamicProxy ÷ Stunts (Compiled) multiplier (1x = parity)"));

        const items = [];
        for (let i = 0; i < SCENARIO_ORDER.length; i++) {
            const sc = SCENARIO_ORDER[i];
            const coldT = SCENARIO_CREATE.firstUseMs.rows[i];
            const coldA = SCENARIO_CREATE.firstUseMb.rows[i];
            const steadyT = SCENARIO_CREATE.steadyMs.rows[i];

            items.push({ scenario: sc, metric: "Steady time", factor: steadyT.castle / steadyT.stunts });
            items.push({ scenario: sc, metric: "Cold time", factor: coldT.castle / coldT.stunts });
            items.push({ scenario: sc, metric: "Cold alloc", factor: coldA.castle / coldA.stunts });
        }

        const maxFactor = Math.max(...items.map(d => d.factor));
        const plot = Plot.plot({
            width,
            height: 430,
            marginTop: 12,
            marginRight: 64,
            marginBottom: 34,
            marginLeft: 96,
            style: baseStyle(t),
            fy: { domain: SCENARIO_ORDER, label: null },
            y: { domain: ["Steady time", "Cold time", "Cold alloc"], label: null, padding: 0.25 },
            x: {
                domain: [0, maxFactor * 1.15],
                grid: true,
                label: "Advantage over Castle.DynamicProxy (×)",
                tickFormat: v => v + "x"
            },
            color: {
                domain: ["Steady time", "Cold time", "Cold alloc"],
                range: [t.stunts, t.cyan, t.gen]
            },
            marks: [
                Plot.ruleX([1], { stroke: t.border, strokeDasharray: "3,3" }),
                Plot.link(items, {
                    x1: () => 1,
                    x2: "factor",
                    y1: "metric",
                    y2: "metric",
                    fy: "scenario",
                    stroke: "metric",
                    strokeWidth: 3
                }),
                Plot.dot(items, {
                    x: "factor",
                    y: "metric",
                    fy: "scenario",
                    fill: "metric",
                    r: 5
                }),
                Plot.text(items, {
                    x: "factor",
                    y: "metric",
                    fy: "scenario",
                    text: d => fmt(d.factor, "x"),
                    dx: 8,
                    textAnchor: "start",
                    fill: t.fg,
                    fontSize: 10.5,
                    fontFamily: "var(--bs-font-monospace)"
                }),
                Plot.tip(items, Plot.pointerY({
                    x: "factor",
                    y: "metric",
                    fy: "scenario",
                    title: d => `${d.scenario} · ${d.metric}\n${fmt(d.factor, "x")} better than Castle`
                }))
            ]
        });
        mount.replaceChildren(plot);
    }

    function render(width) {
        for (const [k, btn] of buttons.entries()) {
            btn.classList.toggle("is-active", k === activeKey);
            btn.setAttribute("aria-pressed", k === activeKey ? "true" : "false");
        }
        const isSpeedup = activeKey === "speedup";
        logBtn.style.display = isSpeedup ? "none" : "";
        logBtn.classList.toggle("is-active", useLog && !isSpeedup);
        logBtn.textContent = useLog ? "Scale: Log" : "Scale: Linear";

        if (isSpeedup) {
            renderSpeedupLollipop(width);
            return;
        }

        const cfg = SCENARIO_CREATE[activeKey];
        legendHost.replaceChildren(renderLegend(DEFAULT_LEGEND, cfg.note));
        mount.replaceChildren(renderFacetedScenarioPlot(width, cfg, useLog));
    }

    const refresh = observeWidth(mount, render);
}

// ---------------------------------------------------------------------------
// Chart 5: 7 Scenarios — Method Interception + Time-vs-Alloc Pareto Scatter
// ---------------------------------------------------------------------------
function mountScenarioInvoke(host) {
    let activeKey = "steadyMs";
    let useLog = false;

    const card = el("div", "stunts-chart-card");
    const header = el("div", "stunts-chart-header");
    const titleWrap = el("div");
    titleWrap.appendChild(el("h4", "stunts-chart-title", "Method interception across 7 scenarios (1,000 types)"));
    titleWrap.appendChild(el("p", "stunts-chart-subtitle", "Stunts leads on allocations in all 7 scenarios (0 B for Forwarding & Mixin) and leads on wall time in 5/7 at 1,000 types (8/8 at corpus-6k)."));
    header.appendChild(titleWrap);

    const controls = el("div", "stunts-chart-controls");
    const buttons = new Map();
    const tabs = [
        ...Object.entries(SCENARIO_INVOKE).map(([key, cfg]) => ({ key, label: cfg.label })),
        { key: "scatter", label: "Time vs Alloc" }
    ];
    for (const t of tabs) {
        const btn = el("button", "stunts-chart-pill", t.label);
        btn.type = "button";
        btn.addEventListener("click", () => {
            activeKey = t.key;
            refresh();
        });
        controls.appendChild(btn);
        buttons.set(t.key, btn);
    }

    const logBtn = el("button", "stunts-chart-scale-btn", "Scale: Linear");
    logBtn.type = "button";
    logBtn.addEventListener("click", () => {
        useLog = !useLog;
        refresh();
    });
    controls.appendChild(logBtn);
    header.appendChild(controls);
    card.appendChild(header);

    const legendHost = el("div");
    const mount = el("div", "stunts-plot-mount");
    card.appendChild(legendHost);
    card.appendChild(mount);
    host.replaceChildren(card);

    function renderTimeVsAllocScatter(width) {
        const t = themeColors();
        legendHost.replaceChildren(renderLegend(DEFAULT_LEGEND, "Log–log · bottom-left is faster & allocates less · 0 B points plotted at floor (0.1 MB)"));

        const allocFloor = 0.1;
        const points = [];
        const links = [];
        for (let i = 0; i < SCENARIO_ORDER.length; i++) {
            const sc = SCENARIO_ORDER[i];
            const msRow = SCENARIO_INVOKE.steadyMs.rows[i];
            const mbRow = SCENARIO_INVOKE.steadyMb.rows[i];
            for (const key of ["stunts", "castle"]) {
                points.push({
                    scenario: sc,
                    library: LIB_KEY_TO_NAME[key],
                    ms: msRow[key],
                    mb: mbRow[key],
                    plotMb: mbRow[key] > 0 ? mbRow[key] : allocFloor,
                    showLabel: key === "stunts"
                });
            }
            links.push({
                scenario: sc,
                x1: msRow.castle,
                y1: mbRow.castle > 0 ? mbRow.castle : allocFloor,
                x2: msRow.stunts,
                y2: mbRow.stunts > 0 ? mbRow.stunts : allocFloor
            });
        }

        const plot = Plot.plot({
            width,
            height: 350,
            marginTop: 22,
            marginRight: 42,
            marginBottom: 42,
            marginLeft: 64,
            style: baseStyle(t),
            x: {
                type: "log",
                domain: [0.3, 10],
                grid: true,
                label: "Steady invocation time (ms, log scale) →",
                tickFormat: v => fmt(v, "ms")
            },
            y: {
                type: "log",
                domain: [0.08, 12],
                grid: true,
                label: "↑ Steady allocations (MB, log scale)",
                tickFormat: v => v <= allocFloor ? "0 B" : fmt(v, "mb")
            },
            color: { domain: LIBS, range: libRange(t) },
            marks: [
                Plot.link(links, {
                    x1: "x1",
                    y1: "y1",
                    x2: "x2",
                    y2: "y2",
                    stroke: t.border,
                    strokeWidth: 1.35,
                    strokeDasharray: "3,3"
                }),
                Plot.dot(points, {
                    x: "ms",
                    y: "plotMb",
                    fill: "library",
                    stroke: t.bg,
                    strokeWidth: 1.75,
                    r: 6.25
                }),
                Plot.text(points.filter(p => p.showLabel), {
                    x: "ms",
                    y: "plotMb",
                    text: "scenario",
                    dx: 9,
                    dy: -4,
                    textAnchor: "start",
                    fill: t.fg,
                    fontSize: 10.5
                }),
                Plot.tip(points, Plot.pointer({
                    x: "ms",
                    y: "plotMb",
                    title: d => `${d.scenario} · ${d.library}\nTime: ${fmt(d.ms, "ms")}\nAlloc: ${fmt(d.mb, "mb")}`
                }))
            ]
        });
        mount.replaceChildren(plot);
    }

    function render(width) {
        for (const [k, btn] of buttons.entries()) {
            btn.classList.toggle("is-active", k === activeKey);
            btn.setAttribute("aria-pressed", k === activeKey ? "true" : "false");
        }
        const isScatter = activeKey === "scatter";
        logBtn.style.display = isScatter ? "none" : "";
        logBtn.classList.toggle("is-active", useLog && !isScatter);
        logBtn.textContent = useLog ? "Scale: Log" : "Scale: Linear";

        if (isScatter) {
            renderTimeVsAllocScatter(width);
            return;
        }

        const cfg = SCENARIO_INVOKE[activeKey];
        legendHost.replaceChildren(renderLegend(DEFAULT_LEGEND, cfg.note));
        mount.replaceChildren(renderFacetedScenarioPlot(width, cfg, useLog));
    }

    const refresh = observeWidth(mount, render);
}

function renderFacetedScenarioPlot(width, cfg, useLog) {
    const t = themeColors();
    const data = flatten(cfg.rows, "scenario");
    const values = data.map(d => d.value);
    const maxVal = Math.max(...values);
    const floor = logFloorOf(values);
    const plotted = useLog ? data.map(d => ({ ...d, plotValue: d.value > 0 ? d.value : floor })) : data;

    const marks = useLog
        ? [
            Plot.link(plotted, {
                x1: () => floor,
                x2: "plotValue",
                y1: "library",
                y2: "library",
                fy: "group",
                stroke: "library",
                strokeWidth: 4,
                strokeOpacity: 0.78
            }),
            Plot.dot(plotted, {
                x: "plotValue",
                y: "library",
                fy: "group",
                fill: "library",
                r: 5.5
            }),
            Plot.text(plotted, {
                x: "plotValue",
                y: "library",
                fy: "group",
                text: d => fmt(d.value, cfg.unit),
                dx: 8,
                textAnchor: "start",
                fill: t.fg,
                fontSize: 10.5,
                fontFamily: "var(--bs-font-monospace)"
            }),
            Plot.tip(plotted, Plot.pointerY({
                x: "plotValue",
                y: "library",
                fy: "group",
                title: d => `${d.group} · ${d.library}\n${fmt(d.value, cfg.unit)}`
            }))
        ]
        : [
            Plot.ruleX([0], { stroke: t.border }),
            Plot.barX(data, {
                x: "value",
                y: "library",
                fy: "group",
                fill: "library",
                rx: 3
            }),
            Plot.text(data, {
                x: "value",
                y: "library",
                fy: "group",
                text: d => fmt(d.value, cfg.unit),
                dx: 6,
                textAnchor: "start",
                fill: t.fg,
                fontSize: 10.5,
                fontFamily: "var(--bs-font-monospace)"
            }),
            Plot.tip(data, Plot.pointerY({
                x: "value",
                y: "library",
                fy: "group",
                title: d => `${d.group} · ${d.library}\n${fmt(d.value, cfg.unit)}`
            }))
        ];

    return Plot.plot({
        width,
        height: 390,
        marginTop: 10,
        marginRight: 72,
        marginBottom: 34,
        marginLeft: 132,
        style: baseStyle(t),
        fy: { domain: SCENARIO_ORDER, label: null },
        y: { domain: LIBS, label: null, padding: 0.25 },
        x: {
            type: useLog ? "log" : "linear",
            domain: useLog ? [floor, maxVal * 2.4] : [0, maxVal * 1.18],
            grid: true,
            label: cfg.axisLabel,
            tickFormat: v => fmt(v, cfg.unit)
        },
        color: { domain: LIBS, range: libRange(t) },
        marks
    });
}

function watchThemeChanges() {
    const refreshAll = () => {
        for (const fn of allRefreshers) fn();
    };
    if (typeof MutationObserver !== "undefined") {
        new MutationObserver(refreshAll).observe(document.documentElement, {
            attributes: true,
            attributeFilter: ["data-bs-theme", "data-lunet-theme-mode"]
        });
    }
    if (typeof window !== "undefined" && window.matchMedia) {
        window.matchMedia("(prefers-color-scheme: dark)").addEventListener("change", refreshAll);
    }
}

function init() {
    const mounts = [
        ["chart-scale-runtime", mountScaleRuntime],
        ["chart-corpus-6k", mountCorpusGrid],
        ["chart-build-tradeoff", mountBuildTradeoff],
        ["chart-scenarios-create", mountScenarioCreate],
        ["chart-scenarios-invoke", mountScenarioInvoke]
    ];

    for (const [id, fn] of mounts) {
        const host = document.getElementById(id);
        if (!host) continue;
        try {
            fn(host);
        } catch (err) {
            host.replaceChildren(el("div", "stunts-chart-fallback", "Interactive chart unavailable (see exact numbers below)."));
            console.error("Failed to render benchmark chart " + id, err);
        }
    }
    watchThemeChanges();
}

if (document.readyState === "loading") {
    document.addEventListener("DOMContentLoaded", init);
} else {
    init();
}
