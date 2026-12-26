const $ = selector => document.querySelector(selector);
const SVG_NS = "http://www.w3.org/2000/svg";
const FIELD_W = 640;
const FIELD_H = 400;
const PAD = 54;

const games = $("#games");
const ships = $("#ships");
const moveButton = $("#move-btn");
const rotateButton = $("#rotate-btn");
const transfer = $("#transfer");
const target = $("#target");
let peers = {};
let transferring = false;
let requestedGame = new URLSearchParams(location.search).get("game");
let knownGames;
const field = $("#field");
const hudState = $("#state");
const hudMetrics = $("#hud-metrics");

let channel, state;
const pending = new Set();
const trails = new Map();
const fuelPeaks = new Map();

const STARS = Array.from({ length: 46 }, (_, i) => ({
    x: ((i * 137 + 29) % 620) + 10,
    y: ((i * 89 + 41) % 380) + 10,
    r: (i % 3 === 0) ? 1.5 : 0.9,
    o: 0.18 + (i % 5) * 0.11
}));

function el(tag, attrs = {}, text = null) {
    const node = document.createElementNS(SVG_NS, tag);
    for (const [key, value] of Object.entries(attrs)) node.setAttribute(key, String(value));
    if (text !== null) node.textContent = text;
    return node;
}

function log(id, text, kind = "") {
    $("#empty").hidden = true;
    const row = document.createElement("li");
    row.dataset.kind = kind;
    const line = document.createElement("div");
    line.className = "line";
    const time = document.createElement("time");
    time.textContent = new Date().toLocaleTimeString();
    line.append(text, time);
    const code = document.createElement("small");
    code.textContent = id;
    row.append(line, code);
    $("ol").prepend(row);
    if ($("ol").children.length > 200) $("ol").lastChild.remove();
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
    const padX = (maxX - minX) * 0.2;
    const padY = (maxY - minY) * 0.2;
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
        bgGroup.append(el("circle", { cx: s.x, cy: s.y, r: s.r, fill: "#dceaff", opacity: s.o }));
    }

    const startX = Math.ceil(bounds.worldLeft / step) * step;
    for (let x = startX; x <= bounds.worldRight + 1e-9; x += step) {
        const sx = bounds.toX(x);
        const isOrigin = Math.abs(x) < 1e-6;
        bgGroup.append(el("line", {
            x1: sx, y1: 14, x2: sx, y2: FIELD_H - 24,
            stroke: isOrigin ? "#35537a" : "#182842",
            "stroke-width": isOrigin ? 1.2 : 0.8,
            "stroke-opacity": isOrigin ? 0.7 : 0.45
        }));
        bgGroup.append(el("text", {
            x: sx, y: FIELD_H - 8, "text-anchor": "middle",
            fill: "#6a84a6", "font-size": 10
        }, Number(x.toFixed(2))));
    }

    const startY = Math.ceil(bounds.worldBottom / step) * step;
    for (let y = startY; y <= bounds.worldTop + 1e-9; y += step) {
        const sy = bounds.toY(y);
        const isOrigin = Math.abs(y) < 1e-6;
        bgGroup.append(el("line", {
            x1: 30, y1: sy, x2: FIELD_W - 14, y2: sy,
            stroke: isOrigin ? "#35537a" : "#182842",
            "stroke-width": isOrigin ? 1.2 : 0.8,
            "stroke-opacity": isOrigin ? 0.7 : 0.45
        }));
        bgGroup.append(el("text", {
            x: 24, y: sy + 3, "text-anchor": "end",
            fill: "#6a84a6", "font-size": 10
        }, Number(y.toFixed(2))));
    }
    return bgGroup;
}

