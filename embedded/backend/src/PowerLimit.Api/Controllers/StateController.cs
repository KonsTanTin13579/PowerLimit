using Microsoft.AspNetCore.Mvc;
using PowerLimit.Api.Telemetry;
using PowerLimit.Api.Storage;

namespace PowerLimit.Api.Controllers;

[ApiController]
[Route("api/state")]
public sealed class StateController(DeviceTelemetry telemetry, DeviceLimits limits) : ControllerBase
{
    [HttpGet]
    public async Task<DeviceState> Get(CancellationToken token) => telemetry.Read(await limits.GetAsync(token));
}
