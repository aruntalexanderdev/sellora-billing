using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Entities;
using Sellora.Domain.Notifications;
using Sellora.Infrastructure.Data;
using Sellora.Infrastructure.Services;
using Sellora.Tests.TestData;

namespace Sellora.Tests.Notifications;

/// <summary>Forgot-password step 1 (docs/features/forgot-password.md): BR1-BR5, FP-D2, FP-D3 on EF InMemory.</summary>
public class PasswordResetRequestTests
{
    private const string BranchReset = "Branch.Users.ResetPassword";
    private const string CompanyReset = "Users.ResetPassword";

    private sealed class World
    {
        public RbacWorld W { get; } = new();
        public NotificationKit Kit { get; }
        private readonly ServiceProvider _services;

        public World()
        {
            Kit = new NotificationKit(W.Db);
            W.Db.Companies.Add(new Company { Id = TestCompany.DefaultId, Code = "DEF", Name = "Sellora Mart" });
            W.Db.Companies.Add(new Company { Id = TestCompany.OtherId, Code = "OTH", Name = "Other" });
            W.Db.SaveChanges();
            W.Db.ChangeTracker.Clear();

            // The production wiring the service relies on: per-scope contexts resolved by the DbContext and the publisher.
            var services = new ServiceCollection();
            services.AddSingleton(W.Options);
            services.AddScoped<CompanyContext>();
            services.AddScoped<ICompanyContext>(sp => sp.GetRequiredService<CompanyContext>());
            services.AddScoped<BranchContext>();
            services.AddScoped<IBranchContext>(sp => sp.GetRequiredService<BranchContext>());
            services.AddScoped<MembershipContext>();
            services.AddScoped<IMembershipContext>(sp => sp.GetRequiredService<MembershipContext>());
            services.AddScoped<SelloraDbContext>();
            services.AddScoped<INotificationPublisher, NotificationPublisher>();
            _services = services.BuildServiceProvider();
        }

        /// <summary>The anonymous request: a context with no company, like the HTTP pipeline before the middleware sets one.</summary>
        public Task<PasswordResetRequestOutcome> RequestAsync(string email)
        {
            var anonymous = new SelloraDbContext(W.Options, CompanyContext.None, BranchContext.None);
            var service = new PasswordResetRequestService(anonymous, _services.GetRequiredService<IServiceScopeFactory>(), NullLogger<PasswordResetRequestService>.Instance);
            return service.RequestAsync(email);
        }

        public Task<int> VisibleTo(UserCompanyMembership m) =>
            Kit.Reader(m).ListAsync("action", 1, 50).ContinueWith(t => t.Result.Items.Count(i => i.Type == NotificationTypes.PasswordResetRequested));

        public int OpenRequests() => W.Db.Notifications.AsNoTracking().Count(n => n.Type == NotificationTypes.PasswordResetRequested && n.IsOpen);
    }

    [Fact]
    public async Task Request_SingleCompanyUser_RaisesOneOpenActionForResetHolders()
    {
        var w = new World();
        var (requester, requesterM) = w.Kit.BranchMember("staff", ["Sales.View"], w.W.B1.Id);
        var (_, branchAdminB1) = w.Kit.BranchMember("adminB1", [BranchReset], w.W.B1.Id);
        var (_, branchAdminB2) = w.Kit.BranchMember("adminB2", [BranchReset], w.W.B2.Id);
        var (_, companyAdmin) = w.Kit.CompanyWide("companyAdmin", CompanyReset);
        var (_, otherStaff) = w.Kit.BranchMember("other", ["Sales.View"], w.W.B1.Id);

        var outcome = await w.RequestAsync(requester.Email);

        Assert.Equal(PasswordResetRequestOutcome.Requested, outcome);
        Assert.Equal(1, w.OpenRequests());
        Assert.Equal(1, await w.VisibleTo(branchAdminB1));  // FP-D3: branch holder of the user's branch
        Assert.Equal(1, await w.VisibleTo(companyAdmin));   // FP-D3: company-wide holder
        Assert.Equal(0, await w.VisibleTo(branchAdminB2));  // holder at another branch only
        Assert.Equal(0, await w.VisibleTo(otherStaff));     // no reset permission
        Assert.Equal(0, await w.VisibleTo(requesterM));     // BR5: the requester is the actor

        var n = await w.W.Db.Notifications.AsNoTracking().SingleAsync();
        Assert.Equal((NotificationCategories.Administration, NotificationActionTypes.UserResetPassword, requester.Id, NotificationDocumentTypes.User),
            (n.Category, n.ActionType, n.SubjectId, n.DocumentType));
    }

