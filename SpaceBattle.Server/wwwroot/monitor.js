const $ = selector => document.querySelector(selector);
const SVG_NS = "http://www.w3.org/2000/svg";
const FIELD_W = 640;
const FIELD_H = 400;
const PAD = 44;

const games = $("#games");
const owner = $("#owner");
let connectedServer;
const ships = $("#ships");
const modeButton = $("#mode-btn");
const exitButton = $("#exit-btn");
const modeDialog = $("#mode-dialog");
const modeForm = $("#mode-form");
const modeCancelBtn = $("#mode-cancel-btn");
const resetRulesBtn = $("#reset-rules-btn");
const ruleBurnFuel = $("#rule-burn-fuel");
const ruleFollowHeading = $("#rule-follow-heading");
const ruleCheckCollisions = $("#rule-check-collisions");
const ruleHasBounds = $("#rule-has-bounds");
const ruleMinX = $("#rule-min-x");
const ruleMaxX = $("#rule-max-x");
const ruleMinY = $("#rule-min-y");
const ruleMaxY = $("#rule-max-y");
const ruleMaxStep = $("#rule-max-step");
const ruleCollisionDamage = $("#rule-collision-damage");
const ruleAllowedCommandsEl = $("#rule-allowed-commands");
const ruleDslInput = $("#rule-dsl-input");
const dslStatusEl = $("#dsl-status");
const dslFormatBtn = $("#dsl-format-btn");
const modeStartBtn = $("#mode-start-btn");
const dslPresetButtons = document.querySelectorAll("[data-dsl-preset]");
const modeLabelEl = $("#mode-label");
const commandActionsEl = $("#command-actions");
const commandParamsEl = $("#command-params");
const programPanel = $("#program-panel");
const programListEl = $("#program-list");
const programEmptyEl = $("#program-empty");
const runProgramBtn = $("#run-program-btn");
const clearProgramBtn = $("#clear-program-btn");
const transfer = $("#transfer");
const target = $("#target");
const migration = $("#migration");
const field = $("#field");
const hudEl = $("#hud");
const errorBanner = $("#connection-error");
const collisionBanner = $("#collision-banner");
const outcomeBanner = $("#outcome-banner");
const outcomeText = $("#outcome-text");
const playAgainBtn = $("#play-again-btn");
const feedEl = $("ol.event-feed");

let channel, state, knownGames;
let peers = {};
let transferring = false;
let requestedGame = new URLSearchParams(location.search).get("game");
let exportsInProgress = {};
let role = "observer";
let accessCode = "";

const when = (cond, fn) => (cond ? fn() : undefined);

function setAccess(nextRole, code) {
    role = nextRole;
    accessCode = code;
    code ? sessionStorage.setItem("gameCode", code) : sessionStorage.removeItem("gameCode");
    $("#role-name").textContent = { observer: "Наблюдатель", player: "Игрок", admin: "Админ" }[role];
    $("#role-logout").hidden = role === "observer";
    $("#role-open").textContent = role === "observer" ? "Войти по коду" : "Сменить роль";
    programmedQueue.length = 0;
    when(modeDialog.open, () => modeDialog.close());
    render();
}

async function lookupRole(code) {
    const response = await fetch("/monitor/role", { headers: { "X-Game-Code": code }, cache: "no-store" });
    when(!response.ok, () => { throw new Error(); });
    const result = await response.json();
    return ["admin", "player"].includes(result.role) ? result.role : "observer";
}

async function submitAction(path, request) {
    const headers = new Headers(request.headers);
    const code = accessCode;
    headers.set("X-Game-Code", code);
    const response = await fetch(path, { ...request, headers });
    await when(response.status === 403 && code, async () => {
        const currentRole = await lookupRole(code).catch(() => "admin");
        when(currentRole === "observer" && code === accessCode, () => {
            setAccess("observer", "");
            upsertLog("access", "Код устарел. Введите новый код сервера.", "bad");
        });
    });
    return response;
}
let wsConnected = false;
let httpOk = false;
let initialDialogShown = false;
let renderedCommandsSignature = "";
let renderedRuleCommandsSignature = "";
let dslValidationTimer = null;
let dslValidationSeq = 0;
let dslIsValid = true;
let dslPending = false;
const pending = new Map();
const rowsById = new Map();
const trails = new Map();
const fuelPeaks = new Map();
const paramInputs = new Map();
const programmedQueue = [];

const COMMAND_TITLES = {
    Move: "Лететь",
    Rotate: "Повернуть",
    TurnLeft: "Влево",
    TurnRight: "Вправо",
    Boost: "Ускорение",
    Brake: "Торможение",
    Refuel: "Дозаправка",
    Fire: "Выстрел"
};

const PARAM_LABELS = {
    degrees: "Угол °",
    delta: "Шаг",
    amount: "Топливо",
    damage: "Урон",
    range: "Дальность"
};

const STARS = Array.from({ length: 44 }, (_, i) => ({
    x: ((i * 137 + 29) % 620) + 10,
    y: ((i * 89 + 41) % 380) + 10,
    r: (i % 4 === 0) ? 1.4 : 0.85,
    o: 0.14 + (i % 5) * 0.09
}));

function el(tag, attrs = {}, text = null) {
    const node = document.createElementNS(SVG_NS, tag);
    for (const [key, value] of Object.entries(attrs)) node.setAttribute(key, String(value));
    when(text !== null, () => { node.textContent = text; });
    return node;
}

function commandLabel(command) {
    return COMMAND_TITLES[command] || command || "Команда";
}

const ERROR_BANNER_RULES = [
    [() => !httpOk && !wsConnected, "Нет связи с сервером. Переподключение..."],
    [() => !httpOk, "Сервер не отвечает. Повтор запроса..."],
    [() => !wsConnected, "Канал результатов переподключается..."]
];

function updateErrorBanner() {
    const match = ERROR_BANNER_RULES.find(([predicate]) => predicate());
    errorBanner.hidden = !match;
    errorBanner.textContent = match ? match[1] : "";
}

function updateCollisionBanner(currentState) {
    const c = currentState?.collision;
    collisionBanner.hidden = !c;
    collisionBanner.textContent = c ? `Столкновение: ${c.shipA} и ${c.shipB} в точке [${c.position.join(", ")}]` : "";
}

const OUTCOME_LABELS = {
    won: outcome => `Победа! ${outcome.reason}`,
    lost: outcome => `Поражение! ${outcome.reason}`
};

function updateOutcomeBanner(currentState) {
    const outcome = currentState?.outcome;
    outcomeBanner.hidden = !outcome;
    outcomeText.textContent = outcome
        ? (OUTCOME_LABELS[outcome.status]?.(outcome) || outcome.reason || "Игра завершена")
        : "";
    outcome ? (outcomeBanner.dataset.status = outcome.status) : delete outcomeBanner.dataset.status;
}

