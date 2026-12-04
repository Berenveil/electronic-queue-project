import { api, element, receptionLabels, ticketLabels } from "./clinic.js";

const input = document.querySelector("#ticket-input");
const result = document.querySelector("#ticket-result");
const error = document.querySelector("#ticket-error");
const room = document.querySelector("#ticket-room");
const cancel = document.querySelector("#cancel-btn");
let number = "";
let controller;

async function refresh(background = false) {
    if (background && controller) return;
    controller?.abort();
    if (!number) {
        controller = undefined;
        return;
    }
    controller = new AbortController();
    const { signal } = controller;
    try {
        const ticket = await api("/api/tickets/" + encodeURIComponent(number), { signal });
        if (signal.aborted) return;
        error.textContent = "";
        document.querySelector("#ticket-number").textContent = ticket.ticketNumber;
        document.querySelector("#ticket-status").textContent = "Статус записи: " + ticketLabels[ticket.status];
        const fields = [
            ["Пациент", ticket.clientName], ["Врач", ticket.employeeName], ["Услуга", ticket.serviceName],
            ["Время", new Date(ticket.scheduledAt).toLocaleString("ru-RU")], ["Цена", ticket.price + " ₽"]
        ];
        if (ticket.roomNumber) fields.push(["Кабинет", ticket.roomNumber]);
        document.querySelector("#ticket-details").replaceChildren(...fields.map(([label, value]) => element("p", label + ": " + value)));
        const date = ticket.scheduledAt.slice(0, 10);
        document.querySelector("#ticket-queue").href = "/queue.html?doctor=" + ticket.employeeId + "&date=" + date;
        result.hidden = false;
        cancel.hidden = ticket.status !== "waiting";
        try {
            const data = await api("/api/doctors/" + ticket.employeeId + "/queue?date=" + date, { signal });
            if (!signal.aborted) room.textContent = data.room
                ? receptionLabels[data.room.status] + " · " + (data.room.isBusy ? "Кабинет занят" : "Кабинет свободен")
                : "На этот день у врача нет расписания.";
        } catch {
            if (!signal.aborted) room.textContent = "Не удалось обновить табло кабинета.";
        }
    } catch (e) {
        if (signal.aborted) return;
        result.hidden = true;
        error.textContent = e.message;
    } finally {
        if (controller?.signal === signal) controller = undefined;
    }
}

function search() {
    number = input.value.trim();
    result.hidden = true;
    room.textContent = error.textContent = "";
    refresh();
}
document.querySelector("#ticket-search-form").addEventListener("submit", event => {
    event.preventDefault();
    search();
});
cancel.addEventListener("click", async () => {
    if (!confirm("Отменить запись?")) return;
    const selected = number;
    cancel.disabled = true;
    try {
        await api("/api/tickets/" + encodeURIComponent(selected) + "/cancel", { method: "POST" });
        if (number === selected) await refresh();
    } catch (e) {
        if (number === selected) error.textContent = e.message;
    } finally {
        cancel.disabled = false;
    }
});
const update = () => { if (!document.hidden && number) refresh(true); };
window.setInterval(update, 5000);
document.addEventListener("visibilitychange", update);
input.value = new URLSearchParams(location.search).get("ticket") || "";
if (input.value) search();
