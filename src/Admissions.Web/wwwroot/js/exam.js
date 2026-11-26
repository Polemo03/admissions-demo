"use strict";

import { preferenceErrors } from "./preference-rules.mjs";
import { classifyIdentifier } from "./identity-rules.mjs";
import { setupIdCrops } from "./id-crop.mjs";
import { setupTranscriptPreviews } from "./transcript-previews.mjs?v=attachment-limits-1";

const applicationForm = document.getElementById("application-form");
const fields = [...applicationForm.querySelectorAll("input, select, textarea")].filter(field => field.type !== "hidden" && !field.closest(".crop-editor"));
const summary = document.getElementById("validation-summary");
const errorList = document.getElementById("validation-errors");
const status = document.getElementById("form-status");
const mergedTranscript = document.getElementById("merged-transcript");
const applicationReview = document.getElementById("application-review");
const reviewTranscript = document.getElementById("review-transcript");
const reviewStatus = document.getElementById("review-status");
const reviewSubmit = document.getElementById("review-submit");
const reviewBack = document.getElementById("review-back");
let reviewedBody = null;
applicationReview.addEventListener("close", () => {
    reviewedBody = null;
    if (applicationReview.returnValue !== "submitted")
        document.getElementById("check-fields").focus({ preventScroll: true });
});
applicationReview.addEventListener("cancel", event => {
    if (reviewSubmit.disabled) event.preventDefault();
});
let mergedTranscriptUrl = null;
function clearMergedTranscript() {
    reviewedBody = null;
    if (mergedTranscriptUrl) URL.revokeObjectURL(mergedTranscriptUrl);
    mergedTranscriptUrl = null;
    mergedTranscript.hidden = true;
    mergedTranscript.removeAttribute("href");
    reviewTranscript.removeAttribute("href");
}
setupTranscriptPreviews(document.getElementById("transcript"), document.getElementById("transcript-previews"), document.getElementById("transcript-count"));
const crops = setupIdCrops(() => {
    revision++;
    clearMergedTranscript();
    status.hidden = true;
    if (checkedOnce) {
        for (const field of [document.getElementById("id-front"), document.getElementById("id-back")]) {
            validateField(field);
            showFieldError(field);
        }
        updateSummary();
    }
});
const birthDate = document.getElementById("birth-date");
const identifier = document.getElementById("identifier");
const identifierStatus = document.getElementById("identifier-status");
const sex = document.getElementById("sex");
const educationType = document.getElementById("education-type");
const citySelect = document.getElementById("city");
const districtSelect = document.getElementById("district");
const postalCode = document.getElementById("postal-code");
const cityHint = document.getElementById("city-hint");
const qualificationSelect = document.getElementById("qualification");
const qualificationDetail = document.getElementById("qualification-hint");
const educationFields = document.getElementById("education-fields");
const educationInputs = [...educationFields.querySelectorAll("input")];
const qualificationsRequiringEducation = ["01", "02", "03", "04", "05", "06", "07", "09", "10"];
let postalData = [];
let departments = [];
const preferenceSelects = [...applicationForm.querySelectorAll("[data-preference]")];
const preferencesHint = document.getElementById("preferences-hint");
function updateCheckButton() {
    document.getElementById("check-fields").disabled = postalData.length === 0 || departments.length === 0;
}
const today = new Date();
birthDate.max = [today.getFullYear(), String(today.getMonth() + 1).padStart(2, "0"), String(today.getDate()).padStart(2, "0")].join("-");

