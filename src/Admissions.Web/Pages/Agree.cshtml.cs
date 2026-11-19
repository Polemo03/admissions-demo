using Admissions.Web.Registration;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Admissions.Web.Pages;

public class AgreeModel(IConfiguration config) : PageModel
{
    public IActionResult OnPost()
    {
        if (Request.Form["consent"] != "true")
        {
            ViewData["ConsentError"] = "請先勾選同意個資告知。";
            return Page();
        }
        // 每個填表流程分別記錄同意，不以單一全域旗標覆蓋其他分頁。
        var flow = ConsentFlow.Create(HttpContext.Session, config["Admissions:Semester"] ?? "DEMO");
        return RedirectToPage("/Exam", new { flow });
    }
}
