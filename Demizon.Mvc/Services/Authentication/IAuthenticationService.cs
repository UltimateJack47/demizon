namespace Demizon.Mvc.Services.Authentication;

public interface IAuthenticationService
{
    Task Login(HttpContext context);
    Task Logout(HttpContext context);
}