function createLogRow(id) {
    const row = document.createElement("li");
    row.className = "event-row";
    const title = document.createElement("span");
    title.className = "event-title";
    const time = document.createElement("time");
    row.append(title, time);
    feedEl.prepend(row);
    rowsById.set(id, row);
    trimLogFeed();
    return row;
}

function trimLogFeed() {
    while (feedEl.children.length > 200) {
        const removed = feedEl.lastChild;
        removed.remove();
        const entry = [...rowsById.entries()].find(([, val]) => val === removed);
        when(entry, () => rowsById.delete(entry[0]));
    }
}

function upsertLog(id, text, kind = "") {
    const row = rowsById.get(id) ?? createLogRow(id);
    row.dataset.kind = kind;
    row.querySelector(".event-title").textContent = text;
    row.querySelector("time").textContent = new Date().toLocaleTimeString([], {
        hour: "2-digit",
        minute: "2-digit",
        second: "2-digit"
    });
}

function shipAngleDegrees(ship) {
    const denom = ship.angleDenominator || 360;
    const raw = (ship.direction * 360) / denom;
    return ((raw % 360) + 360) % 360;
}

function recordTrailAndFuel(currentState) {
    for (const ship of currentState?.ships ?? []) {
        const key = `${currentState.serverId}:${currentState.gameId}:${ship.id}`;
        const x = ship.position[0] ?? 0;
        const y = ship.position[1] ?? 0;
        const list = trails.get(key) ?? [];
        const last = list[list.length - 1];
        when(!last || last[0] !== x || last[1] !== y, () => {
            list.push([x, y]);
            when(list.length > 25, () => list.shift());
            trails.set(key, list);
        });
        const prevMax = fuelPeaks.get(key) ?? ship.fuelLevel;
        fuelPeaks.set(key, Math.max(prevMax, ship.fuelLevel, ship.fuelConsumption || 1, 1));
    }
}

function niceStep(span, targetTicks = 6) {
    const raw = span / targetTicks;
    const power = 10 ** Math.floor(Math.log10(Math.max(raw, 1e-6)));
    const ratio = raw / power;
    return ([1, 2, 5].find(factor => ratio <= factor) ?? 10) * power;
}

function expandAxisSpan(min, max, minSpan = 14) {
    const mid = (min + max) / 2;
    return max - min < minSpan ? [mid - minSpan / 2, mid + minSpan / 2] : [min, max];
}

function computeBounds(currentState) {
    const xs = [0];
    const ys = [0];
    for (const ship of currentState.ships) {
        const x = ship.position[0] ?? 0;
        const y = ship.position[1] ?? 0;
        const vx = ship.velocity[0] ?? 0;
        const vy = ship.velocity[1] ?? 0;
        xs.push(x, x + vx);
        ys.push(y, y + vy);
        const trail = trails.get(`${currentState.serverId}:${currentState.gameId}:${ship.id}`) ?? [];
        for (const [tx, ty] of trail) {
            xs.push(tx);
            ys.push(ty);
        }
    }
    let [minX, maxX] = expandAxisSpan(Math.min(...xs), Math.max(...xs));
    let [minY, maxY] = expandAxisSpan(Math.min(...ys), Math.max(...ys));
    const padX = (maxX - minX) * 0.22;
    const padY = (maxY - minY) * 0.22;
    minX -= padX;
    maxX += padX;
    minY -= padY;
    maxY += padY;

    const plotW = FIELD_W - PAD * 2;
    const plotH = FIELD_H - PAD * 2;
    const scale = Math.min(plotW / (maxX - minX), plotH / (maxY - minY));
    const cx = (minX + maxX) / 2;
    const cy = (minY + maxY) / 2;
    const worldLeft = cx - plotW / (2 * scale);
    const worldRight = cx + plotW / (2 * scale);
    const worldBottom = cy - plotH / (2 * scale);
    const worldTop = cy + plotH / (2 * scale);

    return {
        worldLeft, worldRight, worldBottom, worldTop,
        toX: x => PAD + (x - worldLeft) * scale,
        toY: y => FIELD_H - PAD - (y - worldBottom) * scale
    };
}

function drawSpaceBackdrop(bounds, step, fieldBounds) {
    const bgGroup = el("g", { "aria-hidden": "true" });
    for (const s of STARS) {
        bgGroup.append(el("circle", { cx: s.x, cy: s.y, r: s.r, fill: "#dbe8ff", opacity: s.o }));
    }

    const startX = Math.ceil(bounds.worldLeft / step) * step;
    for (let x = startX; x <= bounds.worldRight + 1e-9; x += step) {
        const sx = bounds.toX(x);
        const isOrigin = Math.abs(x) < 1e-6;
        bgGroup.append(el("line", {
            x1: sx, y1: 14, x2: sx, y2: FIELD_H - 26,
            stroke: isOrigin ? "#3b5275" : "#182438",
            "stroke-width": isOrigin ? 1.25 : 0.8,
            "stroke-opacity": isOrigin ? 0.75 : 0.55
        }));
        bgGroup.append(el("text", {
            x: sx, y: FIELD_H - 8, "text-anchor": "middle",
            fill: "#93a7c4", "font-size": 12
        }, Number(x.toFixed(2))));
    }

    const startY = Math.ceil(bounds.worldBottom / step) * step;
    for (let y = startY; y <= bounds.worldTop + 1e-9; y += step) {
        const sy = bounds.toY(y);
        const isOrigin = Math.abs(y) < 1e-6;
        bgGroup.append(el("line", {
            x1: 36, y1: sy, x2: FIELD_W - 14, y2: sy,
            stroke: isOrigin ? "#3b5275" : "#182438",
            "stroke-width": isOrigin ? 1.25 : 0.8,
            "stroke-opacity": isOrigin ? 0.75 : 0.55
        }));
        bgGroup.append(el("text", {
            x: 29, y: sy + 4, "text-anchor": "end",
            fill: "#93a7c4", "font-size": 12
        }, Number(y.toFixed(2))));
    }

    when(fieldBounds, () => {
        const x1 = bounds.toX(fieldBounds.minX);
        const x2 = bounds.toX(fieldBounds.maxX);
        const y1 = bounds.toY(fieldBounds.maxY);
        const y2 = bounds.toY(fieldBounds.minY);
        bgGroup.append(el("rect", {
            x: x1, y: y1,
            width: Math.max(0, x2 - x1),
            height: Math.max(0, y2 - y1),
            fill: "none", stroke: "#ff8a7a", "stroke-opacity": 0.45,
            "stroke-width": 1.5, "stroke-dasharray": "6 4"
        }));
    });

    return bgGroup;
}

