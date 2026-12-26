const $ = selector => document.querySelector(selector);
const SVG_NS = "http://www.w3.org/2000/svg";
const FIELD_W = 640;
const FIELD_H = 400;
const PAD = 44;

const games = $("#games");
const ships = $("#ships");
const moveButton = $("#move-btn");
const rotateButton = $("#rotate-btn");
const transfer = $("#transfer");
const target = $("#target");
const migration = $("#migration");
const field = $("#field");
const hudEl = $("#hud");
const errorBanner = $("#connection-error");
const feedEl = $("ol.event-feed");

let channel, state, knownGames;
let peers = {};
let transferring = false;
let requestedGame = new URLSearchParams(location.search).get("game");
let wsConnected = false;
let httpOk = false;
const pending = new Map();
const rowsById = new Map();
const trails = new Map();
const fuelPeaks = new Map();

const STARS = Array.from({ length: 44 }, (_, i) => ({
    x: ((i * 137 + 29) % 620) + 10,
    y: ((i * 89 + 41) % 380) + 10,
    r: (i % 4 === 0) ? 1.4 : 0.85,
    o: 0.14 + (i % 5) * 0.09
}));

function el(tag, attrs = {}, text = null) {
    const node = document.createElementNS(SVG_NS, tag);
    for (const [key, value] of Object.entries(attrs)) node.setAttribute(key, String(value));
    if (text !== null) node.textContent = text;
    return node;
}

function updateErrorBanner() {
    if (!httpOk && !wsConnected) {
        errorBanner.hidden = false;
        errorBanner.textContent = "Нет связи с сервером. Переподключение...";
    } else if (!httpOk) {
        errorBanner.hidden = false;
        errorBanner.textContent = "Сервер не отвечает. Повтор запроса...";
    } else if (!wsConnected) {
        errorBanner.hidden = false;
        errorBanner.textContent = "Канал результатов переподключается...";
    } else {
        errorBanner.hidden = true;
        errorBanner.textContent = "";
    }
}

function upsertLog(id, text, kind = "") {
    let row = rowsById.get(id);
    if (!row) {
        row = document.createElement("li");
        row.className = "event-row";
        const title = document.createElement("span");
        title.className = "event-title";
        const time = document.createElement("time");
        row.append(title, time);
        feedEl.prepend(row);
        rowsById.set(id, row);
        while (feedEl.children.length > 200) {
            const removed = feedEl.lastChild;
            removed.remove();
            for (const [key, val] of rowsById) {
                if (val === removed) {
                    rowsById.delete(key);
                    break;
                }
            }
        }
    }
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
    if (!currentState?.ships) return;
    for (const ship of currentState.ships) {
        const key = `${currentState.serverId}:${currentState.gameId}:${ship.id}`;
        const x = ship.position[0] ?? 0;
        const y = ship.position[1] ?? 0;
        const list = trails.get(key) ?? [];
        const last = list[list.length - 1];
        if (!last || last[0] !== x || last[1] !== y) {
            list.push([x, y]);
            if (list.length > 25) list.shift();
            trails.set(key, list);
        }
        const prevMax = fuelPeaks.get(key) ?? ship.fuelLevel;
        fuelPeaks.set(key, Math.max(prevMax, ship.fuelLevel, ship.fuelConsumption || 1, 1));
    }
}

