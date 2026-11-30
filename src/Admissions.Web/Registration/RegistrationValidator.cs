using System.Globalization;
using System.Text.RegularExpressions;

namespace Admissions.Web.Registration;

public static class RegistrationValidator
{
    public const int MaxResumeParagraphLength = 10000;

    public static bool IsValidResumeParagraph(string value, bool required) =>
        value.Length <= MaxResumeParagraphLength && (!required || value.Length > 0);

    public static Dictionary<string, string> Validate(IReadOnlyDictionary<string, string> data, IReadOnlySet<string> departments, IReadOnlyDictionary<string, string> addresses, DateOnly today)
    {
        // 不信任前端的必填、隱藏及選單限制，依伺服器資料重新檢查。
        var errors = new Dictionary<string, string>();
        string Value(string key) => data.GetValueOrDefault(key, "").Trim();
        void Error(string key, string message) => errors.TryAdd(key, message);
        var required = new Dictionary<string, int> {
            ["applicant-name"]=50,["identifier"]=10,["sex"]=10,["birth-date"]=10,["mobile"]=30,["email"]=100,
            ["city"]=30,["district"]=30,["address"]=200,["emergency-name"]=50,["emergency-relation"]=20,
            ["emergency-telephone"]=30,["emergency-mobile"]=30,["education-type"]=10,["qualification"]=2
        };
        foreach (var (key, maximum) in required)
            if (Value(key).Length == 0 || Value(key).Length > maximum) Error(key, $"此欄位必填，且不得超過 {maximum} 個字元。");
        var identity = ClassifyIdentifier(Value("identifier"));
        if (identity is null) Error("identifier", "證件號碼格式或檢查碼錯誤。");
        if (Value("sex") is not ("male" or "female")) Error("sex", "請選擇有效性別。");
        else if (identity is not null && identity.Value.Sex != Value("sex")) Error("identifier", "性別與證件號碼不一致。");
        if (!DateOnly.TryParseExact(Value("birth-date"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var birth) || birth > today)
            Error("birth-date", "請填寫有效且不晚於今天的出生日期。");
        foreach (var key in new[] { "telephone", "mobile", "emergency-telephone", "emergency-mobile" })
            if (Value(key).Length > 0 && !Regex.IsMatch(Value(key), @"\A[+0-9() .-]{6,30}\z")) Error(key, "電話格式不正確。");
        if (!System.Net.Mail.MailAddress.TryCreate(Value("email"), out var email) || email.Address != Value("email")) Error("email", "電子郵件格式不正確。");
        if (!addresses.TryGetValue(Value("city") + "/" + Value("district"), out var postal) || postal != Value("postal-code")) Error("district", "縣市、行政區或郵遞區號不符。");
        if (!new[] { "父親", "母親", "配偶", "兄弟姊妹", "其他" }.Contains(Value("emergency-relation"))) Error("emergency-relation", "請選擇有效關係。");
        if (Value("education-type") is not ("domestic" or "foreign")) Error("education-type", "請選擇學歷類型。");
        else if (Value("education-type") == "foreign" && identity?.Type != "national") Error("education-type", "國外學歷須使用有效格式的身分證字號。");
        if (!QualificationOptions.Labels.ContainsKey(Value("qualification"))) Error("qualification", "報考資格不正確。");
        if (RequiresEducationDetails(Value("qualification")))
        {
            foreach (var key in new[] { "school-name", "school-department" })
                if (Value(key).Length == 0 || Value(key).Length > 100) Error(key, "請填寫 100 字以內的學歷資料。");
            if (!DateOnly.TryParseExact(Value("leaving-month") + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)) Error("leaving-month", "離校年月格式不正確。");
        }
        var seen = new HashSet<string>();
        // 志願須屬於目前學期啟用系所，且連續、不重複。
        var gap = false;
        for (var i = 1; i <= 3; i++)
        {
            var key = "preference-" + i;
            var code = Value(key);
            if (code.Length == 0) { gap = true; if (i == 1) Error(key, "第一志願必填。"); continue; }
            if (!departments.Contains(code)) Error(key, "請選擇目前學期開放的系所。");
            else if (gap) Error(key, "志願不可跳號。");
            else if (!seen.Add(code)) Error(key, "志願不可重複。");
        }
        if (Value("resume-mode") is not ("file" or "text")) Error("resume-mode", "請選擇自傳填寫方式。");
        if (Value("resume-mode") == "text")
            foreach (var key in new[] { "resume-1", "resume-2", "resume-3" })
                if (!IsValidResumeParagraph(Value(key), key != "resume-3")) Error(key, "前兩段必填，每段至多 10000 字。");
        return errors;
    }

    internal static bool RequiresEducationDetails(string qualification)
        => qualification is "01" or "02" or "03" or "04" or "05" or "06" or "07" or "09" or "10";

    public static (string Type, string Sex)? ClassifyIdentifier(string input)
    {
        var value = input.Trim().ToUpperInvariant();
        var old = Regex.IsMatch(value, @"\A[A-Z][ABCD][0-9]{8}\z");
        var national = Regex.IsMatch(value, @"\A[A-Z][12][0-9]{8}\z");
        if (!old && !national && !Regex.IsMatch(value, @"\A[A-Z][89][0-9]{8}\z")) return null;
        int Code(char c) => "ABCDEFGHJKLMNPQRSTUVXYWZIO".IndexOf(c) + 10;
        // 英文碼轉數字後加權；舊式第二碼英文只取對應值個位數。
        var first = Code(value[0]);
        var sum = first / 10 + first % 10 * 9 + (old ? Code(value[1]) % 10 : value[1] - '0') * 8;
        for (var i = 2; i < 10; i++) sum += (value[i] - '0') * (i == 9 ? 1 : 9 - i);
        if (sum % 10 != 0) return null;
        return (national ? "national" : "resident", (old ? "AC" : "18").Contains(value[1]) ? "male" : "female");
    }
}