function renderField(currentState) {
    const title = field.querySelector("title");
    field.replaceChildren(title);
    when(currentState?.ships?.length, () => renderFieldContents(currentState));
}

function renderFieldContents(currentState) {
    const bounds = computeBounds(currentState);
    const step = niceStep(Math.max(bounds.worldRight - bounds.worldLeft, bounds.worldTop - bounds.worldBottom));

    const defs = el("defs");
    const marker = el("marker", {
        id: "vel-arrow", markerWidth: 7, markerHeight: 7, refX: 5.5, refY: 3.5, orient: "auto"
    });
    marker.append(el("path", { d: "M0,0.5 L6.5,3.5 L0,6.5 z", fill: "#58b4ff" }));
    defs.append(marker);
    field.append(defs, drawSpaceBackdrop(bounds, step, currentState.rules?.fieldBounds));

    const trailGroup = el("g", { "aria-hidden": "true" });
    const shipGroup = el("g");

    for (const ship of currentState.ships) {
        const x = ship.position[0] ?? 0;
        const y = ship.position[1] ?? 0;
        const vx = ship.velocity[0] ?? 0;
        const vy = ship.velocity[1] ?? 0;
        const sx = bounds.toX(x);
        const sy = bounds.toY(y);
        const tx = bounds.toX(x + vx);
        const ty = bounds.toY(y + vy);
        const deg = shipAngleDegrees(ship);
        const health = ship.health ?? 100;
        const maxHealth = ship.maxHealth ?? 100;
        const alive = health > 0;
        const burnFuel = currentState.rules?.burnFuel ?? true;
        const lowFuel = burnFuel && ship.fuelLevel < ship.fuelConsumption;
        const selected = ship.id === ships.value;
        const isPrimary = ship.id === "ship-1";
        const shipColor = !alive ? "#64748b" : (lowFuel ? "#ff8a7a" : (isPrimary ? "#f3a83b" : "#67d4ff"));

        const key = `${currentState.serverId}:${currentState.gameId}:${ship.id}`;
        const points = (trails.get(key) ?? [])
            .map(([px, py]) => `${bounds.toX(px).toFixed(1)},${bounds.toY(py).toFixed(1)}`)
            .join(" ");
        when(points, () => trailGroup.append(el("polyline", {
            points, fill: "none", stroke: isPrimary ? "#5ce0b8" : "#67d4ff",
            "stroke-opacity": 0.4, "stroke-width": 2, "stroke-dasharray": "4 4"
        })));

        when(alive && (vx !== 0 || vy !== 0), () => shipGroup.append(el("line", {
            x1: sx, y1: sy, x2: tx, y2: ty,
            stroke: "#58b4ff", "stroke-width": 1.8, "stroke-opacity": 0.85,
            "stroke-dasharray": "4 3", "marker-end": "url(#vel-arrow)"
        })));

        const selectShip = () => {
            ships.value = ship.id;
            render();
        };

        const markerGroup = el("g", {
            class: "ship-hit",
            role: "button",
            tabindex: 0,
            "aria-pressed": selected ? "true" : "false",
            "aria-label": `Корабль ${ship.id}, позиция [${x}, ${y}], здоровье ${health}/${maxHealth}`,
            opacity: alive ? "1" : "0.45",
            transform: `translate(${sx.toFixed(1)}, ${sy.toFixed(1)})`
        });
        markerGroup.onclick = selectShip;
        markerGroup.onkeydown = event => {
            when(event.key === "Enter" || event.key === " ", () => {
                event.preventDefault();
                selectShip();
            });
        };

        when(selected, () => markerGroup.append(el("circle", {
            r: 24, fill: "none", stroke: shipColor, "stroke-opacity": 0.65,
            "stroke-width": 1.5, "stroke-dasharray": "4 3"
        })));

        const hull = el("g", { transform: `rotate(${(-deg).toFixed(1)})` });
        when(alive && !lowFuel, () => hull.append(el("polygon", {
            points: "-11,-4 -22,0 -11,4",
            fill: isPrimary ? "#ffd990" : "#bae6fd", opacity: 0.9
        })));
        hull.append(el("polygon", {
            points: "18,0 -11,-10 -6,0 -11,10",
            fill: shipColor, stroke: "#070b12", "stroke-width": 1.5
        }));
        hull.append(el("polygon", {
            points: "8,0 -2,-4 -2,4",
            fill: "#0b111c", opacity: 0.85
        }));
        markerGroup.append(hull);

        const hpRatio = Math.max(0, Math.min(1, health / Math.max(maxHealth, 1)));
        const hpBarY = vy > 0 ? 28 : -34;
        markerGroup.append(el("rect", {
            x: -18, y: hpBarY, width: 36, height: 4, rx: 2,
            fill: "#101826", stroke: "#233046", "stroke-width": 0.8
        }));
        when(hpRatio > 0, () => markerGroup.append(el("rect", {
            x: -18, y: hpBarY, width: (36 * hpRatio).toFixed(1), height: 4, rx: 2,
            fill: hpRatio <= 0.3 ? "#ff8a7a" : "#5ce0b8"
        })));

        const baseLabelY = vy > 0 ? 44 : -40;
        const labelY = sy + baseLabelY > FIELD_H - 30
            ? -40
            : (sy + baseLabelY < 22 ? 44 : baseLabelY);
        markerGroup.append(el("text", {
            x: 0, y: labelY, "text-anchor": "middle",
            fill: "#eef3fa", stroke: "#070b12", "stroke-width": 4, "paint-order": "stroke",
            "stroke-linejoin": "round", "font-size": 12.5, "font-weight": 600
        }, `${ship.id} [${x}, ${y}]`));

        shipGroup.append(markerGroup);
    }

    const shot = currentState.lastShot;
    const shotAge = shot ? Date.now() - Date.parse(shot.firedAt) : NaN;
    when(shot && shot.from?.length >= 2 && shot.to?.length >= 2 && (Number.isNaN(shotAge) || shotAge < 2500), () => {
        const x1 = bounds.toX(shot.from[0]);
        const y1 = bounds.toY(shot.from[1]);
        const x2 = bounds.toX(shot.to[0]);
        const y2 = bounds.toY(shot.to[1]);
        shipGroup.append(el("line", {
            x1, y1, x2, y2,
            stroke: shot.hitShipId ? "#ff8a7a" : "#ffd166",
            "stroke-width": 2.4, "stroke-linecap": "round"
        }));
        when(shot.hitShipId, () => shipGroup.append(el("circle", {
            cx: x2, cy: y2, r: 12, fill: "rgba(255, 138, 122, 0.28)",
            stroke: "#ff8a7a", "stroke-width": 1.8
        })));
    });

    when(currentState.collision?.position?.length >= 2, () => {
        const cx = bounds.toX(currentState.collision.position[0]);
        const cy = bounds.toY(currentState.collision.position[1]);
        shipGroup.append(el("circle", {
            cx, cy, r: 28, fill: "rgba(255, 138, 122, 0.14)", stroke: "#ff8a7a", "stroke-width": 2
        }));
    });

    field.append(trailGroup, shipGroup);
}

