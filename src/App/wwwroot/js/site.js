// Пути к фотографиям внутри wwwroot/images/doctors.
// Слева — ID из базы, а не порядковый номер карточки на странице.
const doctorPhotos = {
    1: "man/1.png",
    2: "woman/1.png",
    3: "man/2.png",
    4: "woman/2.png",
    5: "man/3.png",
    6: "woman/3.png",
    7: "man/4.png",
    8: "woman/4.png",
    9: "man/5.png",
    10: "woman/5.png",
    11: "man/6.png",
    12: "woman/6.png",
    13: "man/7.png",
    14: "woman/7.png",
    15: "man/8.png",
    16: "woman/8.png",
    17: "woman/9.png",
    18: "woman/10.png",
    19: "man/9.png",
    20: "woman/11.png",
    21: "woman/12.png",
    22: "man/10.png",
    23: "woman/13.png",
    24: "man/11.png",
};

const appointmentDialog = document.querySelector("#appointment-dialog");
const appointmentForm = document.querySelector("#appointment-form");
const ticketSuccessDialog = document.querySelector("#ticket-success-dialog");
const patientFields = [...appointmentForm.querySelectorAll("input:not([type='hidden'])")];

let appointmentTrigger = null;
let pointerStartedOnBackdrop = false;
let currentDoctor = null;
let slotsRequest;

function validatePatientField(field) {
    field.setCustomValidity("");
    const value = field.value.trim();
    let message = "";

    if (field.validity.badInput) {
        message = "Введите корректную дату рождения.";
    } else if (field.required && !value) {
        message = "Заполните это поле.";
    } else if (field.name === "fullName" && value.split(/\s+/).length < 2) {
        message = "Укажите фамилию и имя. Отчество — если есть.";
    } else if (field.name === "birthDate" && field.validity.rangeOverflow) {
        message = "Дата рождения не может быть в будущем.";
    } else if (field.name === "phone") {
        const digits = value.replace(/\D/g, "");
        if (!/^\+?[\d\s().-]+$/.test(value) || digits.length < 10 || digits.length > 15) {
            message = "Введите телефон с кодом страны или города, от 10 до 15 цифр.";
        }
    } else if (field.name === "email" && value && field.validity.typeMismatch) {
        message = "Проверьте адрес почты, например name@example.ru.";
    }

    if (!message && !field.validity.valid) {
        message = field.validationMessage;
    }

    field.setCustomValidity(message);
    field.setAttribute("aria-invalid", String(Boolean(message)));
    const error = document.querySelector(`#${field.id}-error`);
    if (error) {
        error.textContent = message;
        error.hidden = !message;
    }
    return !message;
}

function resetAppointmentForm() {
    slotsRequest?.abort();
    appointmentForm.reset();
    currentDoctor = null;

    const dateInput = document.querySelector("#appointment-date");
    if (dateInput) {
        dateInput.value = "2026-01-05";
    }

    const serviceSelect = document.querySelector("#appointment-service");
    if (serviceSelect) {
        serviceSelect.innerHTML = `<option value="">Выберите услугу</option>`;
    }

    const timeSelect = document.querySelector("#appointment-time");
    if (timeSelect) {
        timeSelect.innerHTML = `<option value="">Сначала выберите услугу</option>`;
    }

    const formError = document.querySelector("#appointment-form-error");
    if (formError) {
        formError.textContent = "";
        formError.hidden = true;
    }

    for (const field of patientFields) {
        field.setCustomValidity("");
        field.removeAttribute("aria-invalid");
        const error = document.querySelector(`#${field.id}-error`);
        if (error) {
            error.textContent = "";
            error.hidden = true;
        }
    }
}

function fillServices(doctor) {
    const serviceSelect = document.querySelector("#appointment-service");
    if (!serviceSelect) return;

    serviceSelect.innerHTML = `<option value="">Выберите услугу</option>`;
    for (const service of doctor.services || []) {
        const option = document.createElement("option");
        option.value = service.id;
        option.textContent = `${service.name} — ${service.price} ₽ (${service.durationMin} мин)`;
        serviceSelect.append(option);
    }
}