function validateField(field) {
    field.setCustomValidity("");
    if (!field.willValidate) return true;
    if (field.required && !field.value.trim()) {
        field.setCustomValidity(`請${field.tagName === "SELECT" ? "選擇" : "填寫"}「${field.dataset.label}」。`);
    } else if (field.id === "id-front" || field.id === "id-back") {
        if (!crops.isConfirmed(field.id)) field.setCustomValidity("請選擇圖片並確認裁切。");
    } else if (field.type === "file") {
        const maximumFiles = Number(field.dataset.maxFiles ?? 1);
        if (field.files.length > maximumFiles) field.setCustomValidity(`「${field.dataset.label}」最多 ${maximumFiles} 份。`);
        else {
            const maximum = Number(field.dataset.maxMb);
            if ([...field.files].some(file => file.size === 0 || file.size > maximum * 1024 * 1024)) field.setCustomValidity(`檔案不得為空，且單檔不得超過 ${maximum} MB。`);
        }
    } else if (field === identifier) {
        const identity = classifyIdentifier(field.value);
        if (!identity) field.setCustomValidity("證件號碼格式或檢查碼錯誤。" );
        else if (sex.value && identity.sex !== sex.value) field.setCustomValidity("性別與證件號碼不一致。");
    } else if (field === educationType && field.value === "foreign" && classifyIdentifier(identifier.value)?.type !== "national") {
        field.setCustomValidity("國外學歷須使用有效格式的身分證字號。");
    } else if (field.dataset.preference !== undefined) {
        field.setCustomValidity(preferenceErrors(preferenceSelects.map(select => select.value), departments.map(item => item.id))[Number(field.dataset.preference)]);
    } else if (field.validity.badInput) {
        field.setCustomValidity(field.type === "month" ? "請輸入有效的離校年月。" : "請輸入有效的日期。");
    } else if (field.validity.typeMismatch) {
        field.setCustomValidity("請輸入有效的電子郵件格式。");
    } else if (field.validity.rangeOverflow) {
        field.setCustomValidity("出生日期不得晚於今天。");
    } else if (field.validity.patternMismatch) {
        field.setCustomValidity("離校年月請使用西元年與月份，例如 2026-06。");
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
    const errors = fields.filter(field => field.willValidate && !field.validity.valid)
        .map(field => [field, field.validationMessage]);
    if (!signatureError.hidden) errors.push([signature, signatureError.textContent]);
    for (const [field, message] of errors) {
        const item = document.createElement("li");
        const link = document.createElement("a");
        link.href = `#${field.id}`;
        link.textContent = message;
        link.addEventListener("click", event => {
            event.preventDefault();
            field.scrollIntoView({ block: "center" });
            field.focus({ preventScroll: true });
        });
        item.append(link);
        errorList.append(item);
    }
    summary.hidden = errors.length === 0;
    return errors.length === 0;
}

function openApplicationReview(body) {
    document.getElementById("review-name").textContent = body.get("applicant-name");
    const documentNumber = body.get("identifier").trim();
    document.getElementById("review-identifier").textContent = `${documentNumber.slice(0, 2)}••••••${documentNumber.slice(-2)}`;
    document.getElementById("review-qualification").textContent = qualificationSelect.selectedOptions[0].textContent;
    const preferences = preferenceSelects.filter(field => body.get(field.id))
        .map(field => field.selectedOptions[0].textContent);
    const attachments = fields.filter(field => field.type === "file" && body.has(field.id))
        .map(field => {
            const label = field.labels[0]?.textContent.trim().replace(/\s*\*$/, "") ?? field.dataset.label;
            if (field.id === "id-front" || field.id === "id-back") return `${label}（已裁切）`;
            return `${label}：${body.getAll(field.id).map(file => file.name).join("、")}`;
        });
    if (body.get("resume-mode") === "text") attachments.push("自傳（線上填寫）");
    attachments.push("切結書（已簽名）");
    for (const [listId, entries] of [["review-preferences", preferences], ["review-attachments", attachments]]) {
        const items = entries.map(text => {
            const item = document.createElement("li");
            item.textContent = text;
            return item;
        });
        document.getElementById(listId).replaceChildren(...items);
    }
    reviewTranscript.href = mergedTranscriptUrl;
    reviewTranscript.textContent = mergedTranscript.textContent;
    // 確認視窗內重試沿用同一個識別碼；返回修改並重新檢查才產生新碼。
    body.set("submission-key", crypto.randomUUID());
    reviewedBody = body;
    reviewStatus.hidden = true;
    applicationReview.returnValue = "";
    applicationReview.showModal();
}

reviewSubmit.addEventListener("click", async () => {
    if (!reviewedBody || reviewSubmit.disabled) return;
    reviewSubmit.disabled = reviewBack.disabled = true;
    reviewStatus.textContent = "正在送出報名，請稍候。";
    reviewStatus.hidden = false;
    try {
        const response = await fetch("/Exam?handler=Submit", { method: "POST", body: reviewedBody });
        const result = await response.json();
        if (!response.ok) {
            if (result?.errors) {
                applicationReview.close("submitted");
                clearMergedTranscript();
                showServerErrors(result.errors);
                status.textContent = result.message;
                status.hidden = false;
                return;
            }
            reviewStatus.textContent = result?.message || "正式送出未完成，請查詢本次報名結果。";
            return;
        }
        if (typeof result?.redirectUrl !== "string" || !result.redirectUrl.startsWith("/MyApplication?")) {
            reviewStatus.textContent = "未取得報名完成頁，可留在此視窗再次按「確定送出」。";
            return;
        }
        window.location.assign(result.redirectUrl);
    } catch {
        reviewStatus.textContent = "沒有收到報名結果，可留在此視窗再按一次「確定送出」查詢。";
    } finally {
        reviewSubmit.disabled = reviewBack.disabled = false;
    }
});

function showServerErrors(errors) {
    for (const [id, message] of Object.entries(errors ?? {})) {
        if (id === signature.id) { setSignatureError(message); continue; }
        const field = fields.find(item => item.id === id);
        if (field) { field.setCustomValidity(message); showFieldError(field); }
    }
    if (!updateSummary()) errorList.querySelector("a")?.click();
}

let checkedOnce = false;
function updateDocuments() {
    const resident = classifyIdentifier(identifier.value)?.type === "resident";
    document.getElementById("id-front-label").textContent = `${resident ? "居留證" : "身分證"}正面 *`;
    document.getElementById("id-back-label").textContent = `${resident ? "居留證" : "身分證"}反面 *`;
    for (const [selector, enabled] of [[".conditional-resident", resident], [".conditional-foreign", educationType.value === "foreign"], ["#resume-file-area", document.getElementById("resume-mode").value === "file"], ["#resume-text-area", document.getElementById("resume-mode").value === "text"]]) {
        for (const area of document.querySelectorAll(selector)) {
            area.hidden = !enabled;
            for (const field of area.querySelectorAll("input, textarea")) {
                field.disabled = !enabled;
                field.required = enabled && field.dataset.optional !== "true";
                if (checkedOnce) { validateField(field); showFieldError(field); }
            }
        }
    }
    if (checkedOnce) updateSummary();
}
function updateIdentity() {
    const identity = classifyIdentifier(identifier.value);
    const hasValue = identifier.value.trim().length > 0;
    identifierStatus.textContent = !hasValue ? "" : identity ? `✓ ${identity.type === "national" ? "身分證" : "居留證"}` : "✕ 無效證件";
    identifierStatus.className = `identifier-status ${!hasValue ? "" : identity ? "valid" : "invalid"}`;
    educationType.options[2].disabled = identity?.type !== "national";
    if (educationType.options[2].disabled && educationType.value === "foreign") educationType.value = "";
    updateDocuments();
    if (checkedOnce) {
        for (const field of [identifier, educationType]) {
            validateField(field);
            showFieldError(field);
        }
        updateSummary();
    }
}
identifier.addEventListener("input", updateIdentity);
identifier.addEventListener("change", () => { identifier.value = identifier.value.trim().toUpperCase(); updateIdentity(); });
sex.addEventListener("change", updateIdentity);
educationType.addEventListener("change", updateDocuments);
document.getElementById("resume-mode").addEventListener("change", updateDocuments);
updateDocuments();

const signature = document.getElementById("signature");
const signatureContext = signature.getContext("2d");
const signatureError = document.getElementById("signature-error");
const missingSignature = signatureError.textContent;
let signing = false;
let signed = false;
function setSignatureError(message) {
    signatureError.textContent = message;
    signatureError.hidden = !message;
    signature.setAttribute("aria-invalid", String(Boolean(message)));
    if (message) signature.setAttribute("aria-describedby", signatureError.id);
    else signature.removeAttribute("aria-describedby");
}
function signatureChanged() {
    // Canvas 不會觸發表單的 input 事件，簽名變更要另外讓舊的檢查結果失效。
    revision++;
    clearMergedTranscript();
    status.hidden = true;
    const hadError = !signatureError.hidden;
    setSignatureError(checkedOnce && !signed ? missingSignature : "");
    if (checkedOnce && (hadError || !signatureError.hidden)) updateSummary();
}
function signaturePoint(event) {
    const rect = signature.getBoundingClientRect();
    return [(event.clientX - rect.left) * signature.width / rect.width, (event.clientY - rect.top) * signature.height / rect.height];
}
signature.addEventListener("pointerdown", event => {
    signing = true;
    signature.setPointerCapture(event.pointerId);
    signatureContext.beginPath();
    signatureContext.moveTo(...signaturePoint(event));
});
signature.addEventListener("pointermove", event => {
    if (!signing) return;
    signatureContext.lineWidth = 3;
    signatureContext.lineCap = "round";
    signatureContext.lineTo(...signaturePoint(event));
    signatureContext.stroke();
    signed = true;
    signatureChanged();
});
signature.addEventListener("pointerup", () => { signing = false; });
signature.addEventListener("pointercancel", () => { signing = false; });
document.getElementById("clear-signature").addEventListener("click", () => {
    signatureContext.clearRect(0, 0, signature.width, signature.height);
    signed = false;
    signatureChanged();
});
function updateEducationFields() {
    const required = qualificationsRequiringEducation.includes(qualificationSelect.value);
    educationFields.hidden = !required;
    qualificationDetail.textContent = qualificationSelect.value
        ? qualificationSelect.selectedOptions[0].textContent
        : "請先選擇報考資格。";
    for (const field of educationInputs) {
        field.disabled = !required;
        field.required = required;
        if (checkedOnce || !required) {
            validateField(field);
            showFieldError(field);
        }
    }
    status.hidden = true;
    if (checkedOnce) {
        validateField(qualificationSelect);
        showFieldError(qualificationSelect);
        updateSummary();
    }
}
qualificationSelect.addEventListener("change", updateEducationFields);
updateEducationFields();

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
        updateCheckButton();
    } catch {
        citySelect.disabled = true;
        citySelect.replaceChildren(new Option("資料載入失敗", ""));
        cityHint.textContent = "地址資料載入失敗，請重新整理頁面後再試。";
    }
}