function renderHud(currentState, ship) {
    ship ? renderHudShip(currentState, ship) : hudEl.replaceChildren();
}

function renderHudShip(currentState, ship) {
    const deg = shipAngleDegrees(ship);
    const health = ship.health ?? 100;
    const maxHealth = ship.maxHealth ?? 100;
    const lowHp = health <= Math.round(maxHealth * 0.3);
    const burnFuel = currentState.rules?.burnFuel ?? true;
    const lowFuel = burnFuel && ship.fuelLevel < ship.fuelConsumption;
    const key = `${currentState.serverId}:${currentState.gameId}:${ship.id}`;
    const maxFuel = fuelPeaks.get(key) ?? Math.max(ship.fuelLevel, 1);

    const makeItem = (label, value) => {
        const span = document.createElement("span");
        span.className = "hud-item";
        const strong = document.createElement("strong");
        strong.textContent = value;
        span.append(`${label}:`, " ", strong);
        return span;
    };

    const hpWrap = document.createElement("span");
    hpWrap.className = "hud-item";
    const hpBar = document.createElement("progress");
    hpBar.className = lowHp ? "hp low" : "hp";
    hpBar.max = maxHealth;
    hpBar.value = health;
    const hpVal = document.createElement("strong");
    hpVal.textContent = `${health}/${maxHealth}`;
    hpWrap.append("Здоровье:", " ", hpBar, " ", hpVal);

    const fuelWrap = document.createElement("span");
    fuelWrap.className = "hud-item";
    const bar = document.createElement("progress");
    bar.max = maxFuel;
    bar.value = ship.fuelLevel;
    when(lowFuel, () => bar.classList.add("low"));
    const fuelVal = document.createElement("strong");
    fuelVal.textContent = burnFuel ? String(ship.fuelLevel) : `${ship.fuelLevel} (без трат)`;
    fuelWrap.append("Топливо:", " ", bar, " ", fuelVal);
    when(lowFuel, () => {
        const warn = document.createElement("span");
        warn.className = "low-fuel-note";
        warn.textContent = "(не хватает)";
        fuelWrap.append(" ", warn);
    });

    hudEl.replaceChildren(
        hpWrap,
        makeItem("Позиция", `[${ship.position.join(", ")}]`),
        makeItem("Скорость", `[${ship.velocity.join(", ")}]`),
        makeItem("Курс", `${deg.toFixed(0)}°`),
        fuelWrap
    );
}

function buildDynamicCommandControls(commands) {
    const signature = JSON.stringify(commands ?? {});
    when(signature !== renderedCommandsSignature, () => {
        renderedCommandsSignature = signature;
        commandActionsEl.replaceChildren();
        commandParamsEl.replaceChildren();
        paramInputs.clear();
        when(commands, () => populateCommandButtonsAndParams(commands));
    });
}

function populateCommandButtonsAndParams(commands) {
    const paramSpecs = new Map();
    for (const name of Object.keys(commands)) {
        const btn = document.createElement("button");
        btn.type = name === "Move" ? "submit" : "button";
        btn.className = name === "Move" ? "primary" : (name === "Fire" ? "danger" : "secondary");
        btn.dataset.cmd = name;
        btn.textContent = commandLabel(name);
        btn.onclick = event => when(name !== "Move", () => {
            event.preventDefault();
            handleCommandTrigger(name);
        });
        commandActionsEl.append(btn);

        const args = commands[name]?.arguments ?? {};
        for (const [argName, spec] of Object.entries(args)) {
            when(argName !== "objectId" && spec.type === "int" && !paramSpecs.has(argName),
                () => paramSpecs.set(argName, spec));
        }
    }

    for (const [argName, spec] of paramSpecs) {
        const label = document.createElement("label");
        label.className = "field-label";
        const input = document.createElement("input");
        input.type = "number";
        when(spec.min != null, () => { input.min = String(spec.min); });
        when(spec.max != null, () => { input.max = String(spec.max); });
        input.value = String(spec.default ?? (argName === "degrees" ? 45 : 1));
        label.append(PARAM_LABELS[argName] || argName, input);
        commandParamsEl.append(label);
        paramInputs.set(argName, input);
    }
}

function formatDslFromRules(rules) {
    return !rules ? "" : [
        `rule burn_fuel = ${(rules.burnFuel ?? true) ? "on" : "off"}`,
        `rule follow_heading = ${rules.followHeading ? "on" : "off"}`,
        `rule check_collisions = ${rules.checkCollisions ? "on" : "off"}`,
        rules.fieldBounds
            ? `rule field_bounds = [${rules.fieldBounds.minX}..${rules.fieldBounds.maxX}, ${rules.fieldBounds.minY}..${rules.fieldBounds.maxY}]`
            : "rule field_bounds = off",
        rules.maxStep != null ? `rule max_step = ${rules.maxStep}` : "rule max_step = off",
        `allow [${rules.allowedCommands?.length ? rules.allowedCommands.join(", ") : "*"}]`,
        `when collision -> ${rules.collisionDamage > 0 ? `damage ${rules.collisionDamage}` : "warn"}`
    ].join("\n");
}

function setDslValidationState(valid, message, pendingCheck = false) {
    dslIsValid = valid;
    dslPending = pendingCheck;
    ruleDslInput.setAttribute("aria-invalid", valid ? "false" : "true");
    dslStatusEl.dataset.valid = valid ? "true" : "false";
    dslStatusEl.textContent = message;
    modeStartBtn.disabled = !valid || pendingCheck;
}

function buildRuleCommandCheckboxes(allCommands) {
    const names = Object.keys(allCommands ?? state?.commands ?? {});
    const signature = JSON.stringify(names);
    when(signature !== renderedRuleCommandsSignature, () => {
        renderedRuleCommandsSignature = signature;
        ruleAllowedCommandsEl.replaceChildren();
        for (const name of names) {
            const label = document.createElement("label");
            label.className = "check-option";
            const input = document.createElement("input");
            input.type = "checkbox";
            input.name = "allowedCommand";
            input.value = name;
            input.checked = true;
            input.onchange = syncControlsToDsl;
            label.append(input, commandLabel(name));
            ruleAllowedCommandsEl.append(label);
        }
    });
}

