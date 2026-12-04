import { api, dayView, element, paintRoom, receptionLabels } from "./clinic.js";

const rooms = document.querySelector("#rooms-list");
const empty = document.querySelector("#no-rooms");
dayView({
    poll: true,
    load: (path, signal) => api(path("rooms"), { signal }),
    clear() { rooms.replaceChildren(); empty.hidden = true; },
    render(data) {
        rooms.replaceChildren(...data.map(room => {
            const row = document.createElement("li");
            const info = document.createElement("div");
            info.append(element("strong", room.doctorName), element("div", receptionLabels[room.status], "muted"));
            const badge = element("span", "", "room-badge");
            paintRoom(badge, room);
            row.append(info, badge);
            return row;
        }));
        empty.hidden = data.length > 0;
    }
});