function renderField(currentState) {
    const title = field.querySelector("title");
    field.replaceChildren(title);

    if (!currentState || !currentState.ships?.length) {
        field.append(el("text", {
            x: FIELD_W / 2, y: FIELD_H / 2, "text-anchor": "middle",
            fill: "#97aecb", "font-size": 15
        }, "Подключение к сектору…"));
        return;
    }

    const bounds = computeBounds(currentState);
    const step = niceStep(Math.max(bounds.worldRight - bounds.worldLeft, bounds.worldTop - bounds.worldBottom));

    const defs = el("defs");
    const marker = el("marker", {
        id: "vel-arrow", markerWidth: 7, markerHeight: 7, refX: 5, refY: 3.5, orient: "auto"
    });
    marker.append(el("path", { d: "M0,0.5 L6.5,3.5 L0,6.5 z", fill: "#60a5fa" }));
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
        const shipColor = lowFuel ? "#ff9e8a" : "#7cf2d4";

        const key = `${currentState.serverId}:${currentState.gameId}:${ship.id}`;
        const points = (trails.get(key) ?? [])
            .map(([px, py]) => `${bounds.toX(px).toFixed(1)},${bounds.toY(py).toFixed(1)}`)
            .join(" ");
        if (points) {
            trailGroup.append(el("polyline", {
                points, fill: "none", stroke: shipColor,
                "stroke-opacity": 0.4, "stroke-width": 2, "stroke-dasharray": "4 4"
            }));
        }

        if (vx !== 0 || vy !== 0) {
            shipGroup.append(el("line", {
                x1: sx, y1: sy, x2: tx, y2: ty,
                stroke: "#60a5fa", "stroke-width": 1.6, "stroke-opacity": 0.8,
                "stroke-dasharray": "4 3", "marker-end": "url(#vel-arrow)"
            }));
        }

        const markerGroup = el("g", {
            class: "ship-hit",
            transform: `translate(${sx.toFixed(1)}, ${sy.toFixed(1)})`
        });
        markerGroup.onclick = () => {
            ships.value = ship.id;
            render();
        };

        if (selected) {
            markerGroup.append(el("circle", {
                r: 23, fill: "none", stroke: shipColor, "stroke-opacity": 0.55,
                "stroke-width": 1.4, "stroke-dasharray": "3 3"
            }));
        }

        const hull = el("g", { transform: `rotate(${(-deg).toFixed(1)})` });
        if (!lowFuel) {
            hull.append(el("polygon", {
                points: "-10,-4 -20,0 -10,4",
                fill: "#ffd17c", opacity: 0.85
            }));
        }
        hull.append(el("polygon", {
            points: "17,0 -11,-10 -6,0 -11,10",
            fill: shipColor, stroke: "#06101a", "stroke-width": 1.4
        }));
        hull.append(el("polygon", {
            points: "8,0 -2,-4 -2,4",
            fill: "#0c1526", opacity: 0.8
        }));
        markerGroup.append(hull);

        const labelY = sy < 65 ? 32 : -24;
        markerGroup.append(el("text", {
            x: 0, y: labelY, "text-anchor": "middle",
            fill: "#eef4ff", "font-size": 12, "font-weight": 600
        }, `${ship.id} [${x}, ${y}]`));

        shipGroup.append(markerGroup);
    }

    field.append(trailGroup, shipGroup);
}

