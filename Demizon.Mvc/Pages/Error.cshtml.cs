using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Demizon.Mvc.Pages;

[ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
[IgnoreAntiforgeryToken]
public class ErrorModel : PageModel
{
    private const int CodeMaxLength = 10;

    public string? Code { get; private set; }

    public void OnGet(string? code)
    {
        // Anyone can write anything into the address, the page shows only what looks like a code.
        if (code is { Length: > 0 and <= CodeMaxLength } && code.All(char.IsAsciiLetterOrDigit))
            Code = code;
    }
}