async function loadSlots() {
    slotsRequest?.abort();
    const serviceSelect = document.querySelector("#appointment-service");
    const dateInput = document.querySelector("#appointment-date");
    const timeSelect = document.querySelector("#appointment-time");

    if (!serviceSelect || !dateInput || !timeSelect || !currentDoctor) {
        return;
    }

    const serviceId = serviceSelect.value;
    const date = dateInput.value;

    if (!serviceId || !date) {
        timeSelect.innerHTML = `<option value="">Сначала выберите услугу и дату</option>`;
        return;
    }

    timeSelect.innerHTML = `<option value="">Загрузка…</option>`;

    slotsRequest = new AbortController();
    const { signal } = slotsRequest;
    try {
        const response = await fetch(
            `/api/doctors/${currentDoctor.id}/slots?serviceId=${encodeURIComponent(serviceId)}&date=${encodeURIComponent(date)}`,
            { signal, cache: "no-store" }
        );
        const data = await response.json();

        if (!response.ok) {
            throw new Error(data.error || "Не удалось загрузить слоты");
        }

        timeSelect.innerHTML = "";

        if (!data.length) {
            timeSelect.innerHTML = `<option value="">Нет свободных слотов</option>`;
            return;
        }

        for (const slot of data) {
            const start = new Date(slot.start);
            const option = document.createElement("option");
            option.value = slot.start;
            option.textContent = start.toLocaleTimeString("ru-RU", {
                hour: "2-digit",
                minute: "2-digit",
            });
            timeSelect.append(option);
        }
    } catch (error) {
        if (signal.aborted) return;
        console.error(error);
        timeSelect.innerHTML = `<option value="">Ошибка загрузки слотов</option>`;
    }
}

function openAppointmentDialog(doctor, trigger) {
    if (appointmentDialog.open) {
        return;
    }

    resetAppointmentForm();
    currentDoctor = doctor;
    appointmentTrigger = trigger;
    pointerStartedOnBackdrop = false;

    document.querySelector("#appointment-employee-id").value = doctor.id;
    document.querySelector("#appointment-doctor-name").textContent =
        [doctor.lastName, doctor.firstName, doctor.middleName].filter(Boolean).join(" ");
    document.querySelector("#appointment-doctor-profession").textContent = doctor.profession;

    fillServices(doctor);

    const today = new Date();
    const month = String(today.getMonth() + 1).padStart(2, "0");
    const day = String(today.getDate()).padStart(2, "0");
    document.querySelector("#patient-birth-date").max = `${today.getFullYear()}-${month}-${day}`;

    appointmentDialog.showModal();
    document.body.classList.add("has-open-dialog");
}

function showTicketSuccess(ticket) {
    document.querySelector("#created-ticket-link").href =
        "/ticket.html?ticket=" + encodeURIComponent(ticket.ticketNumber);
    const body = document.querySelector("#ticket-success-body");
    if (body) {
        const fields = [
            ["Номер талона", ticket.ticketNumber], ["Статус", "Ожидает"],
            ["Пациент", ticket.clientName], ["Врач", ticket.employeeName], ["Услуга", ticket.serviceName],
            ["Время", new Date(ticket.scheduledAt).toLocaleString("ru-RU")], ["Цена", ticket.price + " ₽"]
        ];
        body.replaceChildren(...fields.map(([label, value]) => {
            const line = document.createElement("p");
            const title = document.createElement("b");
            title.textContent = label + ": ";
            line.append(title, value);
            return line;
        }));
    }

    if (ticketSuccessDialog) {
        ticketSuccessDialog.showModal();
        document.body.classList.add("has-open-dialog");
    } else {
        alert(`Талон создан: ${ticket.ticketNumber}`);
    }
}

document.querySelector("#appointment-close").addEventListener("click", () => {
    appointmentDialog.close();
});

document.querySelector("#ticket-success-close")?.addEventListener("click", () => {
    ticketSuccessDialog.close();
});

document.querySelector("#ticket-success-ok")?.addEventListener("click", () => {
    ticketSuccessDialog.close();
});

ticketSuccessDialog?.addEventListener("close", () => {
    if (!appointmentDialog.open) {
        document.body.classList.remove("has-open-dialog");
    }
});

function isOutsideAppointmentDialog(event) {
    const bounds = appointmentDialog.getBoundingClientRect();
    return event.clientX < bounds.left || event.clientX > bounds.right ||
        event.clientY < bounds.top || event.clientY > bounds.bottom;
}

appointmentDialog.addEventListener("pointerdown", (event) => {
    pointerStartedOnBackdrop = event.target === appointmentDialog && isOutsideAppointmentDialog(event);
});

appointmentDialog.addEventListener("click", (event) => {
    if (pointerStartedOnBackdrop && event.target === appointmentDialog && isOutsideAppointmentDialog(event)) {
        appointmentDialog.close();
    }
    pointerStartedOnBackdrop = false;
});

appointmentDialog.addEventListener("close", () => {
    if (!ticketSuccessDialog?.open) {
        document.body.classList.remove("has-open-dialog");
    }
    resetAppointmentForm();
    if (appointmentTrigger?.isConnected) {
        appointmentTrigger.focus({ preventScroll: true });
    }
    appointmentTrigger = null;
});

for (const field of patientFields) {
    field.addEventListener("blur", () => {
        if (appointmentDialog.open) {
            validatePatientField(field);
        }
    });
    field.addEventListener("input", () => {
        if (field.getAttribute("aria-invalid") === "true") {
            validatePatientField(field);
        }
    });
}

document.querySelector("#appointment-service")?.addEventListener("change", loadSlots);
document.querySelector("#appointment-date")?.addEventListener("change", loadSlots);