function populateDialogFromRules(rules) {
    when(rules, () => {
        ruleBurnFuel.checked = Boolean(rules.burnFuel ?? true);
        ruleFollowHeading.checked = Boolean(rules.followHeading);
        ruleCheckCollisions.checked = Boolean(rules.checkCollisions);
        ruleHasBounds.checked = Boolean(rules.fieldBounds);
        when(rules.fieldBounds, () => {
            ruleMinX.value = String(rules.fieldBounds.minX);
            ruleMaxX.value = String(rules.fieldBounds.maxX);
            ruleMinY.value = String(rules.fieldBounds.minY);
            ruleMaxY.value = String(rules.fieldBounds.maxY);
        });
        syncBoundsInputs();
        ruleMaxStep.value = rules.maxStep != null ? String(rules.maxStep) : "15";
        ruleCollisionDamage.value = rules.collisionDamage != null ? String(rules.collisionDamage) : "0";
        syncCollisionDamageInput();

        const allowedSet = rules.allowedCommands?.length && !rules.allowedCommands.includes("*")
            ? new Set(rules.allowedCommands)
            : null;
        for (const checkbox of ruleAllowedCommandsEl.querySelectorAll('input[name="allowedCommand"]')) {
            checkbox.checked = !allowedSet || allowedSet.has(checkbox.value);
        }
    });
}

function syncBoundsInputs() {
    const enabled = ruleHasBounds.checked;
    ruleMinX.disabled = !enabled;
    ruleMaxX.disabled = !enabled;
    ruleMinY.disabled = !enabled;
    ruleMaxY.disabled = !enabled;
}

function syncCollisionDamageInput() {
    const enabled = ruleCheckCollisions.checked;
    ruleCollisionDamage.disabled = !enabled;
    when(!enabled, () => { ruleCollisionDamage.value = "0"; });
}

function readRulesFromDialog() {
    const allowedCommands = [...ruleAllowedCommandsEl.querySelectorAll('input[name="allowedCommand"]:checked')]
        .map(el => el.value);
    const minX = Number.parseInt(ruleMinX.value, 10) || -40;
    const maxX = Number.parseInt(ruleMaxX.value, 10) || 40;
    const minY = Number.parseInt(ruleMinY.value, 10) || -25;
    const maxY = Number.parseInt(ruleMaxY.value, 10) || 25;
    const maxStepParsed = Number.parseInt(ruleMaxStep.value, 10);
    const collisionDmgParsed = Number.parseInt(ruleCollisionDamage.value, 10);

    return {
        burnFuel: ruleBurnFuel.checked,
        followHeading: ruleFollowHeading.checked,
        checkCollisions: ruleCheckCollisions.checked,
        fieldBounds: ruleHasBounds.checked
            ? { minX, maxX, minY, maxY }
            : null,
        maxStep: Number.isFinite(maxStepParsed) && maxStepParsed > 0 ? maxStepParsed : null,
        allowedCommands,
        collisionDamage: ruleCheckCollisions.checked && Number.isFinite(collisionDmgParsed) && collisionDmgParsed > 0
            ? collisionDmgParsed
            : null
    };
}

async function validateDslOnServer(dslText, { applyCanonical = false } = {}) {
    await when(state, async () => {
        const empty = !dslText || !dslText.trim();
        await (empty
            ? Promise.resolve(setDslValidationState(false, "Строка 1: DSL пуст. Задайте правила игры."))
            : submitDslValidationRequest(dslText, applyCanonical));
    });
}

async function submitDslValidationRequest(dslText, applyCanonical) {
    const seq = ++dslValidationSeq;
    setDslValidationState(false, "Проверка DSL на сервере...", true);
    try {
        const response = await submitAction(`/games/${encodeURIComponent(state.gameId)}/rules/validate`, {
            method: "POST",
            headers: { "Content-Type": "application/json" },
            body: JSON.stringify({ dsl: dslText })
        });
        await when(seq === dslValidationSeq, () => applyDslHttpResponse(response, seq, applyCanonical));
    } catch {
        when(seq === dslValidationSeq, () =>
            setDslValidationState(false, "Нет ответа от сервера для проверки DSL."));
    }
}

async function applyDslHttpResponse(response, seq, applyCanonical) {
    await (response.ok
        ? applyDslJsonResult(await response.json(), seq, applyCanonical)
        : Promise.resolve(setDslValidationState(false, response.status === 404
            ? "Сервер работает на старой сборке (нет /rules/validate). Перезапусти SpaceBattle.Server."
            : `Сервер отклонил проверку DSL (HTTP ${response.status}).`)));
}

function applyDslJsonResult(result, seq, applyCanonical) {
    when(seq === dslValidationSeq, () => {
        const summary = (result.errors || []).map(err => `Строка ${err.line}: ${err.message}`).join(" | ");
        result.valid
            ? (when(result.rules, () => populateDialogFromRules(result.rules)),
                when(applyCanonical && result.canonicalDsl, () => { ruleDslInput.value = result.canonicalDsl; }),
                setDslValidationState(true, "DSL проверен сервером — можно начинать игру"))
            : setDslValidationState(false, summary || "Некорректный DSL правил.");
    });
}

function syncControlsToDsl() {
    syncBoundsInputs();
    syncCollisionDamageInput();
    const rules = readRulesFromDialog();
    ruleDslInput.value = formatDslFromRules(rules);
    clearTimeout(dslValidationTimer);
    validateDslOnServer(ruleDslInput.value);
}

function buildCommandArguments(commandName) {
    const args = { objectId: ships.value };
    const specMap = state?.commands?.[commandName]?.arguments ?? {};
    for (const [argName, spec] of Object.entries(specMap)) {
        when(argName !== "objectId" && spec.type === "int", () => {
            const input = paramInputs.get(argName);
            const parsed = input ? Number.parseInt(input.value, 10) : NaN;
            const resolved = !Number.isNaN(parsed) ? parsed : spec.default;
            when(resolved != null, () => { args[argName] = resolved; });
        });
    }
    return args;
}

function formatStepSummary(step) {
    const extras = Object.entries(step.arguments)
        .filter(([k]) => k !== "objectId")
        .map(([, v]) => String(v));
    const suffix = extras.length > 0 ? ` (${extras.join(", ")})` : "";
    return `${commandLabel(step.command)}${suffix} · ${step.arguments.objectId}`;
}

function renderProgramQueue(enabled) {
    const isProgrammed = state?.mode?.name === "programmed";
    programPanel.hidden = !isProgrammed;
    when(isProgrammed, () => renderProgramQueueItems(enabled));
}