function niceStep(span, targetTicks = 6) {
    const raw = span / targetTicks;
    const power = 10 ** Math.floor(Math.log10(Math.max(raw, 1e-6)));
    const ratio = raw / power;
    if (ratio <= 1) return power;
    if (ratio <= 2) return 2 * power;
    if (ratio <= 5) return 5 * power;
    return 10 * power;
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
    let minX = Math.min(...xs);
    let maxX = Math.max(...xs);
    let minY = Math.min(...ys);
    let maxY = Math.max(...ys);

    const minSpan = 10;
    if (maxX - minX < minSpan) {
        const midX = (minX + maxX) / 2;
        minX = midX - minSpan / 2;
        maxX = midX + minSpan / 2;
    }
    if (maxY - minY < minSpan) {
        const midY = (minY + maxY) / 2;
        minY = midY - minSpan / 2;
        maxY = midY + minSpan / 2;
    }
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

function drawSpaceBackdrop(bounds, step) {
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
    return bgGroup;
}

function renderField(currentState) {
    const title = field.querySelector("title");
    field.replaceChildren(title);

    if (!currentState || !currentState.ships?.length) {
        return;
    }

    const bounds = computeBounds(currentState);
    const step = niceStep(Math.max(bounds.worldRight - bounds.worldLeft, bounds.worldTop - bounds.worldBottom));

    const defs = el("defs");
    const marker = el("marker", {
        id: "vel-arrow", markerWidth: 7, markerHeight: 7, refX: 5.5, refY: 3.5, orient: "auto"
    });
    marker.append(el("path", { d: "M0,0.5 L6.5,3.5 L0,6.5 z", fill: "#58b4ff" }));
    defs.append(marker);
    field.append(defs, drawSpaceBackdrop(bounds, step));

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
        const lowFuel = ship.fuelLevel < ship.fuelConsumption;
        const selected = ship.id === ships.value;
        const shipColor = lowFuel ? "#ff8a7a" : "#f3a83b";

        const key = `${currentState.serverId}:${currentState.gameId}:${ship.id}`;
        const points = (trails.get(key) ?? [])
            .map(([px, py]) => `${bounds.toX(px).toFixed(1)},${bounds.toY(py).toFixed(1)}`)
            .join(" ");
        if (points) {
            trailGroup.append(el("polyline", {
                points, fill: "none", stroke: "#5ce0b8",
                "stroke-opacity": 0.45, "stroke-width": 2, "stroke-dasharray": "4 4"
            }));
        }

        if (vx !== 0 || vy !== 0) {
            shipGroup.append(el("line", {
                x1: sx, y1: sy, x2: tx, y2: ty,
                stroke: "#58b4ff", "stroke-width": 1.8, "stroke-opacity": 0.85,
                "stroke-dasharray": "4 3", "marker-end": "url(#vel-arrow)"
            }));
        }

        const selectShip = () => {
            ships.value = ship.id;
            render();
        };

        const markerGroup = el("g", {
            class: "ship-hit",
            role: "button",
            tabindex: 0,
            "aria-pressed": selected ? "true" : "false",
            "aria-label": `Корабль ${ship.id}, позиция [${x}, ${y}], курс ${deg.toFixed(0)}°`,
            transform: `translate(${sx.toFixed(1)}, ${sy.toFixed(1)})`
        });
        markerGroup.onclick = selectShip;
        markerGroup.onkeydown = event => {
            if (event.key === "Enter" || event.key === " ") {
                event.preventDefault();
                selectShip();
            }
        };

        if (selected) {
            markerGroup.append(el("circle", {
                r: 24, fill: "none", stroke: shipColor, "stroke-opacity": 0.65,
                "stroke-width": 1.5, "stroke-dasharray": "4 3"
            }));
        }

        const hull = el("g", { transform: `rotate(${(-deg).toFixed(1)})` });
        if (!lowFuel) {
            hull.append(el("polygon", {
                points: "-11,-4 -22,0 -11,4",
                fill: "#ffd990", opacity: 0.9
            }));
        }
        hull.append(el("polygon", {
            points: "18,0 -11,-10 -6,0 -11,10",
            fill: shipColor, stroke: "#070b12", "stroke-width": 1.5
        }));
        hull.append(el("polygon", {
            points: "8,0 -2,-4 -2,4",
            fill: "#0b111c", opacity: 0.85
        }));
        markerGroup.append(hull);

        let labelY = vy > 0 ? 36 : -28;
        if (sy + labelY > FIELD_H - 34) labelY = -28;
        if (sy + labelY < 22) labelY = 36;
        markerGroup.append(el("text", {
            x: 0, y: labelY, "text-anchor": "middle",
            fill: "#eef3fa", stroke: "#070b12", "stroke-width": 4, "paint-order": "stroke",
            "stroke-linejoin": "round", "font-size": 13, "font-weight": 600
        }, `${ship.id} [${x}, ${y}]`));

        shipGroup.append(markerGroup);
    }

    field.append(trailGroup, shipGroup);
}