function renderHud(currentState, ship) {
    if (!ship) {
        hudState.textContent = "Нет данных о корабле";
        hudMetrics.replaceChildren();
        return;
    }

    const denom = ship.angleDenominator || 360;
    const deg = shipAngleDegrees(ship);
    const lowFuel = ship.fuelLevel < ship.fuelConsumption;
    const key = `${currentState.serverId}:${currentState.gameId}:${ship.id}`;
    const maxFuel = fuelPeaks.get(key) ?? Math.max(ship.fuelLevel, 1);

    hudState.textContent = `${currentState.serverId} · ${currentState.workerId} · в очереди ${currentState.pending}`;

    const makeItem = (label, value) => {
        const span = document.createElement("span");
        span.className = "hud-item";
        const strong = document.createElement("strong");
        strong.textContent = value;
        span.append(`${label}: `, strong);
        return span;
    };

    const fuelWrap = document.createElement("span");
    fuelWrap.className = "hud-item";
    const bar = document.createElement("progress");
    bar.max = maxFuel;
    bar.value = ship.fuelLevel;
    if (lowFuel) bar.classList.add("low");
    const fuelVal = document.createElement("strong");
    fuelVal.textContent = `${ship.fuelLevel} (−${ship.fuelConsumption})`;
    fuelWrap.append("Топливо: ", bar, fuelVal);
    if (lowFuel) {
        const warn = document.createElement("span");
        warn.className = "low-badge";
        warn.textContent = "недостаточно";
        fuelWrap.append(" ", warn);
    }

    hudMetrics.replaceChildren(
        makeItem("Позиция", `[${ship.position.join(", ")}]`),
        makeItem("Скорость", `[${ship.velocity.join(", ")}]`),
        makeItem("Курс", `${deg.toFixed(0)}° (${ship.direction}/${denom})`),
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

function connect() {
    const url = new URL("/ws/results", location.href);
    url.protocol = location.protocol === "https:" ? "wss:" : "ws:";
    const socket = new WebSocket(url, "spacebattle.results.v1");
    socket.onmessage = event => {
        const data = JSON.parse(event.data);
        if (data.type === "ready") {
            channel = data.resultChannelId;
            $("#connection").textContent = "● В сети";
            render();
        } else if (data.type === "commandResult") {
            pending.delete(data.commandId);
            const ok = data.status === "succeeded";
            log(data.commandId, `${data.gameId} · ${ok ? "Выполнено" : data.error?.message || "Ошибка"}`, ok ? "good" : "bad");
        }
    };
    socket.onclose = () => {
        channel = null;
        $("#connection").textContent = "● Переподключение…";
        for (const id of pending) log(id, "Связь прервана, результат неизвестен", "bad");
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
            log(incoming, `Игра прибыла на сервер ${load.serverId}`, "good");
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
        $("#load").textContent = `Сервер ${load.serverId} · Воркеры: занято ${load.busyExecutors}, свободно ${load.availableExecutors} · очередь ${load.pending}/${load.capacity}`;
    } catch {
        state = null;
        $("#load").textContent = "Сервер недоступен. Повторяем запрос…";
    } finally {
        render();
        setTimeout(refresh, 1000);
    }
}

async function sendCommand(command) {
    if (moveButton.disabled) return;
    const commandId = crypto.randomUUID();
    const { gameId, generation } = state;
    pending.add(commandId);
    render();
    try {
        const response = await fetch("/commands", {
            method: "POST", headers: { "Content-Type": "application/json" },
            body: JSON.stringify({ gameId, generation, commandId, resultChannelId: channel,
                command, arguments: { objectId: ships.value } })
        });
        const result = await response.json();
        if (!result.accepted) pending.delete(commandId);
        log(commandId, `${gameId} · ${command} · HTTP ${response.status} · ${result.accepted ? "Принято" : result.reason}`, result.accepted ? "" : "bad");
    } catch {
        log(commandId, "Ответ HTTP не получен, приём неизвестен", "bad");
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
    $("#migration").hidden = !target.value;
    render();
}

transfer.onclick = async () => {
    if (transfer.disabled) return;
    const gameId = state.gameId;
    const targetServerId = target.value;
    transferring = true;
    transfer.textContent = "Переносим…";
    render();
    try {
        const response = await fetch("/monitor/transfer", {
            method: "POST", headers: { "Content-Type": "application/json" },
            body: JSON.stringify({ gameId, targetServerId })
        });
        if (!response.ok) {
            log(gameId, `Перенос не подтверждён · HTTP ${response.status}`, "bad");
            return;
        }
        const result = await response.json();
        if (result.status !== "Completed") {
            log(result.operationId, result.status === "Rejected" ? "Сервер отклонил перенос" : "Статус переноса требует сверки", "bad");
            return;
        }
        if (!peers[targetServerId]) {
            log(gameId, `Игра перенесена на ноутбук ${targetServerId}`, "good");
            state = null;
            return;
        }
        const destination = new URL("/monitor.html", peers[targetServerId]);
        destination.searchParams.set("game", gameId);
        location.assign(destination);
    } catch {
        log(gameId, "Ответ о переносе не получен. Проверьте оба сервера.", "bad");
    } finally {
        transferring = false;
        transfer.textContent = "Перенести игру";
        render();
    }
};

loadPeers().catch(() => log("Сервер", "Не удалось загрузить список серверов", "bad"));
connect();
refresh();
