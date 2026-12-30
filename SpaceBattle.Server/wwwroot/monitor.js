const $ = selector => document.querySelector(selector);
const games = $("#games"), ships = $("#ships"), button = $("button");
let channel, state;
const pending = new Set();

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

function render() {
    const ship = state?.ships.find(s => s.id === ships.value);
    button.disabled = !(channel && ship && state.accepting && state.gameId === games.value);
    $("#state").textContent = ship
        ? `${state.serverId} / ${state.workerId} · Позиция [${ship.position}] · Топливо ${ship.fuelLevel} · В работе и очереди ${state.pending}`
        : "Нет данных о корабле";
}

function connect() {
    const url = new URL("/ws/results", location.href);
    url.protocol = location.protocol === "https:" ? "wss:" : "ws:";
    const socket = new WebSocket(url, "spacebattle.results.v1");
    socket.onmessage = event => {
        const data = JSON.parse(event.data);
        if (data.type === "ready") {
            channel = data.resultChannelId;
            $("#connection").textContent = "● WebSocket подключён";
            render();
        } else if (data.type === "commandResult") {
            pending.delete(data.commandId);
            const ok = data.status === "succeeded";
            log(data.commandId, `${data.gameId} · ${ok ? "Выполнено" : data.error?.message || "Ошибка"}`, ok ? "good" : "bad");
        }
    };
    socket.onclose = () => {
        channel = null;
        $("#connection").textContent = "Соединение потеряно";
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
        options(games, list.map(g => g.gameId));
        const game = await get("/games/" + encodeURIComponent(games.value) + "/state");
        if (game.gameId !== games.value) return;
        state = game;
        options(ships, game.ships.map(s => s.id));
        $("#load").textContent = `Исполнители · занято ${load.busyExecutors}, свободно ${load.availableExecutors} · Команды ${load.pending}/${load.capacity}`;
    } catch {
        state = null;
        $("#load").textContent = "Сервер недоступен. Повторяем запрос…";
    } finally {
        render();
        setTimeout(refresh, 1000);
    }
}

games.onchange = () => { state = null; render(); };
ships.onchange = render;
$("form").onsubmit = async event => {
    event.preventDefault();
    if (button.disabled) return;
    const commandId = crypto.randomUUID();
    const { gameId, generation } = state;
    pending.add(commandId);
    try {
        const response = await fetch("/commands", {
            method: "POST", headers: { "Content-Type": "application/json" },
            body: JSON.stringify({ gameId, generation, commandId, resultChannelId: channel,
                command: "Move", arguments: { objectId: ships.value } })
        });
        const result = await response.json();
        if (!result.accepted) pending.delete(commandId);
        log(commandId, `${gameId} · HTTP ${response.status} · ${result.accepted ? "Принято" : result.reason}`, result.accepted ? "" : "bad");
    } catch {
        log(commandId, "Ответ HTTP не получен, приём неизвестен", "bad");
    }
};

connect();
refresh();
