import { api, dayView, formatIntervals, jsonRequest, message, scheduleChanges } from "./clinic.js?v=3";

const form = document.querySelector("#interval-form");
const fields = document.querySelector("#edit-fields");
const action = document.querySelector("#edit-action");
const newStart = document.querySelector("#new-start");
let revision;
let saving = false;

function showAction() {
    const moving = action.value === "move";
    document.querySelector("#move-field").hidden = !moving;
    newStart.required = moving;
}

const view = dayView({
    load: (path, signal) => api(path("availability"), { signal }),
    clear() {
        revision = undefined;
        fields.disabled = true;
        form.reset();
        showAction();
        document.querySelector("#day-hours").textContent = "—";
        document.querySelector("#booked-hours").textContent = "—";
    },
    render(day) {
        const empty = day.revision === 0 ? "Расписание на день ещё не задано" : "Нет открытых интервалов";
        document.querySelector("#day-hours").textContent = formatIntervals(day.intervals) || empty;
        document.querySelector("#booked-hours").textContent = formatIntervals(day.booked) || "Записей нет";
        if (!day.intervals.length) action.value = "add";
        showAction();
        revision = day.revision;
        fields.disabled = saving;
    }
});

action.addEventListener("change", showAction);
form.addEventListener("submit", async event => {
    event.preventDefault();
    if (saving || revision === undefined) return;
    const url = view.path("availability");
    const start = document.querySelector("#interval-start").value;
    const end = document.querySelector("#interval-end").value;
    if (start >= end) {
        message("Конец интервала должен быть позже начала.", true);
        return;
    }
    saving = true;
    fields.disabled = true;
    message("");
    try {
        await api(url, jsonRequest("POST", {
            revision, action: action.value, start: start + ":00", end: end + ":00",
            newStart: action.value === "move" ? newStart.value + ":00" : null
        }));
        scheduleChanges?.postMessage(url);
        if (url === view.path("availability")) {
            form.reset();
            showAction();
            message("Расписание сохранено.");
            await view.refresh();
        }
    } catch (e) {
        if (url === view.path("availability")) {
            message(e.message, true);
            await view.refresh();
        }
    } finally {
        saving = false;
        fields.disabled = revision === undefined;
    }
});
