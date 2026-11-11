"use strict";

const applicationForm = document.getElementById("application-form");
const fields = [...applicationForm.querySelectorAll("input, select")];
const summary = document.getElementById("validation-summary");
const errorList = document.getElementById("validation-errors");
const status = document.getElementById("form-status");
const birthDate = document.getElementById("birth-date");
const citySelect = document.getElementById("city");
const districtSelect = document.getElementById("district");
const postalCode = document.getElementById("postal-code");
const cityHint = document.getElementById("city-hint");
let postalData = [];
const today = new Date();
birthDate.max = [today.getFullYear(), String(today.getMonth() + 1).padStart(2, "0"), String(today.getDate()).padStart(2, "0")].join("-");

function validateField(field) {
    field.setCustomValidity("");
    if (!field.willValidate) return true;
    if (field.required && !field.value.trim()) {
        field.setCustomValidity(`請${field.tagName === "SELECT" ? "選擇" : "填寫"}「${field.dataset.label}」。`);
    } else if (field.validity.badInput) {
        field.setCustomValidity("請輸入有效的日期。");
    } else if (field.validity.typeMismatch) {
        field.setCustomValidity("請輸入有效的電子郵件格式。");
    } else if (field.validity.rangeOverflow) {
        field.setCustomValidity("出生日期不得晚於今天。");
    } else if (field.dataset.phone && field.value.trim() && !/^[+0-9() .-]{6,30}$/.test(field.value.trim())) {
        field.setCustomValidity("電話請填 6 至 30 個字元，可使用數字、空格、+、括號或連字號。");
    }
    return field.checkValidity();
}

function showFieldError(field) {
    const error = document.getElementById(`${field.id}-error`);
    const hint = document.getElementById(`${field.id}-hint`);
    const valid = !field.willValidate || field.validity.valid;
    error.textContent = field.validationMessage;
    error.hidden = valid;
    field.setAttribute("aria-invalid", String(!valid));
    const descriptions = [hint?.id, !valid ? error.id : null].filter(Boolean);
    if (descriptions.length) field.setAttribute("aria-describedby", descriptions.join(" "));
    else field.removeAttribute("aria-describedby");
}

function updateSummary() {
    errorList.replaceChildren();
    const invalidFields = fields.filter(field => field.willValidate && !field.validity.valid);
    for (const field of invalidFields) {
        const item = document.createElement("li");
        const link = document.createElement("a");
        link.href = `#${field.id}`;
        link.textContent = field.validationMessage;
        link.addEventListener("click", event => {
            event.preventDefault();
            field.focus();
        });
        item.append(link);
        errorList.append(item);
    }
    summary.hidden = invalidFields.length === 0;
    return invalidFields.length === 0;
}

let checkedOnce = false;
function refreshAddressValidation() {
    status.hidden = true;
    if (checkedOnce) {
        for (const field of [citySelect, districtSelect]) {
            validateField(field);
            showFieldError(field);
        }
        updateSummary();
    }
}

citySelect.addEventListener("change", () => {
    const city = postalData.find(item => item.city === citySelect.value);
    districtSelect.replaceChildren(new Option(city ? "請選擇鄉鎮市區" : "請先選擇縣市", ""));
    districtSelect.disabled = !city;
    if (city) {
        for (const district of city.districts) {
            districtSelect.add(new Option(district.name, district.name));
        }
    }
    postalCode.value = "";
    refreshAddressValidation();
});

districtSelect.addEventListener("change", () => {
    const city = postalData.find(item => item.city === citySelect.value);
    const district = city?.districts.find(item => item.name === districtSelect.value);
    postalCode.value = district?.postalCode ?? "";
    refreshAddressValidation();
});

async function loadPostalData() {
    try {
        const response = await fetch("/data/postal-codes.json");
        if (!response.ok) throw new Error("Postal data unavailable");
        const data = await response.json();
        if (!Array.isArray(data) || data.length === 0) throw new Error("Postal data empty");
        citySelect.replaceChildren(new Option("請選擇縣市", ""));
        for (const item of data) citySelect.add(new Option(item.city, item.city));
        postalData = data;
        citySelect.disabled = false;
        cityHint.textContent = "選擇縣市後，再選擇鄉鎮市區。";
        document.getElementById("check-fields").disabled = false;
    } catch {
        citySelect.disabled = true;
        citySelect.replaceChildren(new Option("資料載入失敗", ""));
        cityHint.textContent = "地址資料載入失敗，請重新整理頁面後再試。";
    }
}

for (const field of fields) {
    field.addEventListener("input", () => {
        status.hidden = true;
        if (checkedOnce) {
            validateField(field);
            showFieldError(field);
            updateSummary();
        }
    });
}
applicationForm.addEventListener("submit", event => {
    event.preventDefault();
    if (postalData.length === 0) return;
    checkedOnce = true;
    status.hidden = true;
    for (const field of fields) {
        validateField(field);
        showFieldError(field);
    }
    if (!updateSummary()) {
        summary.focus();
        return;
    }
    status.textContent = "欄位檢查通過。目前尚未提供報名送出，資料未儲存。";
    status.hidden = false;
    status.focus();
});
applicationForm.noValidate = true;
loadPostalData();
