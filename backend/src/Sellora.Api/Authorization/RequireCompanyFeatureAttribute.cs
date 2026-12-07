using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Sellora.Domain.Abstractions;

namespace Sellora.Api.Authorization;

/// <summary>
/// GS-D15: the endpoint exists only for companies that enabled <see cref="FeatureCode"/> in the platform console. Otherwise 403 ProblemDetails
/// <c>code = feature_disabled</c>. Runs as an action filter (after authentication, the company middleware and authorization), reading the
/// 30 s cached flag of the current company; a request without a company context is refused the same way (fail closed).
/// </summary>
[AttributeUsage(AttributeTargets.Method | AttributeTargets.Class, AllowMultiple = false)]
public sealed class RequireCompanyFeatureAttribute(string featureCode) : Attribute, IAsyncActionFilter
{
    public const string DisabledCode = "feature_disabled";

    public string FeatureCode { get; } = featureCode;

    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var http = context.HttpContext;
        var companyId = http.RequestServices.GetRequiredService<ICompanyContext>().CompanyId;
        var enabled = companyId is { } id
            && await http.RequestServices.GetRequiredService<ICompanyFeatureService>().IsEnabledAsync(id, FeatureCode, http.RequestAborted);
        if (!enabled)
        {
            var details = http.RequestServices.GetRequiredService<ProblemDetailsFactory>()
                .CreateProblemDetails(http, StatusCodes.Status403Forbidden, "This feature is not enabled for your company.");
            details.Extensions["code"] = DisabledCode;
            context.Result = new ObjectResult(details) { StatusCode = StatusCodes.Status403Forbidden };
            return;
        }
        await next();
    }
}
