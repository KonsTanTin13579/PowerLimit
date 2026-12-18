using Microsoft.AspNetCore.Mvc;
using PowerLimit.Api.Storage;
using PowerLimit.Api.Telemetry;
using System.ComponentModel.DataAnnotations;

namespace PowerLimit.Api.Controllers;

[ApiController]
[Route("api/history")]
public sealed class HistoryController(ReadingStore store, DeviceTelemetry telemetry) : ControllerBase
{
    [HttpGet("warnings")]
    public async Task<ActionResult<WarningPage>> Warnings(long? beforeId, [Range(1, 1000)] int limit = 100,
        CancellationToken token = default)
    {
        if (beforeId <= 0)
        {
            ModelState.AddModelError(nameof(beforeId), "Курсор должен быть положительным.");
            return ValidationProblem(ModelState);
        }
        return await store.WarningHistoryAsync(telemetry.DeviceId, beforeId, limit, token);
    }

    [HttpGet]
    [ProducesResponseType<HistoryPage>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<HistoryPage>> Get(DateTimeOffset? from, DateTimeOffset? to,
        string? status, long? beforeId, [Range(1, 1000)] int limit = 100, CancellationToken token = default)
    {
        if (from >= to)
            ModelState.AddModelError(nameof(from), "Начало периода должно быть раньше конца.");
        if (status is not (null or "ok" or "error"))
            ModelState.AddModelError(nameof(status), "Допустимые значения: ok и error.");
        if (beforeId <= 0)
            ModelState.AddModelError(nameof(beforeId), "Курсор должен быть положительным.");
        if (!ModelState.IsValid)
            return ValidationProblem(ModelState);

        return await store.ReadHistoryAsync(telemetry.DeviceId, from, to, status, beforeId, limit, token);
    }
}