    [Fact]
    public async Task Request_Repeated_KeepsOneOpenRequest()
    {
        var w = new World();
        var (requester, _) = w.Kit.BranchMember("staff", ["Sales.View"], w.W.B1.Id);

        Assert.Equal(PasswordResetRequestOutcome.Requested, await w.RequestAsync(requester.Email));
        Assert.Equal(PasswordResetRequestOutcome.AlreadyOpen, await w.RequestAsync(requester.Email));

        Assert.Equal(1, w.OpenRequests()); // BR4
    }

    [Fact]
    public async Task Request_EmailIsMatchedCaseInsensitivelyAndTrimmed()
    {
        var w = new World();
        var (requester, _) = w.Kit.BranchMember("staff", ["Sales.View"], w.W.B1.Id);

        Assert.Equal(PasswordResetRequestOutcome.Requested, await w.RequestAsync($"  {requester.Email.ToUpperInvariant()} "));
    }

    [Fact]
    public async Task Request_UnknownOrDisabledUser_CreatesNothing()
    {
        var w = new World();
        var (disabled, _) = w.Kit.BranchMember("gone", ["Sales.View"], w.W.B1.Id);
        var row = await w.W.Db.Users.SingleAsync(u => u.Id == disabled.Id);
        row.Status = UserStatus.Disabled;
        await w.W.Db.SaveChangesAsync();

        Assert.Equal(PasswordResetRequestOutcome.UnknownOrInactive, await w.RequestAsync("nobody@example.test"));
        Assert.Equal(PasswordResetRequestOutcome.UnknownOrInactive, await w.RequestAsync(disabled.Email));
        Assert.Equal(0, w.OpenRequests());
    }

    [Fact]
    public async Task Request_SharedAccount_CreatesNothing()
    {
        var w = new World();
        var (requester, _) = w.Kit.BranchMember("shared", ["Sales.View"], w.W.B1.Id);
        w.W.Db.UserCompanyMemberships.Add(TestCompany.MembershipFor(requester, TestCompany.OtherId));
        await w.W.Db.SaveChangesAsync();

        Assert.Equal(PasswordResetRequestOutcome.NotSingleCompany, await w.RequestAsync(requester.Email)); // FP-D2
        Assert.Equal(0, w.OpenRequests());
    }

    [Fact]
    public async Task Request_CompanyWideUser_ReachesCompanyHoldersOnly()
    {
        var w = new World();
        var (requester, _) = w.Kit.CompanyWide("manager", "Sales.View");
        var (_, branchAdminB1) = w.Kit.BranchMember("adminB1", [BranchReset], w.W.B1.Id);
        var (_, companyAdmin) = w.Kit.CompanyWide("companyAdmin", CompanyReset);

        Assert.Equal(PasswordResetRequestOutcome.Requested, await w.RequestAsync(requester.Email));

        Assert.Equal(1, await w.VisibleTo(companyAdmin));
        Assert.Equal(0, await w.VisibleTo(branchAdminB1)); // no branch allocation: company endpoint only
    }

    [Fact]
    public async Task CloseActions_AfterAdminReset_ClosesTheRequestForEveryone()
    {
        var w = new World();
        var (requester, _) = w.Kit.BranchMember("staff", ["Sales.View"], w.W.B1.Id);
        var (_, admin) = w.Kit.CompanyWide("companyAdmin", CompanyReset);
        await w.RequestAsync(requester.Email);

        // What UsersController.ResetPassword does in its unit of work (BR6).
        await w.Kit.Publisher(admin).CloseActionsAsync(requester.Id, [NotificationActionTypes.UserResetPassword]);
        await w.W.Db.SaveChangesAsync();

        Assert.Equal(0, w.OpenRequests());
        Assert.Equal(PasswordResetRequestOutcome.Requested, await w.RequestAsync(requester.Email)); // a later request opens a new one
    }
}
