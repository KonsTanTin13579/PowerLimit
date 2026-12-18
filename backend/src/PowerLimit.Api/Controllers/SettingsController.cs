using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PowerLimit.Api.Storage;

namespace PowerLimit.Api.Controllers;

public sealed record LimitSettings(double LimitA);

[ApiController]
[Route("api/settings")]
public sealed class SettingsController(DeviceLimits limits) : ControllerBase
{
    [HttpGet]
    public async Task<LimitSettings> Get(CancellationToken token) =>
        new(await limits.GetAsync(token));

    [HttpPut]
    [Authorize(Roles = "Operator")]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<LimitSettings>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<LimitSettings>> Put(LimitSettings settings, CancellationToken token)
    {
        if (!double.IsFinite(settings.LimitA) || settings.LimitA <= 0)
        {
            ModelState.AddModelError("limitA", "Лимит должен быть конечным числом больше нуля в амперах.");
            return ValidationProblem(ModelState);
        }
        await limits.SetAsync(settings.LimitA, token);
        return settings;
    }
}
