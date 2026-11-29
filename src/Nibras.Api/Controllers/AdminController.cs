using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Nibras.Api.Infrastructure;

namespace Nibras.Api.Controllers;

/// <summary>
/// هيكل بوابة الإدارة. نقاط الإدارة الفعلية (القسم 10.2) تُضاف في مراحلها؛
/// whoami تُثبت أن سياسة الدور + المصادقة الثنائية تعمل ويُبنى عليها اختبار الصلاحيات.
/// </summary>
[ApiController]
[Route("api/v1/admin")]
[Authorize(Policy = Policies.Admin)]
public sealed class AdminController : ControllerBase
{
    [HttpGet("whoami")]
    public IActionResult WhoAmI() => Ok(new
    {
        userId = User.FindFirst("sub")?.Value,
        roles = User.FindAll("role").Select(c => c.Value).ToArray()
    });
}
