using System.Reflection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Sellora.Api.Authorization;
using Sellora.Api.Contracts;
using Sellora.Api.Controllers;
using Sellora.Domain.Companies;
using Sellora.Infrastructure.Data;
using Sellora.Tests.TestData;

namespace Sellora.Tests.Reports;

/// <summary>
/// R1b (owner rule 2026-12-15): in the Company view a member limited to some branches sees accounts figures per branch, never a total across them.
/// Uses the P4b report world (MAIN = the default branch, BLR); the limited member is assigned both, so each branch section must match what the
/// all-branch reader sees for that branch, and the sections together must match the all-branch total.
/// </summary>
public class BranchSplitTests
{
    private static readonly Guid Blr = new($"{0xb0:x8}-0000-4000-8000-{1:D12}");

    private static T WithHttp<T>(T c) where T : ControllerBase
    {
        c.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() };
        return c;
    }

    private static T Ok<T>(ActionResult<T> r) => (T)Assert.IsType<OkObjectResult>(r.Result).Value!;

    /// <summary>A second context over the same store for a member assigned MAIN and BLR, reading in the Company view.</summary>
    private static SelloraDbContext LimitedCompanyView(SelloraDbContext seeded, bool companyView = true)
    {
        var branch = new BranchContext();
        branch.Set(DefaultTenant.BranchId, new HashSet<Guid> { DefaultTenant.BranchId, Blr });
        if (companyView) branch.WidenToCompanyScope();
        return new SelloraDbContext((DbContextOptions<SelloraDbContext>)seeded.GetService<IDbContextOptions>(), TestCompany.Context, branch);
    }

    private static AccountsReportsController Accounts(SelloraDbContext db) => WithHttp(new AccountsReportsController(db, new FakeEffectivePermissions("Reports.Accounts")));

    [Fact]
    public async Task SalesPayments_LimitedMemberInCompanyView_PerBranchTotalsOnly_RowsKept()
    {
        var w = await ReportGoldenP4bTests.SeedAsync();
        var all = Ok(await Accounts(w.Db).SalesPayments(null, null, null, null, null, null, 1, 100, default));
        await using var db = LimitedCompanyView(w.Db);

        var split = Ok(await Accounts(db).SalesPayments(null, null, null, null, null, null, 1, 100, default));

        Assert.False(split.IncludesTotal);
        Assert.Equal((0m, 0m, 0m, 0m), (split.Payments, split.Refunds, split.Reversals, split.Net));
        Assert.Equal(all.Total, split.Total);                                       // rows are kept (each belongs to one branch)
        Assert.All(split.Items, r => Assert.NotNull(r.BranchCode));
        Assert.Equal(all.Net, split.Branches!.Sum(b => b.Report.Net));               // every branch, once
        Assert.All(split.Branches!, b => Assert.Empty(b.Report.Items));
        Assert.Equal(split.Branches!.Select(b => b.BranchCode).Order(StringComparer.Ordinal), split.Branches!.Select(b => b.BranchCode));
    }

    [Fact]
    public async Task CustomerOutstanding_LimitedMemberInCompanyView_OneRowPerPartyAndBranch_NoGrandTotal()
    {
        var w = await ReportGoldenP4bTests.SeedAsync();
        var all = Ok(await Accounts(w.Db).CustomerOutstanding(null, false, null, null, 1, 100, default));
        await using var db = LimitedCompanyView(w.Db);

        var split = Ok(await Accounts(db).CustomerOutstanding(null, false, null, null, 1, 100, default));

        Assert.False(split.IncludesTotal);
        Assert.Equal((0m, 0m, 0m, 0m), (split.TotalNet, split.TotalPaid, split.TotalOutstanding, split.TotalCredit));
        Assert.All(split.Items, r => Assert.NotNull(r.BranchId));
        Assert.Equal(split.Items.Count, split.Items.Select(r => (r.PartyId, r.BranchId)).Distinct().Count());
        Assert.Equal(all.TotalOutstanding, split.Items.Sum(r => r.Outstanding));    // the party x branch rows add up to the all-branch figure
        Assert.Equal(all.TotalOutstanding, split.Branches!.Sum(b => b.Report.TotalOutstanding));
    }

    [Fact]
    public async Task CashFlow_LimitedMemberInCompanyView_ZeroTopLevel_OneSectionPerBranch()
    {
        var w = await ReportGoldenP4bTests.SeedAsync();
        await using var db = LimitedCompanyView(w.Db);

        var split = Ok(await Accounts(db).CashFlow(null, null, default));

        Assert.False(split.IncludesTotal);
        Assert.Equal((0m, 0m, 0m), (split.MoneyIn, split.MoneyOut, split.Net));
        Assert.Empty(split.Months);
        Assert.Equal(new[] { DefaultTenant.BranchId, Blr }.Order(), split.Branches!.Select(b => b.BranchId).Order());
    }

    [Fact]
    public async Task LimitedMember_DefaultView_GetsTheReportUnchanged()
    {
        var w = await ReportGoldenP4bTests.SeedAsync();
        await using var db = LimitedCompanyView(w.Db, companyView: false);

        var payments = Ok(await Accounts(db).SalesPayments(null, null, null, null, null, null, 1, 100, default));
        var flow = Ok(await Accounts(db).CashFlow(null, null, default));

        Assert.True(payments.IncludesTotal); Assert.Null(payments.Branches);
        Assert.True(flow.IncludesTotal); Assert.Null(flow.Branches);
    }

    [Fact]
    public void FocusRead_CanOnlyNarrow_AndEndsWithItsScope()
    {
        var branch = new BranchContext();
        branch.Set(DefaultTenant.BranchId, new HashSet<Guid> { DefaultTenant.BranchId, Blr });
        branch.WidenToCompanyScope();

        Assert.Throws<InvalidOperationException>(() => branch.FocusRead(new HashSet<Guid> { Guid.NewGuid() })); // never a branch outside the read scope
        using (branch.FocusRead(new HashSet<Guid> { Blr }))
        {
            Assert.Equal(new[] { Blr }, branch.ReadBranchIds!);
            Assert.Throws<InvalidOperationException>(() => branch.FocusRead(new HashSet<Guid>()));          // not nestable
        }
        Assert.Equal(2, branch.ReadBranchIds!.Count);
    }

    [Fact]
    public void TaxReports_CompanyView_RequiresAllBranches_OnScreenAndPrint()
    {
        Assert.True(typeof(TaxReportsController).GetCustomAttribute<CompanyScopeReadAttribute>()!.RequireAllBranches);
        var print = typeof(ReportPrintController).GetMethods()
            .Where(m => m.GetCustomAttributes<Microsoft.AspNetCore.Mvc.HttpGetAttribute>().Any(a => a.Template is { } t && (t.StartsWith("gst-summary") || t.StartsWith("hsn-summary") || t.StartsWith("vat-summary"))))
            .ToList();
        Assert.Equal(6, print.Count);
        Assert.All(print, m => Assert.True(m.GetCustomAttribute<CompanyScopeReadAttribute>()!.RequireAllBranches));
    }

    [Fact]
    public async Task Expenses_PurchasePayments_SupplierOutstanding_LimitedMemberInCompanyView_AreSplitWithoutACombinedTotal()
    {
        var w = await ReportGoldenP4bTests.SeedAsync();
        var c = Accounts(w.Db);
        var allExpenses = Ok(await c.Expenses(null, null, null, false, null, null, 1, 100, default));
        var allPaid = Ok(await c.PurchasePayments(null, null, null, null, null, null, 1, 100, default));
        var allOwed = Ok(await c.SupplierOutstanding(null, false, null, null, 1, 100, default));
        await using var db = LimitedCompanyView(w.Db);
        var l = Accounts(db);

        var expenses = Ok(await l.Expenses(null, null, null, false, null, null, 1, 100, default));
        var paid = Ok(await l.PurchasePayments(null, null, null, null, null, null, 1, 100, default));
        var owed = Ok(await l.SupplierOutstanding(null, false, null, null, 1, 100, default));

        Assert.False(expenses.IncludesTotal); Assert.Equal(0m, expenses.TotalBase); Assert.Empty(expenses.ByCategory);
        Assert.Equal(expenses.Branches!.Sum(b => b.Report.TotalBase), expenses.Branches!.Sum(b => b.Report.ByCategory.Sum(x => x.BaseTotal)));
        Assert.True(expenses.Branches!.Sum(b => b.Report.TotalBase) <= allExpenses.TotalBase); // company-level expenses are not a branch's (R1 D5)

        Assert.False(paid.IncludesTotal); Assert.Equal(0m, paid.Net);
        Assert.Equal(allPaid.Net, paid.Branches!.Sum(b => b.Report.Net));
        Assert.Contains(paid.Items, r => r.BranchCode == "BLR");                         // rows keep their own branch

        Assert.False(owed.IncludesTotal); Assert.Equal(0m, owed.TotalOutstanding);
        Assert.Equal(allOwed.TotalOutstanding, owed.Items.Sum(r => r.Outstanding));
        Assert.Contains(owed.Items, r => r.BranchCode == "BLR");
        Assert.All(owed.Branches!, b => Assert.All(b.Report.Items, r => Assert.Null(r.BranchId)));  // sections carry no rows
    }

    [Fact]
    public async Task CashBank_PaymentMethods_LimitedMemberInCompanyView_ZeroTopLevel_EachBranchOnlyItsOwnAccounts()
    {
        var w = await ReportGoldenP4bTests.SeedAsync();
        await using var db = LimitedCompanyView(w.Db);
        var l = Accounts(db);

        var bank = Ok(await l.CashBank(null, null, default));
        var methods = Ok(await l.PaymentMethods(null, null, default));

        Assert.False(bank.IncludesTotal); Assert.Empty(bank.Items); Assert.Equal(0m, bank.Closing);
        var accountsPerBranch = bank.Branches!.SelectMany(b => b.Report.Items.Select(i => i.AccountId)).ToList();
        Assert.Equal(accountsPerBranch.Count, accountsPerBranch.Distinct().Count());     // no account in two branches' figures
        Assert.DoesNotContain(w.Shared.Id, accountsPerBranch);                             // the company-level account is not a branch's

        Assert.False(methods.IncludesTotal); Assert.Empty(methods.Items); Assert.Equal(0m, methods.TotalNet);
        Assert.Equal(2, methods.Branches!.Count);
    }
}
