import { api, dayView, element, scheduleChanges, jsonRequest, message, paintRoom, ticketLabels } from "./clinic.js?v=3";

const statusButtons = document.querySelectorAll("#status-buttons button");
const callButton = document.querySelector("#call-next-btn");
const list = document.querySelector("#schedule-list");
const hours = document.querySelector("#day-hours");
const badge = document.querySelector("#room-badge");
let current;
let saving = false;

const lastEdit = document.querySelector("#last-edit");

function renderIntervals(day) {
    hours.replaceChildren();
    function row(start, end, closed) {
        const item = element("li", "", closed ? "closed-interval" : "");
        item.append(element("strong", start.slice(0, 5) + "–" + end.slice(0, 5)),
            element("span", closed ? "Приёма нет" : "Часы приёма"));
        hours.append(item);
    }
    let previousEnd;
    for (const interval of day.intervals) {
        if (previousEnd && previousEnd < interval.start) row(previousEnd, interval.start, true);
        row(interval.start, interval.end, false);
        previousEnd = interval.end;
    }
    if (!previousEnd) hours.append(element("li", day.revision
        ? "Приёма в этот день нет." : "Расписание на этот день ещё не задано."));
    lastEdit.textContent = day.lastChange ? "Последнее изменение: " + day.lastChange : "";
    lastEdit.hidden = !day.lastChange;
}

function enableActions() {
    const room = current?.queue.room;
    const closed = room?.status === "paused" || room?.status === "finished";
    const active = current?.appointments.some(a => a.status === "called" || a.status === "in_progress");
    callButton.disabled = saving || !room || closed || active || !current.queue.waitingCount;
    for (const button of statusButtons) {
        const selected = room?.status === button.dataset.status;
        button.setAttribute("aria-pressed", String(selected));
        button.disabled = saving || !room || selected;
    }
    for (const button of list.querySelectorAll("button")) {
        button.disabled = saving || (closed && button.dataset.action === "start");
    }
}

function appointmentRow(visit) {
    const row = element("article", "", "work-panel visit-row");
    const info = document.createElement("div");
    const time = visit.scheduledAt.slice(11, 16);
    info.append(element("h3", time + " · " + visit.ticketNumber), element("p", visit.clientName),
        element("p", visit.serviceName + " · " + visit.durationMin + " мин", "muted"));
    row.append(info, element("strong", ticketLabels[visit.status] || visit.status));
    const actions = element("div", "", "status-actions");
    function button(action, label) {
        const btn = element("button", label, "secondary-button");
        btn.type = "button";
        btn.dataset.action = action;
        btn.dataset.ticket = visit.ticketNumber;
        actions.append(btn);
    }
    if (visit.status === "called") button("start", "Начать");
    if (visit.status === "called" || visit.status === "in_progress") button("complete", "Завершить");
    if (visit.status === "waiting" || visit.status === "called") button("no-show", "Неявка");
    if (actions.childElementCount) row.append(actions);
    return row;
}

const view = dayView({
    poll: true,
    async load(path, signal) {
        const [appointments, availability, queue] = await Promise.all(
            ["schedule", "availability", "queue"].map(resource => api(path(resource), { signal }))
        );
        return { appointments, availability, queue };
    },
    clear() {
        current = undefined;
        list.replaceChildren();
        hours.replaceChildren();
        lastEdit.hidden = true;
        paintRoom(badge, null);
        enableActions();
    },
    render(data) {
        current = data;
        paintRoom(badge, data.queue.room);
        renderIntervals(data.availability);
        const rows = data.appointments.map(appointmentRow);
        list.replaceChildren(...(rows.length ? rows : [element("p", "Пациенты на этот день пока не записаны.", "doctors-status")]));
        enableActions();
    }
});

scheduleChanges?.addEventListener("message", event => {
    if (event.data === view.path("availability")) view.refresh();
});

async function update(url, options, feedback) {
    if (saving) return;
    const selection = view.path("schedule");
    saving = true;
    enableActions();
    message("");
    try {
        const data = await api(url, options);
        if (selection === view.path("schedule")) message(feedback(data));
    } catch (e) {
        if (selection === view.path("schedule")) message(e.message, true);
    } finally {
        if (selection === view.path("schedule")) await view.refresh();
        saving = false;
        enableActions();
    }
}

for (const button of statusButtons) {
    button.addEventListener("click", () => update(view.path("reception"),
        jsonRequest("PUT", { status: button.dataset.status }), () => "Статус приёма сохранён."));
}
callButton.addEventListener("click", () => update(view.path("call-next"), { method: "POST" },
    data => "Вызван " + data.ticketNumber + " · " + data.clientName));
list.addEventListener("click", event => {
    const button = event.target.closest("button[data-action]");
    if (button) update("/api/tickets/" + encodeURIComponent(button.dataset.ticket) + "/" + button.dataset.action,
        { method: "POST" }, data => data.ticketNumber + " · " + ticketLabels[data.status]);
});
