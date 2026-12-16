using System.Reflection;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.AspNetCore.RateLimiting;
using Sellora.Api.Authorization;
using Sellora.Api.Controllers;
using Sellora.Api.Payments;

namespace Sellora.Tests.Payments;

/// <summary>The API contract table of the payment gateway as attributes: routes, permissions, feature gate, anonymous rate-limited webhook (PG-D12, PG-D13, PG-D16, PG-D24).</summary>
public class GatewayEndpointContractTests
{
    private static MethodInfo Action(Type controller, string name) => controller.GetMethod(name) ?? throw new MissingMethodException(controller.Name, name);

    private static string[] Policies(MethodInfo action) =>
        action.DeclaringType!.GetCustomAttributes<AuthorizeAttribute>(true).Concat(action.GetCustomAttributes<AuthorizeAttribute>(true)).Select(a => a.Policy ?? "").ToArray();

    private static bool HasFeatureGate(MethodInfo action) =>
        action.GetCustomAttributes<RequireCompanyFeatureAttribute>().Concat(action.DeclaringType!.GetCustomAttributes<RequireCompanyFeatureAttribute>(true)).Any(a => a.FeatureCode == "PaymentGateway");

    [Theory]
    [InlineData("CreateGatewayQr", "Sales.Receive", true)]
    [InlineData("CreatePaymentLink", "Sales.Receive", true)]
    [InlineData("ListPaymentLinks", "Sales.Receive", false)]
    [InlineData("CancelPaymentLink", "Sales.Receive", false)] // PG-D16: cancel keeps working with the feature off
    [InlineData("ListGatewayPayments", "Sales.View", false)]
    [InlineData("CreateGatewayRefund", "Sales.Refund", false)] // PG-D24, PG-D34
    [InlineData("ListGatewayRefunds", "Sales.View", false)]
    [InlineData("RetryGatewayRefund", "Sales.Refund", false)]
    [InlineData("RecordManualGatewayRefund", "Sales.Refund", false)]
    [InlineData("GatewayExcess", "Sales.Receive", false)]
    [InlineData("ApplyGatewayExcess", "Sales.Receive", false)]
    public void SalesGatewayEndpoints_NeedTheirPermission_AndOnlyTheCreatesAreFeatureGated(string action, string policy, bool featureGated)
    {
        var method = Action(typeof(SalesController), action);

        Assert.Contains(policy, Policies(method));
        Assert.Equal(featureGated, HasFeatureGate(method));
    }

    [Fact]
    public void Availability_IsForAnySignedInUser_AndFailsClosedInTheService()
    {
        var method = Action(typeof(SalesController), "GatewayAvailability");

        Assert.Equal([""], Policies(method));
        Assert.False(HasFeatureGate(method));
    }

    [Fact]
    public void SettingsController_NeedsGatewayManage_AndTheFeature_OnEveryAction()
    {
        var actions = typeof(PaymentGatewaySettingsController).GetMethods().Where(m => m.GetCustomAttributes<HttpMethodAttribute>().Any()).ToList();

        Assert.Equal(7, actions.Count); // get, save, test, enable, disable, test-qr x2
        foreach (var action in actions)
        {
            Assert.Contains("Payments.GatewayManage", Policies(action));
            Assert.True(HasFeatureGate(action), action.Name);
        }
    }

    [Fact]
    public void PlatformController_IsPlatformAdminOnly_AndNeverACompanyEndpoint()
    {
        var controller = typeof(PlatformPaymentGatewaysController);

        Assert.NotEmpty(controller.GetCustomAttributes<PlatformEndpointAttribute>());
        Assert.Contains(PlatformPolicies.Admin, controller.GetCustomAttributes<AuthorizeAttribute>().Select(a => a.Policy));
    }

    [Fact]
    public void Webhook_IsAnonymous_RateLimited_AndCappedAt256KB_OnAnUnversionedRoute()
    {
        var controller = typeof(PaymentWebhooksController);
        var method = Action(controller, "Receive");

        Assert.NotEmpty(controller.GetCustomAttributes<AllowAnonymousAttribute>());
        Assert.Equal(WebhookRateLimit.PolicyName, method.GetCustomAttribute<EnableRateLimitingAttribute>()!.PolicyName);
        Assert.NotNull(method.GetCustomAttribute<RequestSizeLimitAttribute>());
        Assert.Equal(256 * 1024, PaymentWebhooksController.MaxBodyBytes);
        Assert.Equal("api/payments/webhooks", controller.GetCustomAttribute<RouteAttribute>()!.Template);
        Assert.Equal("{provider}/{connectionId:guid}", method.GetCustomAttribute<HttpPostAttribute>()!.Template);
    }
}
