export function setupIdCrops(onChange) {
    const states = new Map();
    for (const container of document.querySelectorAll(".id-crop")) {
        const input = container.querySelector('input[type="file"]');
        const editor = container.querySelector(".crop-editor");
        const result = container.querySelector(".crop-result");
        const preview = container.querySelector(".crop-preview");
        const canvas = container.querySelector(".crop-image");
        const box = container.querySelector(".crop-box");
        const message = container.querySelector(".crop-message");
        const controls = ["left", "top", "right", "bottom"].map(name => container.querySelector(`.crop-${name}`));
        const state = { confirmed: false, output: null, image: null, angle: 0, selection: [5, 5, 95, 95], version: 0 };
        states.set(input.id, state);
        function drawBox() {
            const [left, top, right, bottom] = state.selection;
            Object.assign(box.style, { left: `${left}%`, top: `${top}%`, width: `${right - left}%`, height: `${bottom - top}%` });
            controls.forEach((control, index) => { control.value = Math.round(state.selection[index]); });
        }
        function drawImage() {
            const image = state.image;
            const rotated = Math.abs(state.angle % 180) === 90;
            const scale = Math.min(1, 1600 / Math.max(image.naturalWidth, image.naturalHeight));
            const width = Math.max(1, Math.round(image.naturalWidth * scale));
            const height = Math.max(1, Math.round(image.naturalHeight * scale));
            canvas.width = rotated ? height : width;
            canvas.height = rotated ? width : height;
            const ctx = canvas.getContext("2d");
            ctx.translate(canvas.width / 2, canvas.height / 2);
            ctx.rotate(state.angle * Math.PI / 180);
            ctx.drawImage(image, -width / 2, -height / 2, width, height);
            state.selection = [5, 5, 95, 95];
            drawBox();
        }
        function setMessage(text) { message.textContent = text; message.hidden = !text; }
        input.addEventListener("change", () => {
            const version = ++state.version;
            state.confirmed = false;
            state.output = null;
            state.image = null;
            editor.hidden = true;
            result.hidden = true;
            preview.removeAttribute("src");
            setMessage("");
            onChange();
            const file = input.files[0];
            if (!file) return;
            if (!["image/jpeg", "image/png"].includes(file.type) || file.size > 10 * 1024 * 1024) {
                editor.hidden = false;
                canvas.hidden = true;
                box.hidden = true;
                setMessage("請選擇 10 MB 以內的 JPG 或 PNG 圖片。");
                return;
            }
            const url = URL.createObjectURL(file);
            const image = new Image();
            image.onload = () => {
                URL.revokeObjectURL(url);
                if (version !== state.version) return;
                state.image = image;
                state.angle = 0;
                canvas.hidden = false;
                box.hidden = false;
                editor.hidden = false;
                drawImage();
            };
            image.onerror = () => {
                URL.revokeObjectURL(url);
                if (version !== state.version) return;
                editor.hidden = false;
                canvas.hidden = true;
                box.hidden = true;
                setMessage("圖片無法讀取，請重新選擇。");
            };
            image.src = url;
        });
        controls.forEach(control => control.addEventListener("change", () => {
            const values = controls.map(item => Number(item.value));
            if (controls.some(item => item.value === "") || values.some(value => !Number.isFinite(value) || value < 0 || value > 100) || values[2] - values[0] < 2 || values[3] - values[1] < 2) {
                setMessage("請輸入 0 至 100 的邊界，右邊界及下邊界至少須比左邊界及上邊界大 2。");
                return;
            }
            state.selection = values;
            setMessage("");
            drawBox();
        }));
        for (const [selector, amount] of [[".crop-rotate-left", -90], [".crop-rotate-right", 90]]) {
            container.querySelector(selector).addEventListener("click", () => { if (state.image) { state.angle += amount; setMessage(""); drawImage(); } });
        }
        box.addEventListener("pointerdown", event => {
            event.preventDefault();
            const rect = canvas.getBoundingClientRect();
            const startX = event.clientX, startY = event.clientY;
            const original = [...state.selection];
            const corner = event.target.dataset.corner || "move";
            box.setPointerCapture(event.pointerId);
            function move(e) {
                const dx = (e.clientX - startX) * 100 / rect.width;
                const dy = (e.clientY - startY) * 100 / rect.height;
                let [l, t, r, b] = original;
                if (corner === "move") {
                    const x = Math.max(-l, Math.min(100-r, dx));
                    const y = Math.max(-t, Math.min(100-b, dy));
                    l += x; r += x; t += y; b += y;
                } else {
                    if (corner.includes("w")) l = Math.max(0, Math.min(r-2, l+dx));
                    if (corner.includes("e")) r = Math.min(100, Math.max(l+2, r+dx));
                    if (corner.includes("n")) t = Math.max(0, Math.min(b-2, t+dy));
                    if (corner.includes("s")) b = Math.min(100, Math.max(t+2, b+dy));
                }
                state.selection = [l,t,r,b];
                setMessage(""); drawBox();
            }
            function end() { box.removeEventListener("pointermove", move); box.removeEventListener("pointerup", end); box.removeEventListener("pointercancel", end); }
            box.addEventListener("pointermove", move);
            box.addEventListener("pointerup", end);
            box.addEventListener("pointercancel", end);
        });
        container.querySelector(".crop-confirm").addEventListener("click", () => {
            if (!state.image || !message.hidden) return;
            const [l,t,r,b] = state.selection;
            const output = document.createElement("canvas");
            output.width = Math.max(1, Math.round(canvas.width * (r-l)/100));
            output.height = Math.max(1, Math.round(canvas.height * (b-t)/100));
            output.getContext("2d").drawImage(canvas, canvas.width*l/100, canvas.height*t/100, canvas.width*(r-l)/100, canvas.height*(b-t)/100, 0, 0, output.width, output.height);
            preview.src = output.toDataURL("image/png");
            state.output = output;
            state.confirmed = true;
            editor.hidden = true;
            result.hidden = false;
            onChange();
        });
        container.querySelector(".crop-edit").addEventListener("click", () => {
            state.confirmed = false;
            result.hidden = true;
            editor.hidden = false;
            onChange();
        });
    }
    return {
        isConfirmed: id => states.get(id)?.confirmed === true,
        async getFile(id) {
            const state = states.get(id);
            if (!state?.confirmed || !state.output) throw new Error("請先確認裁切。");
            const output = state.output;
            const blob = await new Promise(resolve => output.toBlob(resolve, "image/png"));
            if (!blob || !state.confirmed || state.output !== output) throw new Error("裁切結果已變更。");
            return new File([blob], `${id}.png`, { type: "image/png" });
        }
    };
}
