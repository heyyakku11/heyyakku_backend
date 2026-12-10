using Microsoft.AspNetCore.Mvc.Filters;
using Yakku.Application.Diagnostics;

namespace Yakku.API.Diagnostics
{
    /// <summary>
    /// Marks the MVC pipeline boundaries of a verify action: controller activation (DI, including the request's
    /// DbContext) and model binding, the action body, and response serialization. Observes only; no-op unless the
    /// request is being timed.
    /// </summary>
    [AttributeUsage(AttributeTargets.Method)]
    public sealed class AuthPerfPhasesAttribute : Attribute, IAsyncResourceFilter, IAsyncActionFilter, IAsyncResultFilter
    {
        public async Task OnResourceExecutionAsync(ResourceExecutingContext context, ResourceExecutionDelegate next)
        {
            AuthPerf.MarkPhase(AuthPerfPhase.ResourceStart);
            await next();
            AuthPerf.MarkPhase(AuthPerfPhase.ResourceEnd);
        }

        public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
        {
            AuthPerf.MarkPhase(AuthPerfPhase.ActionStart);
            await next();
            AuthPerf.MarkPhase(AuthPerfPhase.ActionEnd);
        }

        public async Task OnResultExecutionAsync(ResultExecutingContext context, ResultExecutionDelegate next)
        {
            AuthPerf.MarkPhase(AuthPerfPhase.ResultStart);
            await next();
            AuthPerf.MarkPhase(AuthPerfPhase.ResultEnd);
        }
    }
}