function renderHud(currentState, ship) {
    if (!ship) {
        hudEl.replaceChildren();
        return;
    }

    const deg = shipAngleDegrees(ship);
    const lowFuel = ship.fuelLevel < ship.fuelConsumption;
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

    const fuelWrap = document.createElement("span");
    fuelWrap.className = "hud-item";
    const bar = document.createElement("progress");
    bar.max = maxFuel;
    bar.value = ship.fuelLevel;
    if (lowFuel) bar.classList.add("low");
    const fuelVal = document.createElement("strong");
    fuelVal.textContent = String(ship.fuelLevel);
    fuelWrap.append("Топливо:", " ", bar, " ", fuelVal);
    if (lowFuel) {
        const warn = document.createElement("span");
        warn.className = "low-fuel-note";
        warn.textContent = "(не хватает)";
        fuelWrap.append(" ", warn);
    }

    hudEl.replaceChildren(
        makeItem("Позиция", `[${ship.position.join(", ")}]`),
        makeItem("Скорость", `[${ship.velocity.join(", ")}]`),
        makeItem("Курс", `${deg.toFixed(0)}°`),
        fuelWrap
    );
}

function render() {
    const ship = state?.ships.find(s => s.id === ships.value);
    const enabled = Boolean(!transferring && channel && ship && state.accepting && state.gameId === games.value);
    transfer.disabled = !enabled || !target.value || pending.size > 0;
    games.disabled = target.disabled = transferring;
    moveButton.disabled = !enabled;
    rotateButton.disabled = !enabled;
    renderField(state);
    renderHud(state, ship);
}

function commandLabel(command) {
    if (command === "Move") return "Полёт";
    if (command === "Rotate") return "Поворот";
    return command || "Команда";
}

