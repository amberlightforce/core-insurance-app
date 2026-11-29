using System.Xml;
using CoreIns.Platform.Contracts.Api;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CoreIns.Platform.Time;

/// <summary>REST facade of the platform time service (BO-PLT-09): <c>plt.Time.now</c>, the instant the platform works with (the dev clock offset is applied in non-production).</summary>
[ApiController]
[Route("api/plt/v1")]
internal sealed class TimeController(IClock clock) : ControllerBase
{
    /// <summary>plt.Time.now.</summary>
    [HttpGet("time/now")]
    [Authorize(Policy = "plt.Time.now")]
    public ActionResult<TimeNowResponse> Now()
    {
        var now = clock.Now;
        var raw = now - SystemClock.Instance.Now;
        var offset = TimeSpan.FromTicks(raw.Ticks / TimeSpan.TicksPerSecond * TimeSpan.TicksPerSecond);
        return new TimeNowResponse { Instant = now.ToString(), Offset = XmlConvert.ToString(offset), Shifted = offset != TimeSpan.Zero };
    }
}