function renderProgramQueueItems(enabled) {
    const running = Boolean(state?.mode?.programRunning);
    programEmptyEl.hidden = programmedQueue.length > 0;
    runProgramBtn.disabled = !enabled || running || programmedQueue.length === 0;
    clearProgramBtn.disabled = running || programmedQueue.length === 0;

    programListEl.replaceChildren(...programmedQueue.map((step, index) => {
        const li = document.createElement("li");
        li.className = "program-item";
        const text = document.createElement("span");
        text.textContent = `${index + 1}. ${formatStepSummary(step)}`;
        const remove = document.createElement("button");
        remove.type = "button";
        remove.className = "secondary compact";
        remove.textContent = "×";
        remove.ariaLabel = `Удалить шаг ${index + 1}`;
        remove.disabled = running;
        remove.onclick = () => {
            programmedQueue.splice(index, 1);
            render();
        };
        li.append(text, remove);
        return li;
    }));
}

function renderModeIndicator() {
    const mode = state?.mode;
    const isFinished = mode?.name === "finished" || Boolean(state?.outcome);
    modeLabelEl.textContent = !mode
        ? ""
        : isFinished
            ? "Игра окончена"
            : `${mode.name === "programmed" ? "Программа" : "Реал-тайм"} · ${mode.opponent === "bot" ? "бот" : "ручной"}`;
}

function render() {
    const ship = state?.ships.find(s => s.id === ships.value);
    const finished = Boolean(state?.outcome) || state?.mode?.name === "finished";
    const shipAlive = (ship?.health ?? 100) > 0;
    const admin = role === "admin";
    const canPlay = role === "player" || admin;
    const enabled = Boolean(canPlay && !finished && shipAlive && !transferring && channel && ship && state.accepting && state.gameId === games.value);
    commandActionsEl.parentElement.hidden = !canPlay;
    modeButton.hidden = exitButton.hidden = playAgainBtn.hidden = !admin;

    buildDynamicCommandControls(state?.commands);
    buildRuleCommandCheckboxes(state?.allCommands ?? state?.commands);
    renderModeIndicator();
    updateCollisionBanner(state);
    updateOutcomeBanner(state);

    for (const btn of commandActionsEl.querySelectorAll("button")) {
        btn.disabled = !enabled || (state?.mode?.name === "programmed" && Boolean(state?.mode?.programRunning));
    }
    for (const input of paramInputs.values()) {
        input.disabled = !enabled;
    }

    const resolving = Boolean(Object.hasOwn(exportsInProgress, games.value));
    const remote = state && state.serverId !== connectedServer;
    owner.hidden = !remote;
    owner.textContent = remote ? `Игра на ${state.serverId} · через ${connectedServer}` : "";
    migration.hidden = !admin || !target.value || Boolean(remote);
    when(!transferring, () => { transfer.textContent = resolving ? "Сверить перенос" : "Перенести игру"; });
    when(state?.exportTarget, () => { target.value = state.exportTarget; });
    const canTransfer = !finished && !state?.mode?.programRunning && channel && ship && state.accepting && state.gameId === games.value;
    transfer.disabled = !admin || transferring || (!resolving && (!canTransfer || !target.value || pending.size > 0));
    games.disabled = transferring;
    target.disabled = transferring || resolving;
    modeButton.disabled = !admin || !state || transferring || resolving;
    exitButton.disabled = modeButton.disabled || finished;

    canPlay ? renderProgramQueue(enabled) : (programPanel.hidden = true);
    renderField(state);
    renderHud(state, ship);

    when(admin && !initialDialogShown && state?.rules && !$("#role-dialog").open, () => {
        initialDialogShown = true;
        when(!finished, openSetupDialog);
    });
}

function openSetupDialog() {
    buildRuleCommandCheckboxes(state?.allCommands ?? state?.commands);
    const initialRules = state?.rules ?? state?.defaultRules;
    populateDialogFromRules(initialRules);
    ruleDslInput.value = state?.rulesDsl || formatDslFromRules(initialRules);
    const currentMode = state?.mode?.name === "programmed" ? "programmed" : "realtime";
    const currentOpp = state?.mode?.opponent || "bot";
    const modeInput = modeForm.querySelector(`input[name="mode"][value="${currentMode}"]`);
    const oppInput = modeForm.querySelector(`input[name="opponent"][value="${currentOpp}"]`);
    when(modeInput, () => { modeInput.checked = true; });
    when(oppInput, () => { oppInput.checked = true; });
    modeDialog.showModal();
    validateDslOnServer(ruleDslInput.value);
}

function handleCommandTrigger(commandName) {
    when(state && !moveDisabled(commandName), () => {
        const args = buildCommandArguments(commandName);
        state.mode?.name === "programmed"
            ? (programmedQueue.push({ command: commandName, arguments: args }), render())
            : sendCommand(commandName, args);
    });
}

function moveDisabled(commandName) {
    const btn = commandActionsEl.querySelector(`button[data-cmd="${CSS.escape(commandName)}"]`);
    return !btn || btn.disabled;
}

const WS_HANDLERS = {
    ready: data => {
        channel = data.resultChannelId;
        wsConnected = true;
        updateErrorBanner();
        render();
    },
    commandResult: data => {
        const label = commandLabel(pending.get(data.commandId));
        pending.delete(data.commandId);
        const ok = data.status === "succeeded";
        upsertLog(data.commandId, `${label} · ${ok ? "выполнено" : data.error?.message || "ошибка"}`, ok ? "good" : "bad");
        render();
    }
};

function connect() {
    const url = new URL("/ws/results", location.href);
    url.protocol = location.protocol === "https:" ? "wss:" : "ws:";
    const socket = new WebSocket(url, "spacebattle.results.v1");
    socket.onmessage = event => {
        const data = JSON.parse(event.data);
        WS_HANDLERS[data.type]?.(data);
    };
    socket.onclose = () => {
        channel = null;
        wsConnected = false;
        updateErrorBanner();
        for (const [id, cmd] of pending) {
            upsertLog(id, `${commandLabel(cmd)} · связь прервана`, "bad");
        }
        pending.clear();
        render();
        setTimeout(connect, 2000);
    };
}

function options(select, ids) {
    when(JSON.stringify([...select.options].map(o => o.value)) !== JSON.stringify(ids), () => {
        const previous = select.value;
        select.replaceChildren(...ids.map(id => new Option(id, id)));
        when(ids.includes(previous), () => { select.value = previous; });
    });
}

async function get(path) {
    const response = await fetch(path, { cache: "no-store", signal: AbortSignal.timeout(4000) });
    when(!response.ok, () => { throw new Error(String(response.status)); });
    return response.json();
}

