using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Dashboard;
using Sellora.Infrastructure.Ai;
using Sellora.Infrastructure.Data;
using Sellora.Infrastructure.Payments;
using Sellora.Infrastructure.Security;
using Sellora.Infrastructure.Services;

namespace Sellora.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("SelloraDb")
            ?? throw new InvalidOperationException("Connection string 'SelloraDb' is not configured.");

        // One company context per scope (request / seeder scope); SelloraDbContext resolves it as ICompanyContext.
        services.AddScoped<CompanyContext>();
        services.AddScoped<ICompanyContext>(sp => sp.GetRequiredService<CompanyContext>());
        services.AddScoped<BranchContext>();
        services.AddScoped<IBranchContext>(sp => sp.GetRequiredService<BranchContext>());
        services.AddScoped<MembershipContext>();
        services.AddScoped<IMembershipContext>(sp => sp.GetRequiredService<MembershipContext>());
        services.AddMemoryCache(o => o.SizeLimit = 10_000);
        services.AddScoped<IEffectivePermissionService, EffectivePermissionService>();
        services.AddScoped<ICompanyFeatureService, CompanyFeatureService>(); // GS-D12: optional per-company features, cached 30 s
        // Notifications N1: the publisher stages rows in the caller's unit of work; the access/read services serve the bell. (Hub, commit interceptor, dispatch: N2.)
        services.AddScoped<INotificationAccessService, NotificationAccessService>();
        services.AddScoped<INotificationPublisher, NotificationPublisher>();
        services.AddScoped<IPasswordResetRequestService, PasswordResetRequestService>();
        services.AddScoped<INotificationService, NotificationService>();
        services.AddScoped<IDashboardLayoutService, DashboardLayoutService>(); // R4
        services.AddScoped<IAnnouncementService, AnnouncementService>();
        // Notifications N2: the commit interceptor (one per scope) posts company ids to the singleton queue after commit; the API's hosted dispatch service reads it.
        services.AddSingleton<NotificationSignalQueue>();
        services.AddSingleton<INotificationSignal>(sp => sp.GetRequiredService<NotificationSignalQueue>());
        services.AddScoped<NotificationCommitInterceptor>();
        // Notifications N4: cleanup / scheduled-announcement release (run by the API's hosted NotificationMaintenanceService) and the request poke throttle.
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<NotificationMaintenancePoke>();
        // Notifications N5: Web Push. Subscriptions are own-user CRUD; the singleton dispatcher is driven by the API's hosted dispatch service (IPushSender: Program.cs).
        services.Configure<PushOptions>(configuration.GetSection(PushOptions.SectionName));
        services.AddScoped<IPushSubscriptionService, PushSubscriptionService>();
        services.AddSingleton<INotificationPushDispatcher, NotificationPushDispatcher>();
        services.AddSingleton<NotificationMaintenanceJob>();
        services.AddDbContext<SelloraDbContext>((sp, options) => options
            .UseNpgsql(connectionString)
            .AddInterceptors(sp.GetRequiredService<NotificationCommitInterceptor>()));

        services.Configure<JwtOptions>(configuration.GetSection(JwtOptions.SectionName));
        services.AddScoped<IPasswordHasher, PasswordHasher>();
        services.AddSingleton<ITokenService, JwtTokenService>();
        services.AddScoped<IAuthService, AuthService>();
        services.AddScoped<IPurchaseService, PurchaseService>();
        services.AddScoped<IStockAdjustmentService, StockAdjustmentService>();
        services.AddScoped<IStockTransferService, StockTransferService>();
        services.AddScoped<IShipmentService, ShipmentService>();
        services.AddScoped<IConsignmentReceivingService, ConsignmentReceivingService>();
        services.AddScoped<IPricingService, PricingService>();
        services.AddScoped<IPurchaseCostAdjustmentService, PurchaseCostAdjustmentService>();
        services.AddScoped<IMarkupRuleService, MarkupRuleService>();
        services.AddScoped<IOfferService, OfferService>();
        services.AddScoped<IBulkPriceService, BulkPriceService>();
        services.AddScoped<IPurchaseChargeTypeService, PurchaseChargeTypeService>();
        services.AddScoped<IProductBranchSettingService, ProductBranchSettingService>();
        services.AddScoped<IBusinessClock, BusinessClock>(); // #80: business dates in the store's time zone
        services.AddScoped<ISalesService, SalesService>();
        services.AddScoped<ISalePreviewService, SalePreviewService>();
        services.AddScoped<Sellora.Domain.Printing.IPrintSettingsResolver, Sellora.Infrastructure.Services.Printing.PrintSettingsResolver>();
        services.AddScoped<Sellora.Domain.Printing.IPrintDocumentBuilder, Sellora.Infrastructure.Services.Printing.Builders.SalesInvoicePrintBuilder>();
        services.AddScoped<Sellora.Domain.Printing.IPrintDocumentBuilder, Sellora.Infrastructure.Services.Printing.Builders.PurchasePrintBuilder>();
        services.AddScoped<Sellora.Domain.Printing.IPrintDocumentBuilder, Sellora.Infrastructure.Services.Printing.Builders.SalesReturnPrintBuilder>();
        services.AddScoped<Sellora.Domain.Printing.IPrintDocumentBuilder, Sellora.Infrastructure.Services.Printing.Builders.PurchaseReturnPrintBuilder>();
        services.AddScoped<Sellora.Domain.Printing.IPrintDocumentBuilder, Sellora.Infrastructure.Services.Printing.Builders.StockTransferPrintBuilder>();
        services.AddScoped<Sellora.Domain.Printing.IPrintDocumentBuilder, Sellora.Infrastructure.Services.Printing.Builders.ShipmentPrintBuilder>();
        services.AddScoped<Sellora.Domain.Printing.IPrintDocumentBuilder, Sellora.Infrastructure.Services.Printing.Builders.ConsignmentPrintBuilder>();
        services.AddScoped<Sellora.Domain.Printing.IPrintDocumentBuilder, Sellora.Infrastructure.Services.Printing.Builders.SendBackPrintBuilder>();
        services.AddScoped<Sellora.Domain.Printing.IPrintDocumentBuilder, Sellora.Infrastructure.Services.Printing.Builders.StockAdjustmentPrintBuilder>();
        services.AddScoped<Sellora.Domain.Printing.IPrintDocumentBuilder, Sellora.Infrastructure.Services.Printing.Builders.ExpensePrintBuilder>();
        services.AddSingleton<Sellora.Domain.Printing.IPrintPdfRenderer, Sellora.Infrastructure.Services.Printing.Pdf.PrintPdfRenderer>();
        services.AddSingleton<Sellora.Domain.Printing.IReportPdfRenderer, Sellora.Infrastructure.Services.Printing.Pdf.ReportPdfRenderer>();
        services.Configure<Sellora.Infrastructure.Services.Printing.PrintingOptions>(configuration.GetSection(Sellora.Infrastructure.Services.Printing.PrintingOptions.SectionName));
        services.AddScoped<Sellora.Domain.Printing.IPrintSettingsService, Sellora.Infrastructure.Services.Printing.PrintSettingsService>();
        services.AddScoped<Sellora.Domain.Printing.IPrintService, Sellora.Infrastructure.Services.Printing.PrintService>();
        services.AddScoped<Sellora.Domain.Printing.IPrintPreviewService, Sellora.Infrastructure.Services.Printing.PrintPreviewService>();
        services.AddScoped<IUpiPaymentService, UpiPaymentService>();
        services.AddScoped<IProductService, ProductService>();
        services.AddScoped<IProductCategoryService, ProductCategoryService>();
        services.AddScoped<ITaxComponentService, TaxComponentService>();
        services.AddScoped<ITaxProfileService, TaxProfileService>();
        services.AddScoped<ITaxAssignmentService, TaxAssignmentService>();
        services.AddScoped<ITaxResolver, TaxResolver>();
        services.AddScoped<ITaxDocumentPreviewService, TaxDocumentPreviewService>();
        services.AddScoped<IUnitService, UnitService>();
        services.AddScoped<ICurrencyService, CurrencyService>();
        services.AddScoped<ICountryService, CountryService>();
        services.AddScoped<IStateService, StateService>();
        services.AddScoped<IExchangeRateService, ExchangeRateService>();
        services.AddScoped<IExpenseService, ExpenseService>();
        services.AddScoped<IFinancialAccountService, FinancialAccountService>();
        services.AddScoped<IUserAccessService, UserAccessService>();
        services.AddScoped<IGovernanceService, GovernanceService>();
        // Database releases page retry (db-release-automation step 4). Its IGitHubActionsClient is a typed HttpClient registered by
        // the API host (Program.cs); another host resolving IDbReleaseRetryService must register one too.
        services.Configure<Sellora.Infrastructure.GitHub.GitHubAppOptions>(configuration.GetSection(Sellora.Infrastructure.GitHub.GitHubAppOptions.SectionName));
        services.AddScoped<Sellora.Domain.Releases.IDbReleaseRetryService, DbReleaseRetryService>();
        services.TryAddSingleton(TimeProvider.System);
        services.AddScoped<IRoleService, RoleService>();
        services.AddScoped<IRoleAssignmentService, RoleAssignmentService>();

        AddAi(services, configuration);
        AddPaymentGateway(services, configuration);

        return services;
    }

    /// <summary>
    /// Payment gateway (docs/features/payment-gateway.md). One adapter per provider, keyed by <see cref="Sellora.Domain.Entities.PaymentProvider"/>; the raw named HttpClient
    /// "razorpay" follows redirects never, keeps no cookies and times out after 15 s (the adapter enforces 10 s per call). Merchant keys live encrypted in the database
    /// (own Data Protection purpose); nothing secret is configured here. The host runs <see cref="PaymentGatewayJob"/> (Api: PaymentGatewayMaintenanceService).
    /// </summary>
    private static void AddPaymentGateway(IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<PaymentGatewayOptions>(configuration.GetSection(PaymentGatewayOptions.SectionName));
        services.AddSingleton<IGatewaySecretProtector, GatewaySecretProtector>();
        services.AddHttpClient(RazorpayGateway.HttpClientName, client =>
            {
                client.BaseAddress = new Uri(RazorpayGateway.BaseAddress);
                client.Timeout = TimeSpan.FromSeconds(15);
            })
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, PooledConnectionLifetime = TimeSpan.FromMinutes(5) });
        services.AddKeyedScoped<IPaymentGateway, RazorpayGateway>(Sellora.Domain.Entities.PaymentProvider.Razorpay);
        services.AddScoped<PaymentGatewayRegistry>();
        services.AddScoped<IPaymentGatewayConnectionService, PaymentGatewayConnectionService>();
        services.AddScoped<IPaymentGatewayService, PaymentGatewayService>();
        services.AddScoped<IGatewayRefundService, GatewayRefundService>();
        services.AddScoped<IGatewayWebhookService, GatewayWebhookService>();
        services.AddScoped<IPaymentGatewayPlatformService, PaymentGatewayPlatformService>();
        services.AddSingleton<PaymentGatewayJob>();
    }

    /// <summary>
    /// AI assist (docs/features/ai-assist.md). The host registers Data Protection (key ring in the database, protected outside it) and may replace
    /// <see cref="AiKeyRingInfo"/>. Tests replace <see cref="IAiClientFactory"/> to inject a fake chat client; CI never calls a provider.
    /// </summary>
    private static void AddAi(IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<AiOptions>(configuration.GetSection(AiOptions.SectionName));
        services.AddSingleton<AiEndpointGuard>();
        services.AddSingleton<ISecretProtector, DataProtectionSecretProtector>();
        services.TryAddSingleton(new AiKeyRingInfo(Protected: false));
        services.AddSingleton<IAiClientFactory, AiClientFactory>();
        services.AddSingleton<AiConcurrencyGate>();

        // Named client "ai": no redirects, no cookies, no system proxy (the SSRF guard needs to see the real target address), HTTPS only,
        // per-request timeout from the connection (so no client-wide timeout), connect-time IP check.
        services.AddHttpClient(AiClientFactory.HttpClientName, client => client.Timeout = Timeout.InfiniteTimeSpan)
            .ConfigurePrimaryHttpMessageHandler(sp => new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                UseCookies = false,
                UseProxy = false,
                PooledConnectionLifetime = TimeSpan.FromMinutes(5),
                ConnectCallback = sp.GetRequiredService<AiEndpointGuard>().ConnectAsync,
            })
            .AddHttpMessageHandler(() => new HttpsOnlyHandler())
            .SetHandlerLifetime(Timeout.InfiniteTimeSpan);

        services.AddScoped<AiUsageMeter>();
        services.AddScoped<IAiAssistService, AiAssistService>();
        services.AddScoped<IAiConnectionService, AiConnectionService>();
        services.AddScoped<IAiSettingsService, AiSettingsService>();
    }
}
