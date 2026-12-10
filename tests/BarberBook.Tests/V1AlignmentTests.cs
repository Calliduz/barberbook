using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using BarberBook.Data;
using BarberBook.Data.Enums;
using BarberBook.Data.Seeding;
using BarberBook.Web.Models.Admin;
using BarberBook.Web.Models.Auth;
using BarberBook.Web.Models.Customer;
using BarberBook.Web.Models.Inventory;
using BarberBook.Web.Models.Reports;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BarberBook.Tests;

public class V1AlignmentTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _factory;
    private const string AdminEmail = "admin@barberbook.local";
    private const string AdminPassword = "Admin@BarberBook2026!";
    private const string OwnerEmail = "owner@barberbook.local";
    private const string ManilaManagerEmail = "manager.manila@barberbook.local";
    private const string MakatiManagerEmail = "manager.makati@barberbook.local";
    private const string DemoPassword = "Demo@BarberBook2026!";

    public V1AlignmentTests(WebApplicationFactory<Program> factory)
    {
        _factory = factory;
    }

    private async Task EnsureSeededAsync()
    {
        using var scope = _factory.Services.CreateScope();
        await DatabaseSeeder.SeedAsync(scope.ServiceProvider);
    }

    private async Task<HttpClient> CreateAuthenticatedClientAsync(string email, string password)
    {
        var client = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            HandleCookies = true,
            AllowAutoRedirect = false
        });

        var loginResp = await client.PostAsJsonAsync("/api/auth/login", new LoginModel
        {
            Email = email,
            Password = password
        });
        loginResp.StatusCode.Should().Be(HttpStatusCode.OK, $"login for {email} should succeed");
        return client;
    }

    private async Task<(int ManilaId, int MakatiId)> GetTwoBranchIdsAsync()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<BarberBookDbContext>();
        var manila = await db.Branches.FirstAsync(b => b.Name.Contains("Manila"));
        var makati = await db.Branches.FirstAsync(b => b.Name.Contains("Makati"));
        return (manila.Id, makati.Id);
    }

    [Fact]
    public async Task V1_OwnerAndManagerRoles_EnforceBranchIsolationAndBrandWideGuards()
    {
        await EnsureSeededAsync();
        var (manilaId, makatiId) = await GetTwoBranchIdsAsync();

        var ownerClient = await CreateAuthenticatedClientAsync(OwnerEmail, DemoPassword);
        var manilaManagerClient = await CreateAuthenticatedClientAsync(ManilaManagerEmail, DemoPassword);

        // Brand Owner can access brand-wide endpoints
        var ownerBranchesResp = await ownerClient.GetAsync("/api/admin/branches");
        ownerBranchesResp.StatusCode.Should().Be(HttpStatusCode.OK);

        var ownerComparisonResp = await ownerClient.GetAsync("/api/admin/reports/branch-comparison");
        ownerComparisonResp.StatusCode.Should().Be(HttpStatusCode.OK);

        // Branch Manager can access own branch operations, but is forbidden from brand-wide routes
        var managerBranchesResp = await manilaManagerClient.GetAsync("/api/admin/branches");
        managerBranchesResp.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var managerManagersResp = await manilaManagerClient.GetAsync("/api/admin/managers");
        managerManagersResp.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var managerComparisonResp = await manilaManagerClient.GetAsync("/api/admin/reports/branch-comparison");
        managerComparisonResp.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // Branch Manager can query inventory and end-of-day manifest for their branch
        var managerInvResp = await manilaManagerClient.GetAsync("/api/admin/inventory/products");
        managerInvResp.StatusCode.Should().Be(HttpStatusCode.OK);

        var managerManifestResp = await manilaManagerClient.GetAsync("/api/admin/reports/manifest");
        managerManifestResp.StatusCode.Should().Be(HttpStatusCode.OK);

        // Create equipment on Makati branch as Owner, then verify Manila manager cannot inspect or fetch it (403)
        var tag = $"EQ-V1-{Guid.NewGuid():N}"[..16].ToUpperInvariant();
        var eqCreateResp = await ownerClient.PostAsJsonAsync("/api/admin/inventory/equipment", new CreateEquipmentRequest
        {
            AssetTag = tag,
            Name = "Makati Branch Clipper",
            Category = "Clippers",
            BranchId = makatiId,
            Condition = EquipmentCondition.Good,
            Status = EquipmentStatus.InService
        });
        eqCreateResp.StatusCode.Should().Be(HttpStatusCode.Created);
        var createdEq = await eqCreateResp.Content.ReadFromJsonAsync<EquipmentDto>();
        createdEq.Should().NotBeNull();
        createdEq!.BranchId.Should().Be(makatiId);

        var crossBranchGet = await manilaManagerClient.GetAsync($"/api/admin/inventory/equipment/{createdEq.Id}");
        crossBranchGet.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // Clean up Manila manager's access on Manila branch (should be 200 for Manila equipment/adjustments)
        var adjustManilaFailForMakati = await manilaManagerClient.PostAsJsonAsync(
            "/api/admin/inventory/products/1/adjust",
            new AdjustStockRequest { BranchId = makatiId, Quantity = 1, Reason = "Cross branch test" });
        adjustManilaFailForMakati.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        _ = manilaId;
    }

    [Fact]
    public async Task V1_ServiceCategories_CreateAndFilterPublicApi()
    {
        await EnsureSeededAsync();
        var adminClient = await CreateAuthenticatedClientAsync(AdminEmail, AdminPassword);

        var uniqueName = $"V1 Signature Groom {Guid.NewGuid():N}"[..28];
        var createResp = await adminClient.PostAsJsonAsync("/api/admin/services", new CreateServiceRequest
        {
            Name = uniqueName,
            Category = "Spa & Massage",
            Description = "Warm towel scalp ritual and neck massage",
            DurationMinutes = 60,
            Price = 420m
        });
        createResp.StatusCode.Should().Be(HttpStatusCode.Created);

        var anonClient = _factory.CreateClient();
        var filterResp = await anonClient.GetAsync("/api/services?category=Spa%20%26%20Massage");
        filterResp.StatusCode.Should().Be(HttpStatusCode.OK);

        var services = await filterResp.Content.ReadFromJsonAsync<List<PublicServiceDto>>();
        services.Should().NotBeNull();
        services!.Should().Contain(s => s.Name == uniqueName && s.Category == "Spa & Massage");
        services!.All(s => s.Category == "Spa & Massage").Should().BeTrue();
    }

    [Fact]
    public async Task V1_BranchScopedStock_PurchaseSaleOversellTransferAndVoid()
    {
        await EnsureSeededAsync();
        var (manilaId, makatiId) = await GetTwoBranchIdsAsync();
        var adminClient = await CreateAuthenticatedClientAsync(AdminEmail, AdminPassword);

        // 1. Create product with initial stock = 0
        var sku = $"SKU-V1-{Guid.NewGuid():N}"[..16].ToUpperInvariant();
        var createProdResp = await adminClient.PostAsJsonAsync("/api/admin/inventory/products", new CreateProductRequest
        {
            Sku = sku,
            Name = "V1 Multi-Branch Balm",
            Category = "Styling",
            Unit = "jar",
            CostPrice = 150m,
            SellPrice = 300m,
            ReorderLevel = 2,
            InitialStock = 0,
            BranchId = manilaId
        });
        createProdResp.StatusCode.Should().Be(HttpStatusCode.Created);
        var product = await createProdResp.Content.ReadFromJsonAsync<ProductDto>();
        product.Should().NotBeNull();

        // 2. Purchase 10 units for Manila branch
        var purchaseResp = await adminClient.PostAsJsonAsync("/api/admin/purchases", new CreatePurchaseRequest
        {
            BranchId = manilaId,
            SupplierName = "Manila Supply Co",
            Items = new List<CreatePurchaseItemRequest>
            {
                new() { ProductId = product!.Id, Quantity = 10, UnitCost = 150m }
            }
        });
        purchaseResp.StatusCode.Should().Be(HttpStatusCode.Created);

        // Verify Manila has 10 and Makati has 0
        var manilaProd = await (await adminClient.GetAsync($"/api/admin/inventory/products/{product.Id}?branchId={manilaId}"))
            .Content.ReadFromJsonAsync<ProductDto>();
        var makatiProd = await (await adminClient.GetAsync($"/api/admin/inventory/products/{product.Id}?branchId={makatiId}"))
            .Content.ReadFromJsonAsync<ProductDto>();
        manilaProd!.CurrentStock.Should().Be(10);
        makatiProd!.CurrentStock.Should().Be(0);

        // 3. Overselling Makati (stock 0) returns 409 INSUFFICIENT_STOCK
        var oversellResp = await adminClient.PostAsJsonAsync("/api/admin/product-sales", new CreateProductSaleRequest
        {
            BranchId = makatiId,
            PaymentMethod = "Cash",
            Items = new List<CreateProductSaleItemRequest>
            {
                new() { ProductId = product.Id, Quantity = 1 }
            }
        });
        oversellResp.StatusCode.Should().Be(HttpStatusCode.Conflict);

        // 4. Transfer 4 units from Manila -> Makati (Manila: 6, Makati: 4)
        var transferResp = await adminClient.PostAsJsonAsync($"/api/admin/inventory/products/{product.Id}/transfer", new TransferStockRequest
        {
            ProductId = product.Id,
            FromBranchId = manilaId,
            ToBranchId = makatiId,
            Quantity = 4,
            Reason = "Rebalance Makati stock"
        });
        transferResp.StatusCode.Should().Be(HttpStatusCode.OK);

        manilaProd = await (await adminClient.GetAsync($"/api/admin/inventory/products/{product.Id}?branchId={manilaId}"))
            .Content.ReadFromJsonAsync<ProductDto>();
        makatiProd = await (await adminClient.GetAsync($"/api/admin/inventory/products/{product.Id}?branchId={makatiId}"))
            .Content.ReadFromJsonAsync<ProductDto>();
        manilaProd!.CurrentStock.Should().Be(6);
        makatiProd!.CurrentStock.Should().Be(4);

        // 5. Sell 2 units from Manila with GCash and ₱50 discount (Total = 2 * 300 - 50 = ₱550)
        var saleDate = "2026-12-04";
        var saleResp = await adminClient.PostAsJsonAsync("/api/admin/product-sales", new CreateProductSaleRequest
        {
            BranchId = manilaId,
            SoldAt = saleDate,
            PaymentMethod = "GCash / E-Wallet",
            DiscountAmount = 50m,
            Notes = "V1 Counter Sale Test",
            Items = new List<CreateProductSaleItemRequest>
            {
                new() { ProductId = product.Id, Quantity = 2 }
            }
        });
        saleResp.StatusCode.Should().Be(HttpStatusCode.Created);
        var sale = await saleResp.Content.ReadFromJsonAsync<ProductSaleDto>();
        sale.Should().NotBeNull();
        sale!.TotalAmount.Should().Be(550m);
        sale.PaymentMethod.Should().Be("GCash / E-Wallet");
        sale.DiscountAmount.Should().Be(50m);
        sale.IsVoided.Should().BeFalse();

        manilaProd = await (await adminClient.GetAsync($"/api/admin/inventory/products/{product.Id}?branchId={manilaId}"))
            .Content.ReadFromJsonAsync<ProductDto>();
        manilaProd!.CurrentStock.Should().Be(4);

        // 6. Void the sale -> restores Manila stock to 6 and removes from net revenue
        var voidResp = await adminClient.PostAsJsonAsync($"/api/admin/product-sales/{sale.Id}/void", new VoidProductSaleRequest
        {
            Reason = "Customer exchanged item"
        });
        voidResp.StatusCode.Should().Be(HttpStatusCode.OK);

        manilaProd = await (await adminClient.GetAsync($"/api/admin/inventory/products/{product.Id}?branchId={manilaId}"))
            .Content.ReadFromJsonAsync<ProductDto>();
        manilaProd!.CurrentStock.Should().Be(6);

        var voidedSaleDto = await (await adminClient.GetAsync($"/api/admin/product-sales/{sale.Id}"))
            .Content.ReadFromJsonAsync<ProductSaleDto>();
        voidedSaleDto!.IsVoided.Should().BeTrue();
        voidedSaleDto.VoidReason.Should().Contain("Customer exchanged item");
    }

    [Fact]
    public async Task V1_BranchScopedEquipment_FiltersByBranch()
    {
        await EnsureSeededAsync();
        var (manilaId, makatiId) = await GetTwoBranchIdsAsync();
        var adminClient = await CreateAuthenticatedClientAsync(AdminEmail, AdminPassword);

        var tag = $"EQ-FILT-{Guid.NewGuid():N}"[..16].ToUpperInvariant();
        var createResp = await adminClient.PostAsJsonAsync("/api/admin/inventory/equipment", new CreateEquipmentRequest
        {
            AssetTag = tag,
            Name = "Makati Steam Towels Cabinet",
            Category = "Sanitation",
            BranchId = makatiId,
            Condition = EquipmentCondition.Good,
            Status = EquipmentStatus.InService
        });
        createResp.StatusCode.Should().Be(HttpStatusCode.Created);

        var makatiList = await (await adminClient.GetAsync($"/api/admin/inventory/equipment?branchId={makatiId}"))
            .Content.ReadFromJsonAsync<List<EquipmentDto>>();
        var manilaList = await (await adminClient.GetAsync($"/api/admin/inventory/equipment?branchId={manilaId}"))
            .Content.ReadFromJsonAsync<List<EquipmentDto>>();

        makatiList!.Should().Contain(e => e.AssetTag == tag);
        manilaList!.Should().NotContain(e => e.AssetTag == tag);
    }

    [Fact]
    public async Task V1_ExpandedReports_ManifestCashCountInventoryEquipmentAndBranchComparison()
    {
        await EnsureSeededAsync();
        var (manilaId, _) = await GetTwoBranchIdsAsync();
        var ownerClient = await CreateAuthenticatedClientAsync(OwnerEmail, DemoPassword);

        // Use a dedicated date to avoid colliding with paper oracle tests
        var targetDate = "2026-12-03";

        // 1. EOD Manifest & Cash Count Upsert
        var manifestBefore = await (await ownerClient.GetAsync($"/api/admin/reports/manifest?date={targetDate}&branchId={manilaId}"))
            .Content.ReadFromJsonAsync<EndOfDayManifestDto>();
        manifestBefore.Should().NotBeNull();

        var expectedCash = manifestBefore!.CashReconciliation.ExpectedCash;

        var saveCashResp1 = await ownerClient.PostAsJsonAsync("/api/admin/reports/manifest/cash-count", new SaveDailyCashCountRequest
        {
            Date = targetDate,
            BranchId = manilaId,
            ActualCashCounted = expectedCash + 25m,
            Notes = "Initial count"
        });
        saveCashResp1.StatusCode.Should().Be(HttpStatusCode.OK);
        var cash1 = await saveCashResp1.Content.ReadFromJsonAsync<DailyCashCountDto>();
        cash1!.IsRecorded.Should().BeTrue();
        cash1.Variance.Should().Be(25m);

        // Upsert update on same (Date, BranchId)
        var saveCashResp2 = await ownerClient.PostAsJsonAsync("/api/admin/reports/manifest/cash-count", new SaveDailyCashCountRequest
        {
            Date = targetDate,
            BranchId = manilaId,
            ActualCashCounted = expectedCash - 10m,
            Notes = "Recounted shift drawer"
        });
        saveCashResp2.StatusCode.Should().Be(HttpStatusCode.OK);
        var cash2 = await saveCashResp2.Content.ReadFromJsonAsync<DailyCashCountDto>();
        cash2!.Variance.Should().Be(-10m);
        cash2.Notes.Should().Be("Recounted shift drawer");

        // 2. Inventory Report (with Transfer movement filter support)
        var invReportResp = await ownerClient.GetAsync($"/api/admin/reports/inventory?branchId={manilaId}");
        invReportResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var invReport = await invReportResp.Content.ReadFromJsonAsync<InventoryReportDto>();
        invReport.Should().NotBeNull();
        invReport!.StockSummary.Should().NotBeEmpty();

        // 3. Equipment Report
        var eqReportResp = await ownerClient.GetAsync($"/api/admin/reports/equipment?branchId={manilaId}");
        eqReportResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var eqReport = await eqReportResp.Content.ReadFromJsonAsync<EquipmentReportDto>();
        eqReport.Should().NotBeNull();
        eqReport!.TotalEquipment.Should().BeGreaterThan(0);

        // 4. Branch Comparison Report (Owner/Admin only)
        var bcResp = await ownerClient.GetAsync("/api/admin/reports/branch-comparison");
        bcResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var bc = await bcResp.Content.ReadFromJsonAsync<BranchComparisonReportDto>();
        bc.Should().NotBeNull();
        bc!.Branches.Should().NotBeEmpty();
        bc.ConsolidatedGrandTotal.Should().Be(bc.Branches.Sum(b => b.GrandTotal));
    }

    [Fact]
    public void V1_RazorViews_BalancedScriptTagsAndNoInlineRawInJs()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        DirectoryInfo? repoRoot = null;
        while (current != null)
        {
            if (File.Exists(Path.Combine(current.FullName, "BarberBook.sln")))
            {
                repoRoot = current;
                break;
            }
            current = current.Parent;
        }
        repoRoot.Should().NotBeNull("solution root should be reachable from test bin dir");

        var webDir = Path.Combine(repoRoot!.FullName, "src", "BarberBook.Web");
        var cshtmlFiles = Directory.GetFiles(webDir, "*.cshtml", SearchOption.AllDirectories);
        cshtmlFiles.Should().NotBeEmpty();

        foreach (var file in cshtmlFiles)
        {
            // Ignore inline JS string script fallback (document.write('<script ...><\/script>')) in _LayoutAdmin.cshtml
            var raw = File.ReadAllText(file);
            var sanitized = Regex.Replace(
                raw,
                @"document\.write\(\s*'<script[^>]*><\\/script>'\s*\);",
                "",
                RegexOptions.IgnoreCase);

            var openCount = Regex.Matches(sanitized, @"<script\b", RegexOptions.IgnoreCase).Count;
            var closeCount = Regex.Matches(sanitized, @"</script>", RegexOptions.IgnoreCase).Count;

            openCount.Should().Be(closeCount, $"unbalanced <script> tags in {Path.GetRelativePath(repoRoot.FullName, file)}");

            // Our edited inventory/report views must NOT contain @Html.Raw(...) inside JS <script>
            var relPath = Path.GetRelativePath(repoRoot.FullName, file).Replace('\\', '/');
            if (relPath.EndsWith("Purchases.cshtml", StringComparison.OrdinalIgnoreCase) ||
                relPath.EndsWith("ProductSales.cshtml", StringComparison.OrdinalIgnoreCase) ||
                relPath.EndsWith("Areas/Admin/Views/Reports/Index.cshtml", StringComparison.OrdinalIgnoreCase))
            {
                var scriptBlocks = Regex.Matches(sanitized, @"<script(?<attrs>[^>]*)>(?<body>[\s\S]*?)</script>", RegexOptions.IgnoreCase);
                foreach (Match block in scriptBlocks)
                {
                    var attrs = block.Groups["attrs"].Value;
                    if (attrs.Contains("application/json", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    var body = block.Groups["body"].Value;
                    body.Should().NotContain("@Html.Raw",
                        $"inline @Html.Raw inside JS <script> breaks VS TS/JS diagnostics in {relPath}");
                }
            }
        }
    }

    [Fact]
    public async Task V1_BR17_QAValidation_RejectsInvalidBranchHours_NegativeCashCount_AndInvalidSaleDiscounts()
    {
        await EnsureSeededAsync();
        var (manilaId, _) = await GetTwoBranchIdsAsync();
        var adminClient = await CreateAuthenticatedClientAsync(AdminEmail, AdminPassword);

        // 1. Branch inverted hours & malformed time format
        var invertedBranchResp = await adminClient.PostAsJsonAsync("/api/admin/branches", new CreateBranchRequest
        {
            Name = "Inverted Hours Branch",
            Address = "123 QA St",
            OpeningTime = "18:00",
            ClosingTime = "09:00"
        });
        invertedBranchResp.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var badTimeBranchResp = await adminClient.PostAsJsonAsync("/api/admin/branches", new CreateBranchRequest
        {
            Name = "Bad Format Branch",
            Address = "123 QA St",
            OpeningTime = "99:99",
            ClosingTime = "18:00"
        });
        badTimeBranchResp.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // 2. EOD Manifest negative cash count & malformed date
        var negCashResp = await adminClient.PostAsJsonAsync("/api/admin/reports/manifest/cash-count", new SaveDailyCashCountRequest
        {
            Date = "2026-12-03",
            BranchId = manilaId,
            ActualCashCounted = -50m,
            Notes = "Negative cash test"
        });
        negCashResp.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var badDateCashResp = await adminClient.PostAsJsonAsync("/api/admin/reports/manifest/cash-count", new SaveDailyCashCountRequest
        {
            Date = "not-a-date",
            BranchId = manilaId,
            ActualCashCounted = 500m,
            Notes = "Bad date test"
        });
        badDateCashResp.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // 3. Product Sale negative / excessive discount & Void empty reason
        var sku = $"SKU-VAL-{Guid.NewGuid():N}"[..16].ToUpperInvariant();
        var prodResp = await adminClient.PostAsJsonAsync("/api/admin/inventory/products", new CreateProductRequest
        {
            Sku = sku,
            Name = "QA Discount Test Clay",
            Category = "Styling",
            Unit = "jar",
            CostPrice = 100m,
            SellPrice = 200m,
            ReorderLevel = 1,
            InitialStock = 5,
            BranchId = manilaId
        });
        prodResp.StatusCode.Should().Be(HttpStatusCode.Created);
        var prod = await prodResp.Content.ReadFromJsonAsync<ProductDto>();

        var negDiscountResp = await adminClient.PostAsJsonAsync("/api/admin/product-sales", new CreateProductSaleRequest
        {
            BranchId = manilaId,
            DiscountAmount = -10m,
            Items = new List<CreateProductSaleItemRequest> { new() { ProductId = prod!.Id, Quantity = 1 } }
        });
        negDiscountResp.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var overDiscountResp = await adminClient.PostAsJsonAsync("/api/admin/product-sales", new CreateProductSaleRequest
        {
            BranchId = manilaId,
            DiscountAmount = 500m,
            Items = new List<CreateProductSaleItemRequest> { new() { ProductId = prod.Id, Quantity = 1 } }
        });
        overDiscountResp.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var validSaleResp = await adminClient.PostAsJsonAsync("/api/admin/product-sales", new CreateProductSaleRequest
        {
            BranchId = manilaId,
            DiscountAmount = 20m,
            Items = new List<CreateProductSaleItemRequest> { new() { ProductId = prod.Id, Quantity = 1 } }
        });
        validSaleResp.StatusCode.Should().Be(HttpStatusCode.Created);
        var validSale = await validSaleResp.Content.ReadFromJsonAsync<ProductSaleDto>();

        var emptyVoidResp = await adminClient.PostAsJsonAsync($"/api/admin/product-sales/{validSale!.Id}/void", new VoidProductSaleRequest
        {
            Reason = ""
        });
        emptyVoidResp.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // 4. Negative initial stock rejected
        var negStockResp = await adminClient.PostAsJsonAsync("/api/admin/inventory/products", new CreateProductRequest
        {
            Sku = $"NEGS-{Guid.NewGuid():N}"[..14].ToUpperInvariant(),
            Name = "Negative Stock Product",
            Category = "Styling",
            Unit = "pcs",
            CostPrice = 50m,
            SellPrice = 100m,
            ReorderLevel = 5,
            InitialStock = -5,
            BranchId = manilaId
        });
        negStockResp.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // 5. Auth validation: reject invalid phone & mismatched passwords on register & change-password
        var guestClient = _factory.CreateClient();
        var badPhoneReg = await guestClient.PostAsJsonAsync("/api/auth/register", new RegisterModel
        {
            FirstName = "Bad",
            LastName = "Phone",
            Email = $"badphone_{Guid.NewGuid():N}@test.local",
            Phone = "abc-123",
            Password = "Demo@Password1!",
            ConfirmPassword = "Demo@Password1!"
        });
        badPhoneReg.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var mismatchRegEmail = $"mismatch_{Guid.NewGuid():N}@test.local";
        var mismatchReg = await guestClient.PostAsJsonAsync("/api/auth/register", new RegisterModel
        {
            FirstName = "Mismatch",
            LastName = "Pw",
            Email = mismatchRegEmail,
            Phone = "09171234567",
            Password = "Demo@Password1!",
            ConfirmPassword = "Demo@Password2!"
        });
        mismatchReg.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // Register cleanly then confirm mismatched change-password is rejected
        var goodReg = await guestClient.PostAsJsonAsync("/api/auth/register", new RegisterModel
        {
            FirstName = "Valid",
            LastName = "User",
            Email = mismatchRegEmail,
            Phone = "09171234567",
            Password = "Demo@Password1!",
            ConfirmPassword = "Demo@Password1!"
        });
        goodReg.StatusCode.Should().Be(HttpStatusCode.Created);

        var mismatchCp = await guestClient.PostAsJsonAsync("/api/auth/change-password", new ChangePasswordModel
        {
            CurrentPassword = "Demo@Password1!",
            NewPassword = "Demo@Password2!",
            ConfirmPassword = "WrongConfirm!"
        });
        mismatchCp.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }
}
