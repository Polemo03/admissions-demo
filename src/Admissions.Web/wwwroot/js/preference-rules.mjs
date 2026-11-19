// 純前端預覽規則；正式送出時仍須由伺服器驗證活動與系所。
export function preferenceErrors(selected, allowedIds) {
    const seen = new Set();
    let gap = false;
    return selected.map((id, index) => {
        if (!id) {
            gap = true;
            return index === 0 ? "請選擇「第一志願」。" : "";
        }
        if (!allowedIds.includes(id)) return "請選擇本次活動提供的系所。";
        if (gap) return "志願不可跳號，請先選填前面的志願或清除此項。";
        if (seen.has(id)) return "志願不可重複，請選擇其他系所。";
        seen.add(id);
        return "";
    });
}