async function refresh() {
    try {
        const [load, list, waiting] = await Promise.all([
            get("/workers"), get("/games?includeProxies=true"), role === "admin" && target.value ? get("/monitor/pending").catch(() => ({})) : {}
        ]);
        connectedServer = load.serverId;
        exportsInProgress = waiting;
        const ids = list.map(g => g.gameId);
        const local = list.filter(g => !g.proxied).map(g => g.gameId);
        const incoming = knownGames && local.find(id => !knownGames.has(id));
        knownGames = new Set(local);
        options(games, ids);
        when(incoming && !transferring, () => {
            when(!state || state.gameId === incoming, () => { games.value = incoming; });
            upsertLog(`incoming:${incoming}`, `Игра ${incoming} прибыла на ${load.serverId}`, "good");
        });
        when(requestedGame && list.some(g => g.gameId === requestedGame), () => {
            games.value = requestedGame;
            requestedGame = null;
        });
        await (games.value ? refreshSelectedGame() : Promise.resolve((state = null, options(ships, []))));
        httpOk = true;
    } catch {
        state = null;
        httpOk = false;
    } finally {
        updateErrorBanner();
        render();
        setTimeout(refresh, 750);
    }
}

async function refreshSelectedGame() {
    const game = await get("/games/" + encodeURIComponent(games.value) + "/state");
    when(game.gameId === games.value, () => {
        state = game;
        recordTrailAndFuel(state);
        options(ships, game.ships.map(s => s.id));
    });
}

async function sendCommand(command, argsOverride = null) {
    await when(state && !moveDisabled(command), async () => {
        // LAN clients over plain HTTP may lack randomUUID. The server accepts opaque IDs.
        const commandId = crypto.randomUUID?.() ??
            Array.from(crypto.getRandomValues(new Uint8Array(16)), byte => byte.toString(16).padStart(2, "0")).join("");
        const { gameId, generation } = state;
        const label = commandLabel(command);
        const args = argsOverride || buildCommandArguments(command);
        pending.set(commandId, command);
        render();
        try {
            const response = await submitAction("/commands", {
                method: "POST", headers: { "Content-Type": "application/json" },
                body: JSON.stringify({ gameId, generation, commandId, resultChannelId: channel,
                    command, arguments: args })
            });
            const result = await response.json();
            !result.accepted
                ? (pending.delete(commandId), upsertLog(commandId, `${label} · ${result.reason || "отклонено"}`, "bad"))
                : when(pending.has(commandId), () => upsertLog(commandId, `${label} · отправлено`, ""));
        } catch {
            pending.delete(commandId);
            upsertLog(commandId, `${label} · нет ответа`, "bad");
        } finally {
            render();
        }
    });
}

async function runProgram() {
    await when(state && programmedQueue.length > 0, async () => {
        const { gameId, generation } = state;
        const steps = programmedQueue.map(step => ({ command: step.command, arguments: step.arguments }));
        try {
            const response = await submitAction(`/games/${encodeURIComponent(gameId)}/program`, {
                method: "POST",
                headers: { "Content-Type": "application/json" },
                body: JSON.stringify({ generation, steps, resultChannelId: channel })
            });
            const result = await response.json();
            !result.accepted
                ? upsertLog(`prog-err:${Date.now()}`, result.reason || "Ошибка запуска программы", "bad")
                : acceptProgramSteps(result.commandIds || [], steps);
        } catch {
            upsertLog(`prog-err:${Date.now()}`, "Не удалось отправить программу", "bad");
        }
    });
}

function acceptProgramSteps(commandIds, steps) {
    commandIds.forEach((id, idx) => {
        // A fast first step can arrive over WebSocket before the HTTP admission.
        when(!rowsById.has(id), () => {
            pending.set(id, steps[idx].command);
            upsertLog(id, `${commandLabel(steps[idx].command)} · в программе`, "");
        });
    });
    programmedQueue.length = 0;
    render();
}

async function startGame(mode, opponent, rules, rulesDsl = null) {
    return state ? await executeStartGame(mode, opponent, rules, rulesDsl) : false;
}

async function executeStartGame(mode, opponent, rules, rulesDsl) {
    try {
        const response = await submitAction(`/games/${encodeURIComponent(state.gameId)}/start`, {
            method: "POST",
            headers: { "Content-Type": "application/json" },
            body: JSON.stringify({ mode, opponent, rules, rulesDsl })
        });
        return await (response.ok ? applyStartedGame(await response.json(), rules, rulesDsl) : failStartGame(response));
    } catch {
        upsertLog(`start-err:${Date.now()}`, "Сервер не ответил при запуске игры", "bad");
        return false;
    }
}

async function failStartGame(response) {
    const err = await response.json().catch(() => ({}));
    const reason = err.reason || "Не удалось применить правила";
    setDslValidationState(false, reason);
    upsertLog(`start-err:${Date.now()}`, reason, "bad");
    return false;
}

function applyStartedGame(nextMode, rules, rulesDsl) {
    for (const key of [...trails.keys()]) {
        when(key.includes(`:${state.gameId}:`), () => trails.delete(key));
    }
    programmedQueue.length = 0;
    renderedCommandsSignature = "";
    state.mode = nextMode;
    when(rules, () => { state.rules = rules; });
    when(rulesDsl, () => { state.rulesDsl = rulesDsl; });
    state.outcome = null;
    state.collision = null;
    const modeTitle = nextMode.name === "programmed" ? "Запланированные ходы" : "Реал-тайм";
    const rivalTitle = nextMode.opponent === "bot" ? "бот" : "второй игрок";
    upsertLog(`start:${Date.now()}`, `Старт: ${modeTitle} (${rivalTitle})`, "good");
    render();
    return true;
}

async function exitGame() {
    await when(state, async () => {
        try {
            const response = await submitAction(`/games/${encodeURIComponent(state.gameId)}/exit`, { method: "POST" });
            await when(response.ok, async () => {
                state.outcome = await response.json();
                state.mode = { name: "finished", opponent: "manual", programRunning: false };
                programmedQueue.length = 0;
                upsertLog(`exit:${Date.now()}`, "Выход из игры", "bad");
                render();
            });
        } catch {
            upsertLog(`exit-err:${Date.now()}`, "Не удалось выйти из игры", "bad");
        }
    });
}

games.onchange = () => {
    state = null;
    programmedQueue.length = 0;
    renderedCommandsSignature = "";
    renderedRuleCommandsSignature = "";
    render();
};
ships.onchange = render;

$("#command-form").onsubmit = event => {
    event.preventDefault();
    when(state?.commands?.Move, () => handleCommandTrigger("Move"));
};

