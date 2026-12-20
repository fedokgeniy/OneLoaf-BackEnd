// Tour of the app for OneLoaf Web: finds the elements a step points at, dims the rest of the page around them and
// keeps the cut-outs in place while the page scrolls, resizes or loads. ES module imported by TourBridge
// (OneLoaf.Web/Tour). No third-party code, no network access.

const KEY = "oneloaf.tour";
const WAIT_MS = 5000;
const SETTLE_MS = 1500;
const RETRY_MS = 120;
const REFRESH_MS = 400;
const PAD = 4;
const RADIUS = 10;
const SVG = "http://www.w3.org/2000/svg";

let current = null;

export function read() {
    try {
        return localStorage.getItem(KEY) || "";
    } catch {
        return "";
    }
}

export function write(progress) {
    try {
        localStorage.setItem(KEY, progress);
    } catch {
        // Storage can be unavailable (private mode); the tour then lasts for this page only.
    }
}

function isVisible(el) {
    const r = el.getBoundingClientRect();
    return r.width > 0 && r.height > 0 && getComputedStyle(el).visibility !== "hidden";
}

// "name" is the first visible element with data-tour~=name; "name*" is all of them as one highlight.
function resolve(target) {
    const all = target.endsWith("*");
    const name = all ? target.slice(0, -1) : target;
    const found = [...document.querySelectorAll(`[data-tour~="${CSS.escape(name)}"]`)].filter(isVisible);
    return all ? found : found.slice(0, 1);
}

function union(elements) {
    let left = Infinity, top = Infinity, right = -Infinity, bottom = -Infinity;
    for (const el of elements) {
        const r = el.getBoundingClientRect();
        left = Math.min(left, r.left);
        top = Math.min(top, r.top);
        right = Math.max(right, r.right);
        bottom = Math.max(bottom, r.bottom);
    }
    const w = window.innerWidth, h = window.innerHeight;
    return {
        left: Math.max(0, left - PAD), top: Math.max(0, top - PAD),
        right: Math.min(w, right + PAD), bottom: Math.min(h, bottom + PAD)
    };
}

function hole(r) {
    const rad = Math.max(0, Math.min(RADIUS, (r.right - r.left) / 2, (r.bottom - r.top) / 2));
    return `M${r.left + rad} ${r.top}H${r.right - rad}A${rad} ${rad} 0 0 1 ${r.right} ${r.top + rad}`
        + `V${r.bottom - rad}A${rad} ${rad} 0 0 1 ${r.right - rad} ${r.bottom}`
        + `H${r.left + rad}A${rad} ${rad} 0 0 1 ${r.left} ${r.bottom - rad}`
        + `V${r.top + rad}A${rad} ${rad} 0 0 1 ${r.left + rad} ${r.top}Z`;
}

function build(layer) {
    layer.replaceChildren();
    const svg = document.createElementNS(SVG, "svg");
    svg.setAttribute("class", "tour-dim");
    svg.setAttribute("aria-hidden", "true");
    const path = document.createElementNS(SVG, "path");
    path.setAttribute("fill-rule", "evenodd");
    svg.appendChild(path);
    layer.appendChild(svg);
    return { svg, path, marks: [] };
}