function connect() {
    const url = new URL("/ws/results", location.href);
    url.protocol = location.protocol === "https:" ? "wss:" : "ws:";
    const socket = new WebSocket(url, "spacebattle.results.v1");
    socket.onmessage = event => {
        const data = JSON.parse(event.data);
        if (data.type === "ready") {
            channel = data.resultChannelId;
            wsConnected = true;
            updateErrorBanner();
            render();
        } else if (data.type === "commandResult") {
            const label = commandLabel(pending.get(data.commandId));
            pending.delete(data.commandId);
            const ok = data.status === "succeeded";
            upsertLog(data.commandId, `${label} · ${ok ? "выполнено" : data.error?.message || "ошибка"}`, ok ? "good" : "bad");
            render();
        }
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
    if (JSON.stringify([...select.options].map(o => o.value)) === JSON.stringify(ids)) return;
    const previous = select.value;
    select.replaceChildren(...ids.map(id => new Option(id, id)));
    if (ids.includes(previous)) select.value = previous;
}

async function get(path) {
    const response = await fetch(path, { cache: "no-store", signal: AbortSignal.timeout(4000) });
    if (!response.ok) throw new Error(String(response.status));
    return response.json();
}

async function refresh() {
    try {
        const [load, list] = await Promise.all([get("/workers"), get("/games")]);
        const ids = list.map(g => g.gameId);
        const incoming = knownGames && ids.find(id => !knownGames.has(id));
        knownGames = new Set(ids);
        options(games, ids);
        if (incoming && !transferring) {
            games.value = incoming;
            upsertLog(`incoming:${incoming}`, `Игра ${incoming} прибыла на ${load.serverId}`, "good");
        }
        if (requestedGame && list.some(g => g.gameId === requestedGame)) {
            games.value = requestedGame;
            requestedGame = null;
        }
        if (games.value) {
            const game = await get("/games/" + encodeURIComponent(games.value) + "/state");
            if (game.gameId !== games.value) return;
            state = game;
            recordTrailAndFuel(state);
            options(ships, game.ships.map(s => s.id));
        } else {
            state = null;
            options(ships, []);
        }
        httpOk = true;
    } catch {
        state = null;
        httpOk = false;
    } finally {
        updateErrorBanner();
        render();
        setTimeout(refresh, 1000);
    }
}

async function sendCommand(command) {
    if (moveButton.disabled) return;
    const commandId = crypto.randomUUID();
    const { gameId, generation } = state;
    const label = commandLabel(command);
    pending.set(commandId, command);
    render();
    try {
        const response = await fetch("/commands", {
            method: "POST", headers: { "Content-Type": "application/json" },
            body: JSON.stringify({ gameId, generation, commandId, resultChannelId: channel,
                command, arguments: { objectId: ships.value } })
        });
        const result = await response.json();
        if (!result.accepted) {
            pending.delete(commandId);
            upsertLog(commandId, `${label} · ${result.reason || "отклонено"}`, "bad");
        } else if (pending.has(commandId)) {
            upsertLog(commandId, `${label} · отправлено`, "");
        }
    } catch {
        pending.delete(commandId);
        upsertLog(commandId, `${label} · нет ответа`, "bad");
    } finally {
        render();
    }
}

games.onchange = () => { state = null; render(); };
ships.onchange = render;
$("#command-form").onsubmit = event => {
    event.preventDefault();
    sendCommand("Move");
};
rotateButton.onclick = () => sendCommand("Rotate");

async function loadPeers() {
    const response = await fetch("/monitor/peers");
    if (response.status === 404) return;
    if (!response.ok) throw new Error();
    peers = await response.json();
    options(target, Object.keys(peers));
    migration.hidden = !target.value;
    render();
}

transfer.onclick = async () => {
    if (transfer.disabled) return;
    const gameId = state.gameId;
    const targetServerId = target.value;
    transferring = true;
    transfer.textContent = "Переносим...";
    render();
    try {
        const response = await fetch("/monitor/transfer", {
            method: "POST", headers: { "Content-Type": "application/json" },
            body: JSON.stringify({ gameId, targetServerId })
        });
        if (!response.ok) {
            upsertLog(`transfer:${gameId}`, `Перенос не подтверждён (HTTP ${response.status})`, "bad");
            return;
        }
        const result = await response.json();
        if (result.status !== "Completed") {
            upsertLog(result.operationId || `transfer:${gameId}`,
                result.status === "Rejected" ? "Сервер отклонил перенос" : "Статус переноса требует сверки", "bad");
            return;
        }
        if (!peers[targetServerId]) {
            upsertLog(`transfer:${gameId}`, `Игра ${gameId} перенесена на ${targetServerId}`, "good");
            state = null;
            return;
        }
        const destination = new URL("/monitor.html", peers[targetServerId]);
        destination.searchParams.set("game", gameId);
        location.assign(destination);
    } catch {
        upsertLog(`transfer:${gameId}`, "Ответ о переносе не получен", "bad");
    } finally {
        transferring = false;
        transfer.textContent = "Перенести игру";
        render();
    }
};

document.addEventListener("keydown", event => {
    if (event.defaultPrevented || event.metaKey || event.ctrlKey || event.altKey) return;
    const tag = event.target?.tagName;
    if (tag === "SELECT" || tag === "INPUT" || tag === "TEXTAREA" || tag === "BUTTON" || event.target?.closest?.(".ship-hit")) {
        return;
    }
    if (event.code === "Space" || event.code === "KeyW" || event.code === "ArrowUp") {
        event.preventDefault();
        sendCommand("Move");
    } else if (event.code === "KeyR" || event.code === "ArrowRight") {
        event.preventDefault();
        sendCommand("Rotate");
    }
});

loadPeers().catch(() => upsertLog("peers", "Не удалось загрузить список серверов", "bad"));
connect();
refresh();
