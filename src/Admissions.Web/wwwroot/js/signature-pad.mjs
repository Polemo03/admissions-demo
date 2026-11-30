export function setupSignaturePad(canvas, clearButton, onChange = () => {}) {
    const context = canvas.getContext("2d");
    let signing = false;
    let signed = false;

    function point(event) {
        const rect = canvas.getBoundingClientRect();
        return [(event.clientX - rect.left) * canvas.width / rect.width,
            (event.clientY - rect.top) * canvas.height / rect.height];
    }

    canvas.addEventListener("pointerdown", event => {
        signing = true;
        canvas.setPointerCapture(event.pointerId);
        context.beginPath();
        context.moveTo(...point(event));
    });
    canvas.addEventListener("pointermove", event => {
        if (!signing) return;
        context.lineWidth = 3;
        context.lineCap = "round";
        context.lineTo(...point(event));
        context.stroke();
        signed = true;
        onChange(signed);
    });
    canvas.addEventListener("pointerup", () => { signing = false; });
    canvas.addEventListener("pointercancel", () => { signing = false; });
    clearButton.addEventListener("click", () => {
        context.clearRect(0, 0, canvas.width, canvas.height);
        signed = false;
        onChange(signed);
    });

    return { get signed() { return signed; } };
}
