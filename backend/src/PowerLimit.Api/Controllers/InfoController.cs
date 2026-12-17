using System.Reflection;
using Microsoft.AspNetCore.Mvc;

namespace PowerLimit.Api.Controllers;

/// <summary>
/// Сведения о сервисе — фронту удобно проверять, что бэкенд доступен и какой версии.
/// </summary>
[ApiController]
[Route("api/info")]
public class InfoController(IWebHostEnvironment env) : ControllerBase
{
    [HttpGet]
    public ActionResult<ServiceInfo> Get() => new ServiceInfo(
        Name: "PowerLimit API",
        Version: Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "unknown",
        Environment: env.EnvironmentName,
        ServerTimeUtc: DateTimeOffset.UtcNow);
}

public record ServiceInfo(string Name, string Version, string Environment, DateTimeOffset ServerTimeUtc);
