using Admissions.Web.Pages.Admin;
using ClosedXML.Excel;

namespace Admissions.Web.Reporting;

internal static class ApplicationListWorkbook
{
    internal static byte[] Create(string period, IReadOnlyList<IndexModel.Applicant> applicants)
    {
        using var workbook = new XLWorkbook();
        var sheet = workbook.Worksheets.Add("報名名單");
        string[] headers =
        [
            "招生期別", "報名編號", "姓名", "證件類型", "證件號碼", "性別", "出生日期",
            "手機號碼", "聯絡電話（市話）", "電子郵件", "地址", "緊急聯絡人", "緊急聯絡人關係",
            "緊急聯絡人市話", "緊急聯絡人手機", "第一志願", "第二志願", "第三志願",
            "報考資格", "學歷類型", "畢肄業學校", "畢肄業科系", "離校年月", "履歷方式",
            "文字履歷審核狀況", "整筆審核狀況", "審核備註", "送出時間（臺灣時間）"
        ];
        var allHeaders = headers.Concat(IndexModel.DocumentKinds.Select(item => item.Label + "審核狀況")).ToArray();
        for (var column = 0; column < allHeaders.Length; column++)
            sheet.Cell(1, column + 1).Value = allHeaders[column];
        var row = 2;
        foreach (var applicant in applicants)
        {
            var details = applicant.Details;
            string?[] values =
            [
                period, applicant.Id.ToString(), applicant.Name,
                details.IdentityType == "resident" ? "居留證" : "身分證", applicant.Identity,
                details.Sex == "male" ? "男" : "女", details.BirthDate.ToString("yyyy/MM/dd"),
                applicant.Mobile, details.Telephone, details.Email, details.Address,
                details.EmergencyName, details.EmergencyRelation, details.EmergencyTelephone, details.EmergencyMobile,
                details.Preferences.ElementAtOrDefault(0), details.Preferences.ElementAtOrDefault(1), details.Preferences.ElementAtOrDefault(2),
                details.Qualification, details.EducationType == "foreign" ? "國外學歷" : "國內學歷",
                details.School, details.SchoolDepartment, details.LeavingMonth?.ToString("yyyy-MM"),
                applicant.HasTextResume ? "文字履歷" : "檔案履歷",
                applicant.HasTextResume ? IndexModel.DocumentStatus(applicant.ResumeStatus) : "不適用",
                IndexModel.ApplicationStatus(applicant.ReviewStatus), applicant.Note,
                applicant.SubmittedAt.ToString("yyyy/MM/dd HH:mm:ss")
            ];
            var column = 1;
            // 全部以文字值寫入，保留電話前導零，考生輸入亦不會變成 Excel 公式。
            foreach (var value in values) sheet.Cell(row, column++).Value = value ?? "";
            foreach (var (kind, _) in IndexModel.DocumentKinds)
                sheet.Cell(row, column++).Value = DocumentStatus(applicant, kind);
            row++;
        }
        var range = sheet.Range(1, 1, row - 1, allHeaders.Length);
        range.Style.Alignment.Vertical = XLAlignmentVerticalValues.Top;
        range.Style.Alignment.WrapText = true;
        range.SetAutoFilter();
        sheet.Row(1).Style.Font.Bold = true;
        sheet.Row(1).Style.Font.FontColor = XLColor.White;
        sheet.Row(1).Style.Fill.BackgroundColor = XLColor.FromHtml("#223B51");
        sheet.Row(1).Height = 36;
        sheet.Columns(1, allHeaders.Length).Width = 22;
        sheet.Column(19).Width = 60;
        sheet.Column(27).Width = 50;
        sheet.Column(28).Width = 26;
        sheet.SheetView.FreezeRows(1);
        sheet.SheetView.FreezeColumns(3);
        using var output = new MemoryStream();
        workbook.SaveAs(output);
        return output.ToArray();
    }

    private static string DocumentStatus(IndexModel.Applicant applicant, string kind)
    {
        var applicable = kind switch
        {
            "resume" => !applicant.HasTextResume,
            "financial" or "chinese" => applicant.Details.IdentityType == "resident",
            "entry_exit" or "verified_education" => applicant.Details.EducationType == "foreign",
            _ => true
        };
        if (!applicable) return "不適用";
        return applicant.Documents.TryGetValue(kind, out var document)
            ? IndexModel.DocumentStatus(document.ReviewStatus) : "未繳交";
    }
}
