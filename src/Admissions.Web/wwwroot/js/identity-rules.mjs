const codes = { A:10, B:11, C:12, D:13, E:14, F:15, G:16, H:17, I:34, J:18, K:19, L:20, M:21, N:22, O:35, P:23, Q:24, R:25, S:26, T:27, U:28, V:29, W:32, X:30, Y:31, Z:33 };

export function classifyIdentifier(input) {
    const value = input.trim().toUpperCase();
    const national = /^[A-Z][12]\d{8}$/.test(value);
    const modern = /^[A-Z][89]\d{8}$/.test(value);
    const old = /^[A-Z][ABCD]\d{8}$/.test(value);
    if (!national && !modern && !old) return null;
    const code = codes[value[0]];
    const second = old ? codes[value[1]] % 10 : Number(value[1]);
    const digits = [Math.floor(code / 10), code % 10, second, ...value.slice(2).split("").map(Number)];
    const weights = [1,9,8,7,6,5,4,3,2,1,1];
    if (digits.reduce((sum, digit, i) => sum + digit * weights[i], 0) % 10 !== 0) return null;
    return { type: national ? "national" : "resident", sex: (old ? "AC".includes(value[1]) : "18".includes(value[1])) ? "male" : "female" };
}