function draw() {
    const s = current;
    if (!s) return;
    s.frame = 0;
    const rects = s.targets.map(resolve).filter(group => group.length).map(union)
        .filter(r => r.right > r.left && r.bottom > r.top);
    const w = window.innerWidth, h = window.innerHeight;
    s.parts.svg.setAttribute("viewBox", `0 0 ${w} ${h}`);
    // Positions follow the highlighted elements, so they are computed here and cannot be classes.
    s.parts.svg.style.display = rects.length ? "" : "none";
    s.parts.path.setAttribute("d", `M0 0H${w}V${h}H0Z` + rects.map(hole).join(""));

    while (s.parts.marks.length > rects.length) {
        const mark = s.parts.marks.pop();
        mark.ring.remove();
        mark.badge.remove();
    }
    rects.forEach((r, i) => {
        let mark = s.parts.marks[i];
        if (!mark) {
            mark = { ring: document.createElement("div"), badge: document.createElement("span") };
            mark.ring.className = "tour-ring";
            mark.badge.className = "tour-badge";
            mark.badge.textContent = String(i + 1);
            s.layer.append(mark.ring, mark.badge);
            s.parts.marks[i] = mark;
        }
        mark.ring.style.left = r.left + "px";
        mark.ring.style.top = r.top + "px";
        mark.ring.style.width = (r.right - r.left) + "px";
        mark.ring.style.height = (r.bottom - r.top) + "px";
        mark.badge.hidden = rects.length < 2;
        mark.badge.style.left = Math.min(w - 28, Math.max(4, r.right - 30)) + "px";
        mark.badge.style.top = Math.min(h - 28, Math.max(4, r.top - 12)) + "px";
    });

    // The panel moves to the top when what it explains is in the lower part of the screen.
    if (rects.length) {
        const middle = (Math.min(...rects.map(r => r.top)) + Math.max(...rects.map(r => r.bottom))) / 2;
        if (middle > h * 0.55) s.panel.dataset.place = "top";
        else delete s.panel.dataset.place;
    } else {
        delete s.panel.dataset.place;
    }
}

function schedule() {
    if (current && !current.frame) current.frame = requestAnimationFrame(draw);
}

function onKeyDown(e) {
    const s = current;
    if (!s) return;
    if (e.key === "Escape") {
        e.preventDefault();
        s.host.invokeMethodAsync("OnEscape");
        return;
    }
    if (e.key !== "Tab" || !s.panel.contains(document.activeElement)) return;
    const items = [...s.panel.querySelectorAll("button, a[href], input, textarea, [tabindex]:not([tabindex='-1'])")]
        .filter(el => !el.disabled && isVisible(el));
    if (!items.length) return;
    const first = items[0], last = items[items.length - 1];
    if (e.shiftKey && document.activeElement === first) {
        e.preventDefault();
        last.focus();
    } else if (!e.shiftKey && document.activeElement === last) {
        e.preventDefault();
        first.focus();
    }
}

export function show(layer, panel, targets, host) {
    clear();
    const started = performance.now();
    const s = { layer, panel, targets, host, frame: 0, timer: 0, interval: 0, parts: build(layer), cleanups: [] };
    current = s;
    const listen = (target, type, handler, options) => {
        target.addEventListener(type, handler, options);
        s.cleanups.push(() => target.removeEventListener(type, handler, options));
    };
    listen(document, "keydown", onKeyDown, true);
    s.parts.svg.style.display = "none";

    const attempt = () => {
        if (current !== s) return;
        const groups = targets.map(resolve).filter(group => group.length);
        const waited = performance.now() - started;
        const settled = groups.length === targets.length || (groups.length > 0 && waited > SETTLE_MS) || waited > WAIT_MS;
        if (!settled) {
            s.timer = setTimeout(attempt, RETRY_MS);
            return;
        }
        if (groups.length) {
            const r = groups[0][0].getBoundingClientRect();
            if (r.top < 0 || r.bottom > window.innerHeight) {
                const reduce = document.documentElement.getAttribute("data-motion") === "reduce"
                    || window.matchMedia("(prefers-reduced-motion: reduce)").matches;
                groups[0][0].scrollIntoView({ block: "center", behavior: reduce ? "auto" : "smooth" });
            }
        }
        listen(window, "resize", schedule);
        listen(document, "scroll", schedule, true);
        s.interval = setInterval(schedule, REFRESH_MS);
        draw();
        panel.focus({ preventScroll: true });
        host.invokeMethodAsync("OnShown", groups.length);
    };
    attempt();
}

export function clear() {
    const s = current;
    if (!s) return;
    current = null;
    clearTimeout(s.timer);
    clearInterval(s.interval);
    if (s.frame) cancelAnimationFrame(s.frame);
    while (s.cleanups.length) s.cleanups.pop()();
    s.layer.replaceChildren();
    delete s.panel.dataset.place;
}
