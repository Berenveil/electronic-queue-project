function openScheduleChannel() {
    try {
        return typeof BroadcastChannel === "function" ? new BroadcastChannel("clinic-schedule") : null;
    } catch (error) {
        // Browsers can deny the channel in restricted storage contexts. Polling still works.
        if (error.name !== "SecurityError" && error.name !== "NotAllowedError") throw error;
        return null;
    }
}

export const scheduleChanges = openScheduleChannel();

export const receptionLabels = {
    waiting: "Ожидает", in_progress: "Приём ведётся", paused: "Приём приостановлен", finished: "Приём завершён"
};

export const ticketLabels = {
    waiting: "Ожидает", called: "Вызван", in_progress: "На приёме",
    completed: "Завершён", no_show: "Не явился", cancelled: "Отменён"
};

export async function api(url, options = {}) {
    const isRead = !options.method || options.method === "GET";
    const controller = new AbortController();
    const cancel = () => controller.abort();
    if (options.signal?.aborted) cancel();
    options.signal?.addEventListener("abort", cancel, { once: true });
    const timer = isRead ? setTimeout(cancel, 12000) : null;
    try {
        const response = await fetch(url, { cache: "no-store", ...options, signal: controller.signal });
        if (!response.ok) {
            const data = await response.json().catch(() => ({}));
            throw new Error(data.error || "Не удалось выполнить запрос. Попробуйте ещё раз.");
        }
        return response.status === 204 ? null : await response.json();
    } catch (error) {
        if (controller.signal.aborted && !options.signal?.aborted)
            throw new Error("Сервер долго не отвечает. Нажмите «Обновить», чтобы попробовать снова.");
        throw error;
    } finally {
        clearTimeout(timer);
        options.signal?.removeEventListener("abort", cancel);
    }
}

export function jsonRequest(method, payload) {
    return { method, headers: { "Content-Type": "application/json" }, body: JSON.stringify(payload) };
}

export function element(tag, text, className) {
    const item = document.createElement(tag);
    item.textContent = text;
    if (className) item.className = className;
    return item;
}

export function paintRoom(badge, room) {
    badge.hidden = !room;
    badge.textContent = room ? (room.isBusy ? "Кабинет занят" : "Кабинет свободен") : "";
    badge.classList.toggle("is-busy", Boolean(room?.isBusy));
}

export function formatIntervals(intervals) {
    return intervals.map(i => i.start.slice(0, 5) + "–" + i.end.slice(0, 5)).join(", ");
}

export function message(text, isError = false) {
    const box = document.querySelector("#action-message");
    if (box) {
        box.textContent = text;
        box.classList.toggle("is-error", isError);
    }
}

// Abort reads for the previous selection so a slow response cannot replace the current day.
export function dayView({ load, render, clear, poll = false }) {
    const doctor = document.querySelector("#doctor-select");
    const day = document.querySelector("#day-input");
    const error = document.querySelector("#load-error");
    const query = new URLSearchParams(location.search);
    if (/^\d{4}-\d{2}-\d{2}$/.test(query.get("date"))) day.value = query.get("date");
    let pending;
    let previous;
    let initialized = false;

    function path(resource) {
        const base = doctor ? "/api/doctors/" + doctor.value : "/api";
        return base + "/" + resource + "?date=" + day.value;
    }

    async function refresh(reset = false, background = false) {
        if (background && pending) return;
        pending?.abort();
        if (reset) {
            if (doctor && day.value && doctor.value) {
                const selection = new URLSearchParams({ doctor: doctor.value, date: day.value });
                for (const link of document.querySelectorAll('a[href^="/doctor.html"], a[href^="/nurse.html"]')) {
                    link.search = selection.toString();
                }
            }
            previous = undefined;
            clear();
            message("");
            error.textContent = "";
        }
        if (!day.value || (doctor && !doctor.value)) {
            pending = undefined;
            return;
        }
        const controller = new AbortController();
        pending = controller;
        try {
            const data = await load(path, controller.signal);
            if (controller.signal.aborted) return;
            error.textContent = "";
            const current = JSON.stringify(data);
            if (current !== previous) render(data);
            previous = current;
        } catch (e) {
            if (controller.signal.aborted) return;
            previous = undefined;
            clear();
            error.textContent = e.message;
        } finally {
            if (pending === controller) pending = undefined;
        }
    }

    let initializing = false;
    async function initialize() {
        if (initializing) return;
        initializing = true;
        error.textContent = "";
        try {
            if (doctor) {
                const doctors = await api("/api/doctors");
                doctor.replaceChildren(...doctors.map(d => new Option(
                    [d.lastName, d.firstName, d.middleName].filter(Boolean).join(" ") + " — " + d.profession, d.id
                )));
                const preferred = query.get("doctor");
                if (doctors.some(d => String(d.id) === preferred)) doctor.value = preferred;
                doctor.disabled = !doctors.length;
                if (!doctors.length) throw new Error("Врачи пока не добавлены.");
            }
            initialized = true;
            await refresh(true);
        } catch (e) {
            clear();
            error.textContent = e.message;
        } finally {
            initializing = false;
        }
    }

    day.addEventListener("change", () => refresh(true));
    doctor?.addEventListener("change", () => refresh(true));
    document.querySelector("#reload-btn").addEventListener("click", () => initialized ? refresh() : initialize());
    if (poll) {
        const update = () => { if (initialized && !document.hidden) refresh(false, true); };
        window.setInterval(update, 5000);
        document.addEventListener("visibilitychange", update);
    }
    initialize();
    return { path, refresh };
}