appointmentForm.addEventListener("submit", async (event) => {
    event.preventDefault();

    const formError = document.querySelector("#appointment-form-error");
    if (formError) {
        formError.hidden = true;
        formError.textContent = "";
    }

    let valid = true;
    for (const field of patientFields) {
        if (!validatePatientField(field)) {
            valid = false;
        }
    }

    const serviceId = document.querySelector("#appointment-service")?.value;
    const scheduledAt = document.querySelector("#appointment-time")?.value;

    if (!serviceId) {
        valid = false;
        alert("Выберите услугу");
    }
    if (!scheduledAt) {
        valid = false;
        alert("Выберите время");
    }
    if (!valid) return;

    const fullName = document.querySelector("#patient-name").value.trim().split(/\s+/);
    const payload = {
        phone: document.querySelector("#patient-phone").value.trim(),
        lastName: fullName[0] || "",
        firstName: fullName[1] || "",
        middleName: fullName.slice(2).join(" ") || null,
        email: document.querySelector("#patient-email").value.trim() || null,
        employeeId: Number(document.querySelector("#appointment-employee-id").value),
        serviceId: Number(serviceId),
        scheduledAt: scheduledAt,
    };

    const submitButton = appointmentForm.querySelector(".appointment-submit");
    submitButton.disabled = true;
    submitButton.textContent = "Записываем…";

    try {
        const response = await fetch("/api/tickets", {
            method: "POST",
            headers: { "Content-Type": "application/json" },
            body: JSON.stringify(payload),
        });
        const data = await response.json();

        if (!response.ok) {
            if (response.status === 409) await loadSlots();
            throw new Error(data.error || "Не удалось создать запись");
        }

        appointmentDialog.close();
        showTicketSuccess(data);
    } catch (error) {
        console.error(error);
        if (formError) {
            formError.textContent = error.message;
            formError.hidden = false;
        } else {
            alert(error.message);
        }
    } finally {
        submitButton.disabled = false;
        submitButton.textContent = "Подтвердить запись";
    }
});

async function loadDoctors() {
    const list = document.querySelector("#doctors-list");
    const template = document.querySelector("#doctor-template");
    const status = document.querySelector("#doctors-status");
    const priceFormat = new Intl.NumberFormat("ru-RU");

    status.textContent = "Загружаем врачей…";
    status.hidden = false;
    list.setAttribute("aria-busy", "true");
    list.replaceChildren();

    try {
        const response = await fetch("/api/doctors");

        if (!response.ok) {
            throw new Error(`Ошибка сервера: ${response.status}`);
        }

        const doctors = await response.json();

        for (const doctor of doctors) {
            const card = template.content.cloneNode(true);

            card.querySelector(".doctor-card").dataset.doctorId = doctor.id;

            const fullName = [
                doctor.lastName,
                doctor.firstName,
                doctor.middleName,
            ].filter(Boolean).join(" ");
            card.querySelector(".doctor-name").textContent = fullName;

            const photoFile = doctorPhotos[doctor.id];
            if (photoFile) {
                const photo = card.querySelector(".doctor-photo-image");
                const placeholder = card.querySelector(".doctor-photo-placeholder");

                photo.alt = `Фотография: ${fullName}`;
                photo.addEventListener("load", () => {
                    photo.classList.add("is-loaded");
                    placeholder.hidden = true;
                }, { once: true });
                photo.addEventListener("error", () => {
                    photo.hidden = true;
                    placeholder.hidden = false;
                }, { once: true });
                photo.hidden = false;
                const photoPath = photoFile.split("/").map(encodeURIComponent).join("/");
                photo.src = `/images/doctors/${photoPath}`;
            }

            card.querySelector(".doctor-profession").textContent = doctor.profession;

            const primaryService = doctor.services[0];
            card.querySelector(".doctor-price").textContent = primaryService
                ? `${priceFormat.format(primaryService.price)} ₽`
                : "Цена уточняется";
            card.querySelector(".doctor-service").textContent = primaryService
                ? `${primaryService.name} · ${primaryService.durationMin} мин.`
                : "Услуги пока не добавлены";

            const services = card.querySelector(".doctor-services");
            for (const service of doctor.services) {
                const item = document.createElement("li");
                item.dataset.serviceId = service.id;
                item.textContent =
                    `${service.name} — ${priceFormat.format(service.price)} ₽, ` +
                    `${service.durationMin} мин.`;
                services.append(item);
            }

            card.querySelector(".doctor-details").hidden = !doctor.services.length;
            const appointmentButton = card.querySelector(".appointment-button");
            appointmentButton.addEventListener("click", () => {
                openAppointmentDialog(doctor, appointmentButton);
            });
            list.append(card);
        }

        status.textContent = doctors.length ? "" : "Врачи пока не добавлены.";
        status.hidden = doctors.length > 0;
    } catch (error) {
        status.textContent = "Не удалось загрузить врачей. Попробуйте обновить страницу.";
        console.error(error);
    } finally {
        list.setAttribute("aria-busy", "false");
    }
}

loadDoctors();
