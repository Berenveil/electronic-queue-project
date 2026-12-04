import { api, dayView, paintRoom, receptionLabels } from "./clinic.js";

const queuePanel = document.querySelector("#queue-panel");
const roomPanel = document.querySelector("#room-panel");

dayView({
    poll: true,
    load: (path, signal) => api(path("queue"), { signal }),
    clear() { queuePanel.hidden = roomPanel.hidden = true; },
    render(data) {
        let wait = "Очередь отсутствует";
        if (data.waitingCount > 0) {
            wait = data.averageWaitMinutes === null ? "Недостаточное количество данных" : data.averageWaitMinutes + " мин";
        }
        document.querySelector("#wait-time").textContent = wait;
        document.querySelector("#waiting-count").textContent = "Ожидают приёма: " + data.waitingCount;
        document.querySelector("#wait-period").textContent = "За последние " + data.periodDays +
            " дней, по завершённым приёмам. Ожидание считаем до вызова, с назначенного времени или с оформления талона, если его выдали позже.";
        document.querySelector("#reception-label").textContent = data.room
            ? receptionLabels[data.room.status] : "На этот день у врача нет расписания.";
        paintRoom(document.querySelector("#room-badge"), data.room);
        queuePanel.hidden = roomPanel.hidden = false;
    }
});