modeButton.onclick = openSetupDialog;
playAgainBtn.onclick = openSetupDialog;
exitButton.onclick = exitGame;
for (const control of [ruleBurnFuel, ruleFollowHeading, ruleCheckCollisions, ruleHasBounds,
    ruleMinX, ruleMaxX, ruleMinY, ruleMaxY, ruleMaxStep, ruleCollisionDamage]) {
    control.onchange = syncControlsToDsl;
}
ruleDslInput.oninput = () => {
    clearTimeout(dslValidationTimer);
    ruleDslInput.value.trim()
        ? (setDslValidationState(false, "Проверка DSL...", true),
            dslValidationTimer = setTimeout(() => validateDslOnServer(ruleDslInput.value), 180))
        : setDslValidationState(false, "Строка 1: DSL пуст. Задайте правила игры.");
};
dslFormatBtn.onclick = () => validateDslOnServer(ruleDslInput.value, { applyCanonical: true });
for (const btn of dslPresetButtons) {
    btn.onclick = () => {
        const allCmds = Object.keys(state?.allCommands ?? state?.commands ?? {});
        const base = state?.defaultRules ?? readRulesFromDialog();
        const presets = {
            standard: state?.defaultRulesDsl || formatDslFromRules({ ...base, allowedCommands: allCmds }),
            arcade: formatDslFromRules({
                ...base,
                burnFuel: false,
                followHeading: true,
                checkCollisions: false,
                fieldBounds: null,
                maxStep: 25,
                allowedCommands: allCmds,
                collisionDamage: null
            }),
            hardcore: formatDslFromRules({
                ...base,
                burnFuel: true,
                followHeading: true,
                checkCollisions: true,
                fieldBounds: { minX: -25, maxX: 25, minY: -15, maxY: 15 },
                maxStep: 10,
                allowedCommands: allCmds,
                collisionDamage: 25
            })
        };
        const chosen = presets[btn.dataset.dslPreset];
        when(chosen, () => {
            ruleDslInput.value = chosen;
            validateDslOnServer(chosen);
        });
    };
}
resetRulesBtn.onclick = () => {
    populateDialogFromRules(state?.defaultRules);
    ruleDslInput.value = state?.defaultRulesDsl || formatDslFromRules(state?.defaultRules);
    validateDslOnServer(ruleDslInput.value);
};
modeCancelBtn.onclick = () => modeDialog.close();

modeForm.onsubmit = async event => {
    event.preventDefault();
    await when(dslIsValid && !dslPending, async () => {
        const formData = new FormData(modeForm);
        const mode = String(formData.get("mode") || "realtime");
        const opponent = String(formData.get("opponent") || "bot");
        const started = await startGame(mode, opponent, null, ruleDslInput.value);
        when(started, () => modeDialog.close());
    });
};

runProgramBtn.onclick = runProgram;
clearProgramBtn.onclick = () => {
    programmedQueue.length = 0;
    render();
};

async function loadPeers() {
    const response = await fetch("/monitor/peers");
    await when(response.status !== 404, async () => {
        when(!response.ok, () => { throw new Error(); });
        peers = await response.json();
        options(target, Object.keys(peers));
        render();
    });
}

async function resolveTransferErrorReason(response) {
    return response.status === 502
        ? await response.text()
        : response.status === 504
            ? "Сервер не ответил вовремя. Проверьте связь между ноутбуками"
            : `Перенос не подтверждён (HTTP ${response.status})`;
}

transfer.onclick = () => when(!transfer.disabled, executeTransferClick);

async function executeTransferClick() {
    const gameId = games.value;
    const operationId = exportsInProgress[gameId];
    const targetServerId = target.value;
    transferring = true;
    transfer.textContent = operationId ? "Сверяем..." : "Переносим...";
    render();
    try {
        const path = operationId ? "/monitor/resolve/" + encodeURIComponent(operationId) : "/monitor/transfer";
        const response = await submitAction(path, {
            method: "POST", headers: { "Content-Type": "application/json" },
            body: JSON.stringify({ gameId, targetServerId })
        });
        await (response.ok
            ? applyTransferResult(await response.json(), gameId)
            : Promise.resolve(upsertLog(`transfer:${gameId}`, await resolveTransferErrorReason(response), "bad")));
    } catch {
        upsertLog(`transfer:${gameId}`, "Ответ о переносе не получен", "bad");
    } finally {
        transferring = false;
        transfer.textContent = "Перенести игру";
        render();
    }
}

function applyTransferResult(result, gameId) {
    result.status !== "Completed"
        ? upsertLog(result.operationId || `transfer:${gameId}`,
            result.status === "Rejected" ? "Игра осталась на этом сервере" : "Проверьте связь и нажмите «Сверить перенос»", "bad")
        : (upsertLog(`transfer:${gameId}`, `Игра ${gameId} перенесена на ${result.targetServerId}`, "good"),
            when(state?.gameId === gameId, () => { state = null; }));
}

const KEY_COMMANDS = {
    Space: "Move",
    KeyW: "Move",
    ArrowUp: "Move",
    KeyR: "Rotate",
    ArrowRight: "Rotate",
    KeyF: "Fire"
};

document.addEventListener("keydown", event => {
    const dialogBlocked = modeDialog.open || $("#role-dialog").open || role === "observer";
    const modifierBlocked = event.defaultPrevented || event.metaKey || event.ctrlKey || event.altKey;
    const tag = event.target?.tagName;
    const targetBlocked = tag === "SELECT" || tag === "INPUT" || tag === "TEXTAREA" || tag === "BUTTON" || Boolean(event.target?.closest?.(".ship-hit"));
    const mappedCommand = KEY_COMMANDS[event.code];
    when(!dialogBlocked && !modifierBlocked && !targetBlocked && mappedCommand, () => {
        event.preventDefault();
        when(state?.commands?.[mappedCommand], () => handleCommandTrigger(mappedCommand));
    });
});

const roleDialog = $("#role-dialog");
$("#role-open").onclick = () => {
    $("#access-error").hidden = true;
    roleDialog.showModal();
    $("#access-code").focus();
};
$("#access-cancel").onclick = () => roleDialog.close();
roleDialog.onclose = () => $("#access-form").reset();
$("#role-logout").onclick = () => setAccess("observer", "");
$("#access-form").onsubmit = async event => {
    event.preventDefault();
    const error = $("#access-error");
    let showError = false;
    try {
        const code = $("#access-code").value.trim();
        const nextRole = await lookupRole(code);
        when(roleDialog.open, () => {
            nextRole !== "observer"
                ? (roleDialog.close(), setAccess(nextRole, code))
                : (error.textContent = "Проверьте код для этого сервера", showError = true);
        });
    } catch {
        error.textContent = "Не удалось проверить код. Проверьте соединение.";
        showError = true;
    }
    when(showError, () => { error.hidden = false; });
};
const savedCode = sessionStorage.getItem("gameCode");
when(savedCode, () => {
    lookupRole(savedCode).then(savedRole => {
        when(sessionStorage.getItem("gameCode") === savedCode,
            () => setAccess(savedRole, savedRole === "observer" ? "" : savedCode));
    }).catch(() => upsertLog("role", "Не удалось восстановить роль", "bad"));
});
loadPeers().catch(() => upsertLog("peers", "Не удалось загрузить список серверов", "bad"));
connect();
refresh();