async function loadDepartments() {
    try {
        const response = await fetch("/api/departments", { cache: "no-store" });
        if (!response.ok) throw new Error("Department data unavailable");
        const data = await response.json();
        if (!Array.isArray(data) || data.length === 0 ||
            data.some(item => !item || typeof item.id !== "string" || !item.id.trim() || typeof item.name !== "string" || !item.name.trim()) ||
            new Set(data.map(item => item.id)).size !== data.length) throw new Error("Invalid department data");
        departments = data;
        for (const select of preferenceSelects) {
            select.replaceChildren(new Option(select.required ? "請選擇系所" : "不選填", ""));
            for (const item of departments) select.add(new Option(item.name, item.id));
            select.disabled = false;
        }
        preferencesHint.textContent = "以下為本次 Demo 的示範系所，不代表正式招生名額。";
        updateCheckButton();
    } catch {
        for (const select of preferenceSelects) {
            select.disabled = true;
            select.replaceChildren(new Option("資料載入失敗", ""));
        }
        preferencesHint.textContent = "系所資料載入失敗，請重新整理頁面後再試。";
    }
}

for (const select of preferenceSelects) {
    select.addEventListener("change", () => {
        status.hidden = true;
        if (checkedOnce) {
            for (const field of preferenceSelects) {
                validateField(field);
                showFieldError(field);
            }
            updateSummary();
        }
    });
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
let revision = 0;
applicationForm.addEventListener("input", () => { revision++; clearMergedTranscript(); });
applicationForm.addEventListener("change", () => { revision++; clearMergedTranscript(); });
applicationForm.addEventListener("submit", async event => {
    event.preventDefault();
    if (postalData.length === 0 || departments.length === 0) return;
    checkedOnce = true;
    clearMergedTranscript();
    status.hidden = true;
    for (const field of fields) {
        validateField(field);
        showFieldError(field);
    }
    setSignatureError(signed ? "" : missingSignature);
    if (!updateSummary()) {
        errorList.querySelector("a")?.click();
        return;
    }
    const button = document.getElementById("check-fields");
    const requestRevision = revision;
    button.disabled = true;
    status.textContent = "正在傳送並檢查資料與附件，請稍候。";
    status.hidden = false;
    try {
        const body = new FormData();
        const signatureFile = await new Promise(resolve => signature.toBlob(resolve, "image/png"));
        if (!signatureFile) {
            status.hidden = true;
            setSignatureError("簽名圖片無法產生，請清除後重新簽名。");
            updateSummary();
            errorList.querySelector("a")?.click();
            return;
        }
        body.append("signature", signatureFile, "signature.png");
        // 證件只傳裁切結果；其他附件只傳目前啟用欄位，避免夾帶切換選項前的舊檔。
        for (const field of fields) if (!field.disabled && field.type !== "file") body.append(field.id, field.value);
        for (const id of ["id-front", "id-back"]) body.append(id, await crops.getFile(id));
        for (const field of fields) {
            if (field.disabled || field.type !== "file" || ["id-front", "id-back"].includes(field.id)) continue;
            for (const file of field.files) body.append(field.id, file);
        }
        const maximumTotalMb = Number(applicationForm.dataset.maxAttachmentMb);
        if ([...body.values()].filter(value => value instanceof Blob).reduce((sum, file) => sum + file.size, 0) > maximumTotalMb * 1024 * 1024) {
            const field = document.getElementById("transcript");
            field.setCustomValidity(`所有附件合計不得超過 ${maximumTotalMb} MB。`);
            showFieldError(field);
            updateSummary();
            errorList.querySelector("a")?.click();
            status.textContent = "請減少附件總大小後重新檢查。";
            return;
        }
        body.append("flow", document.getElementById("flow").value);
        body.append("__RequestVerificationToken", applicationForm.querySelector('[name="__RequestVerificationToken"]').value);
        const response = await fetch("/Exam?handler=Check", { method: "POST", body });
        if (response.status === 413 || response.status === 400) throw new Error("附件大小或送出格式不符，請確認各欄位上限，必要時重新整理後重試。");
        // 成功時接收 PDF 二進位內容，錯誤時仍沿用 JSON 欄位錯誤，避免把大 PDF 轉成 Base64。
        const result = response.ok && response.headers.get("Content-Type")?.startsWith("application/pdf")
            ? { pdf: await response.blob(), pages: response.headers.get("X-Transcript-Pages"), message: "資料、附件及簽名檢查通過。可在成績單區下載合併 PDF。報名資料未儲存。" }
            : await response.json();
        if (revision !== requestRevision) {
            status.textContent = "資料已變更，請重新檢查。";
        } else {
            if (result.pdf) {
                // 只有這次請求通過後端檢查，而且表單未再變更，才顯示確認視窗。
                mergedTranscriptUrl = URL.createObjectURL(result.pdf);
                mergedTranscript.href = mergedTranscriptUrl;
                mergedTranscript.textContent = `下載合併成績單（${result.pages} 頁）`;
                mergedTranscript.hidden = false;
                openApplicationReview(body);
            }
            status.textContent = result.message ?? "後端檢查失敗，請重新整理後重試。";
            showServerErrors(result.errors);
        }
    } catch (error) {
        status.textContent = error.message.startsWith("附件大小或送出格式不符") ? error.message : "後端檢查未完成，資料未儲存，請稍後重試。";
    } finally {
        button.disabled = false;
    }
    status.hidden = false;
    if (!applicationReview.open && summary.hidden) status.focus();
});
applicationForm.noValidate = true;
loadPostalData();
loadDepartments();
