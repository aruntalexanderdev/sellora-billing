# Users, roles and branch access

This guide explains who can see and do what in Sellora: users, the branches they work in, the roles that give them permissions, and the branch selector at the top of the screen. The first part is useful for everyone; the rest is for administrators.

## For everyone: the active branch {#active-branch}

If you work in more than one branch, the **branch selector** at the top of the screen (*Switch branch*) decides where you are working:

- Screens show the data of the **active branch** only: its stock, its sales, its transfers.
- New bills, purchases and adjustments are made in the active branch.
- Buttons appear only for what your role allows **in that branch**. A button missing in one branch can be there in another.

> **Tip:** If something you expect is missing, first check the branch at the top. Then ask your administrator which role you have in that branch.

Company-wide reports can show all branches together for users who have access to every branch.

## How access is built {#model}

Three things together decide what a user can do:

| Part | Answers | Set on |
|---|---|---|
| **Access scope** | Which branches can the user reach? **Company-wide (all branches)** or **Assigned branches only** | The user's **Access & roles** page |
| **Allocations** | For assigned users: which branches exactly, and which is the **Primary branch** (opened at sign-in) | The user's **Access & roles** page |
| **Roles** | What can the user do? A role is a set of permissions, given company-wide (**Company role**) or for one branch (**Branch role**) | **Administration → Roles & Permissions**, assigned on the user's page |

A user can do an action in a branch only when they can reach the branch **and** hold a role there (or a company role) that contains the permission.

## Create a role {#roles}

You need **Roles.Create** and **Roles.Edit** (branch administrators: **Branch.Roles.Manage**).

1. Go to **Administration → Roles & Permissions** and click **+ New role**.
2. Enter the **Role name** and a **Description**, for example *Cashier: billing and payments only*.
3. Choose the **Scope**: **Company role** or **Branch role** (then pick the branch). The scope cannot be changed later.
4. Tick the actions this role may perform in each module, then click **Save role**.

Changes to a role apply at once to every user who holds it. **Administration → Permissions** lists every permission code with what it allows.

### Suggested roles for a store {#suggested-roles}

| Role | Typical permissions |
|---|---|
| Cashier | Sales.Create, Sales.View, Sales.Receive, Customers.View |
| Senior cashier / supervisor | Cashier + Sales.Return, Sales.Refund, Sales.Cancel, Sales.PriceOverride, Sales.BillDiscount, CashBank.Reconcile |
| Store keeper | Inventory.View, Inventory.Adjust, Purchase.Create, StockTransfers.Create, StockTransfers.Receive |
| Branch manager | Supervisor + store keeper + StockTransfers.Approve, reports |
| Accountant | CashBank.*, Expenses.*, Purchase.Pay, Reports.Accounts |

Give each person the smallest role that lets them do their job. Separate the people who create a transfer from those who approve it.

## Add a user {#add-user}

You need **Users.Create** (company) or **Branch.Users.Create** (branch administrators, for their own branch).

1. Go to **Administration → Users** and click **+ Invite user**.
2. Fill in **First name**, **Last name**, **Username**, **Email** and **Phone**.
3. Pick the starting **Role**.
4. Set a **Password** (at least 8 characters) and **Confirm password**. Give it to the user privately; they should change it after the first sign-in.
5. Save.

## Give branches and roles {#access}

In the users list, open the user's menu and choose **Access & roles**.

- **Change access scope**: **Company-wide (all branches)** for owners and head-office staff, **Assigned branches only** for everyone else.
- **+ Add allocation**: add a branch. Tick **Make this the primary branch** for the branch they open at sign-in. **Move to branch** moves an allocation to another branch.
- **+ Assign role**: choose the **Role scope** (company or branch), the **Branch**, and the **Role**.
- Each change can take a **Reason**; some changes require one.

The page keeps an **Allocation history**, a **Role history** and **Access audit events**, so you can see who changed what and when.

### Suspend or remove access {#suspend}

Under **Membership**:

- **Suspend membership**: the user cannot sign in to this company until you **Reactivate membership**. Use it for leave or an investigation.
- **Revoke membership**: the user leaves the company. **Reinstate membership** brings them back.

Do this on the day someone leaves. Their past bills and documents keep their name.

## Branch administrators {#branch-admins}

A company can let a branch manage its own staff, through branch administration permissions (**Branch.Users.\***, **Branch.Roles.\***, **Branch.Users.AssignRoles**). These can only be given by the company.

A branch administrator:

- sees and manages only users whose branches all lie within their own branch,
- can assign only roles whose permissions they hold themselves,
- cannot give company-wide access or company roles.

## Common questions {#faq}

**A user can't see a menu item.** Their role in the active branch does not include the permission for it. Check **Access & roles** for that user.

**A user sees the wrong branch at sign-in.** Change their **Primary branch**.

**A user can't take payments into an account.** Company-level accounts are for users who reach every branch; set the account's **Branch** to their branch. See [Payment methods: setup](/manuals/payment-methods-setup#branches).
