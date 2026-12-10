using System.Globalization;
using BarberBook.Data;
using BarberBook.Data.Entities;
using BarberBook.Data.Enums;
using BarberBook.Web.Models.Inventory;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using NodaTime;
using NodaTime.Text;

namespace BarberBook.Web.Services;

public class InventoryService : IInventoryService
{
    private static readonly SemaphoreSlim _transferLock = new(1, 1);
    private readonly BarberBookDbContext _dbContext;
    private readonly IClock _clock;
    private readonly DateTimeZone _zone;

    public InventoryService(BarberBookDbContext dbContext, IClock clock, DateTimeZone? zone = null)
    {
        _dbContext = dbContext;
        _clock = clock;
        _zone = zone ?? DateTimeZoneProviders.Tzdb["Asia/Manila"];
    }

    public async Task<IReadOnlyList<ProductDto>> GetProductsAsync(string? search = null, string? category = null, bool includeInactive = false, int? branchId = null, CancellationToken ct = default)
    {
        var query = _dbContext.Products.AsNoTracking().AsQueryable();

        if (!includeInactive)
        {
            query = query.Where(p => p.IsActive);
        }

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim().ToLowerInvariant();
            query = query.Where(p => p.Name.ToLower().Contains(term) || p.Sku.ToLower().Contains(term) || p.Category.ToLower().Contains(term));
        }

        if (!string.IsNullOrWhiteSpace(category))
        {
            var cat = category.Trim().ToLowerInvariant();
            query = query.Where(p => p.Category.ToLower() == cat);
        }

        var products = await query
            .OrderBy(p => p.Category)
            .ThenBy(p => p.Name)
            .ToListAsync(ct);

        var pIds = products.Select(p => p.Id).ToList();
        var movements = pIds.Count > 0
            ? await _dbContext.StockMovements
                .AsNoTracking()
                .Where(sm => pIds.Contains(sm.ProductId))
                .ToListAsync(ct)
            : new List<StockMovement>();

        var branchIds = movements.Where(m => m.BranchId.HasValue).Select(m => m.BranchId!.Value).Distinct().ToList();
        var branches = branchIds.Count > 0
            ? await _dbContext.Branches.AsNoTracking().Where(b => branchIds.Contains(b.Id)).ToDictionaryAsync(b => b.Id, b => b.Name, ct)
            : new Dictionary<int, string>();

        var movementsByProduct = movements.GroupBy(m => m.ProductId).ToDictionary(g => g.Key, g => g.ToList());

        return products.Select(p =>
        {
            var prodMovements = movementsByProduct.TryGetValue(p.Id, out var mList) ? mList : new List<StockMovement>();
            var stock = branchId.HasValue
                ? prodMovements.Where(m => m.BranchId == branchId.Value).Sum(m => m.Quantity)
                : prodMovements.Sum(m => m.Quantity);

            var branchStocks = prodMovements
                .Where(m => m.BranchId.HasValue)
                .GroupBy(m => m.BranchId!.Value)
                .Select(g => new BranchStockItemDto
                {
                    BranchId = g.Key,
                    BranchName = branches.GetValueOrDefault(g.Key, $"Branch #{g.Key}"),
                    Stock = g.Sum(x => x.Quantity)
                })
                .OrderBy(bs => bs.BranchName)
                .ToList();

            return new ProductDto
            {
                Id = p.Id,
                Sku = p.Sku,
                Name = p.Name,
                Category = p.Category,
                Unit = p.Unit,
                SellPrice = p.SellPrice,
                CostPrice = p.CostPrice,
                ReorderLevel = p.ReorderLevel,
                CurrentStock = stock,
                IsActive = p.IsActive,
                BranchStocks = branchStocks
            };
        }).ToList();
    }

    public async Task<ProductDto?> GetProductByIdAsync(int id, int? branchId = null, CancellationToken ct = default)
    {
        var product = await _dbContext.Products
            .AsNoTracking()
            .FirstOrDefaultAsync(p => p.Id == id, ct);

        if (product == null) return null;

        var prodMovements = await _dbContext.StockMovements
            .AsNoTracking()
            .Where(sm => sm.ProductId == id)
            .ToListAsync(ct);

        var branchIds = prodMovements.Where(m => m.BranchId.HasValue).Select(m => m.BranchId!.Value).Distinct().ToList();
        var branches = branchIds.Count > 0
            ? await _dbContext.Branches.AsNoTracking().Where(b => branchIds.Contains(b.Id)).ToDictionaryAsync(b => b.Id, b => b.Name, ct)
            : new Dictionary<int, string>();

        var stock = branchId.HasValue
            ? prodMovements.Where(m => m.BranchId == branchId.Value).Sum(m => m.Quantity)
            : prodMovements.Sum(m => m.Quantity);

        var branchStocks = prodMovements
            .Where(m => m.BranchId.HasValue)
            .GroupBy(m => m.BranchId!.Value)
            .Select(g => new BranchStockItemDto
            {
                BranchId = g.Key,
                BranchName = branches.GetValueOrDefault(g.Key, $"Branch #{g.Key}"),
                Stock = g.Sum(x => x.Quantity)
            })
            .OrderBy(bs => bs.BranchName)
            .ToList();

        return new ProductDto
        {
            Id = product.Id,
            Sku = product.Sku,
            Name = product.Name,
            Category = product.Category,
            Unit = product.Unit,
            SellPrice = product.SellPrice,
            CostPrice = product.CostPrice,
            ReorderLevel = product.ReorderLevel,
            CurrentStock = stock,
            IsActive = product.IsActive,
            BranchStocks = branchStocks
        };
    }

    public async Task<ProductDto> CreateProductAsync(CreateProductRequest request, int? userId, CancellationToken ct = default)
    {
        var normalizedSku = request.Sku.Trim().ToUpperInvariant();

        var exists = await _dbContext.Products.AnyAsync(p => p.Sku.ToUpper() == normalizedSku, ct);
        if (exists)
        {
            throw new InvalidOperationException($"Product with SKU '{request.Sku}' already exists.");
        }

        var product = new Product
        {
            Sku = normalizedSku,
            Name = request.Name.Trim(),
            Category = request.Category.Trim(),
            Unit = request.Unit.Trim(),
            SellPrice = request.SellPrice,
            CostPrice = request.CostPrice,
            ReorderLevel = request.ReorderLevel,
            IsActive = true
        };

        _dbContext.Products.Add(product);
        await _dbContext.SaveChangesAsync(ct);

        int currentStock = 0;
        if (request.InitialStock > 0)
        {
            var initialMovement = new StockMovement
            {
                ProductId = product.Id,
                BranchId = request.BranchId,
                Type = StockMovementType.Adjustment,
                Quantity = request.InitialStock,
                UnitAmount = product.CostPrice,
                Reason = "Initial inventory stock count",
                CreatedById = userId,
                CreatedAt = _clock.GetCurrentInstant()
            };
            _dbContext.StockMovements.Add(initialMovement);
            await _dbContext.SaveChangesAsync(ct);
            currentStock = request.InitialStock;
        }

        return new ProductDto
        {
            Id = product.Id,
            Sku = product.Sku,
            Name = product.Name,
            Category = product.Category,
            Unit = product.Unit,
            SellPrice = product.SellPrice,
            CostPrice = product.CostPrice,
            ReorderLevel = product.ReorderLevel,
            CurrentStock = currentStock,
            IsActive = product.IsActive
        };
    }

    public async Task<ProductDto?> UpdateProductAsync(int id, UpdateProductRequest request, CancellationToken ct = default)
    {
        var product = await _dbContext.Products.FirstOrDefaultAsync(p => p.Id == id, ct);
        if (product == null) return null;

        product.Name = request.Name.Trim();
        product.Category = request.Category.Trim();
        product.Unit = request.Unit.Trim();
        product.SellPrice = request.SellPrice;
        product.CostPrice = request.CostPrice;
        product.ReorderLevel = request.ReorderLevel;

        await _dbContext.SaveChangesAsync(ct);

        var currentStock = (await _dbContext.StockMovements
            .Where(sm => sm.ProductId == id)
            .ToListAsync(ct))
            .Sum(sm => sm.Quantity);

        return new ProductDto
        {
            Id = product.Id,
            Sku = product.Sku,
            Name = product.Name,
            Category = product.Category,
            Unit = product.Unit,
            SellPrice = product.SellPrice,
            CostPrice = product.CostPrice,
            ReorderLevel = product.ReorderLevel,
            CurrentStock = currentStock,
            IsActive = product.IsActive
        };
    }

    public async Task<bool> SetProductActiveAsync(int id, bool isActive, CancellationToken ct = default)
    {
        var product = await _dbContext.Products.FirstOrDefaultAsync(p => p.Id == id, ct);
        if (product == null) return false;

        product.IsActive = isActive;
        await _dbContext.SaveChangesAsync(ct);
        return true;
    }

    public async Task<(bool Success, string? Error, StockMovementDto? Movement)> AdjustStockAsync(
        int productId, int quantity, string reason, int? userId, int? branchId = null, CancellationToken ct = default)
    {
        if (quantity == 0)
        {
            return (false, "Adjustment quantity cannot be zero.", null);
        }

        if (string.IsNullOrWhiteSpace(reason))
        {
            return (false, "A reason for manual stock adjustment is mandatory.", null);
        }

        var product = await _dbContext.Products.FirstOrDefaultAsync(p => p.Id == productId, ct);
        if (product == null)
        {
            return (false, "Product not found.", null);
        }

        // Calculate derived current stock (branch-scoped when branchId is provided)
        var stockQuery = _dbContext.StockMovements.Where(sm => sm.ProductId == productId);
        if (branchId.HasValue)
        {
            stockQuery = stockQuery.Where(sm => sm.BranchId == branchId.Value);
        }
        var currentStock = (await stockQuery.Select(sm => sm.Quantity).ToListAsync(ct)).Sum();

        // INV-03: Stock cannot go negative
        if (currentStock + quantity < 0)
        {
            return (false, $"Adjustment would result in negative stock. Current: {currentStock}, adjustment: {quantity}.", null);
        }

        var now = _clock.GetCurrentInstant();
        var movement = new StockMovement
        {
            ProductId = productId,
            BranchId = branchId,
            Type = StockMovementType.Adjustment,
            Quantity = quantity,
            UnitAmount = product.CostPrice,
            Reason = reason.Trim(),
            CreatedById = userId,
            CreatedAt = now
        };

        _dbContext.StockMovements.Add(movement);
        await _dbContext.SaveChangesAsync(ct);

        string? creatorName = null;
        if (userId.HasValue)
        {
            creatorName = await _dbContext.Users
                .Where(u => u.Id == userId.Value)
                .Select(u => u.FullName)
                .FirstOrDefaultAsync(ct);
        }

        string? branchName = null;
        if (branchId.HasValue)
        {
            branchName = await _dbContext.Branches
                .Where(b => b.Id == branchId.Value)
                .Select(b => b.Name)
                .FirstOrDefaultAsync(ct);
        }

        var zonedTime = now.InZone(_zone);
        var dto = new StockMovementDto
        {
            Id = movement.Id,
            ProductId = movement.ProductId,
            ProductName = product.Name,
            BranchId = movement.BranchId,
            BranchName = branchName,
            Type = movement.Type.ToString().ToLowerInvariant(),
            Quantity = movement.Quantity,
            UnitAmount = movement.UnitAmount,
            Reason = movement.Reason,
            CreatedByName = creatorName ?? "Administrator",
            CreatedAt = zonedTime.ToString("yyyy-MM-dd h:mm tt", CultureInfo.InvariantCulture)
        };

        return (true, null, dto);
    }

    public async Task<(bool Success, string? Error, string? ErrorCode)> TransferStockAsync(
        TransferStockRequest request, int? userId, CancellationToken ct = default)
    {
        if (request.Quantity <= 0)
        {
            return (false, "Transfer quantity must be greater than zero.", "INVALID_QUANTITY");
        }

        if (request.FromBranchId <= 0 || request.ToBranchId <= 0 || request.FromBranchId == request.ToBranchId)
        {
            return (false, "Source and destination branches must be valid and distinct.", "INVALID_BRANCH");
        }

        var fromBranch = await _dbContext.Branches.FirstOrDefaultAsync(b => b.Id == request.FromBranchId, ct);
        var toBranch = await _dbContext.Branches.FirstOrDefaultAsync(b => b.Id == request.ToBranchId, ct);
        if (fromBranch == null || toBranch == null)
        {
            return (false, "Selected branch was not found.", "BRANCH_NOT_FOUND");
        }

        await _transferLock.WaitAsync(ct);
        IDbContextTransaction? transaction = null;
        if (_dbContext.Database.IsRelational())
        {
            transaction = await _dbContext.Database.BeginTransactionAsync(ct);
        }

        try
        {
            var product = _dbContext.Database.IsRelational()
                ? await _dbContext.Products
                    .FromSqlInterpolated($"SELECT * FROM products WHERE id = {request.ProductId} FOR UPDATE")
                    .FirstOrDefaultAsync(ct)
                : await _dbContext.Products.FirstOrDefaultAsync(p => p.Id == request.ProductId, ct);

            if (product == null)
            {
                if (transaction != null) await transaction.RollbackAsync(ct);
                return (false, "Product not found.", "PRODUCT_NOT_FOUND");
            }

            var sourceStock = (await _dbContext.StockMovements
                .Where(sm => sm.ProductId == request.ProductId && sm.BranchId == request.FromBranchId)
                .Select(sm => sm.Quantity)
                .ToListAsync(ct))
                .Sum();

            if (request.Quantity > sourceStock)
            {
                if (transaction != null) await transaction.RollbackAsync(ct);
                return (false, $"Insufficient stock at {fromBranch.Name}. Available: {sourceStock}, requested: {request.Quantity}.", "INSUFFICIENT_STOCK");
            }

            var now = _clock.GetCurrentInstant();
            var reasonText = string.IsNullOrWhiteSpace(request.Reason)
                ? $"Stock transfer: {fromBranch.Name} -> {toBranch.Name}"
                : request.Reason.Trim();

            _dbContext.StockMovements.Add(new StockMovement
            {
                ProductId = request.ProductId,
                BranchId = request.FromBranchId,
                Type = StockMovementType.Transfer,
                Quantity = -request.Quantity,
                UnitAmount = product.CostPrice,
                RefType = "transfer_out",
                RefId = request.ToBranchId,
                Reason = $"{reasonText} (Out to {toBranch.Name})",
                CreatedById = userId,
                CreatedAt = now
            });

            _dbContext.StockMovements.Add(new StockMovement
            {
                ProductId = request.ProductId,
                BranchId = request.ToBranchId,
                Type = StockMovementType.Transfer,
                Quantity = request.Quantity,
                UnitAmount = product.CostPrice,
                RefType = "transfer_in",
                RefId = request.FromBranchId,
                Reason = $"{reasonText} (In from {fromBranch.Name})",
                CreatedById = userId,
                CreatedAt = now
            });

            await _dbContext.SaveChangesAsync(ct);
            if (transaction != null) await transaction.CommitAsync(ct);
            return (true, null, null);
        }
        catch (Exception ex)
        {
            if (transaction != null) await transaction.RollbackAsync(ct);
            return (false, $"Failed to transfer stock: {ex.Message}", "SERVER_ERROR");
        }
        finally
        {
            if (transaction != null) await transaction.DisposeAsync();
            _transferLock.Release();
        }
    }

    public async Task<IReadOnlyList<StockMovementDto>> GetProductMovementsAsync(int productId, int? branchId = null, CancellationToken ct = default)
    {
        var query = _dbContext.StockMovements
            .AsNoTracking()
            .Where(sm => sm.ProductId == productId);

        if (branchId.HasValue)
        {
            query = query.Where(sm => sm.BranchId == branchId.Value);
        }

        var movements = await query
            .OrderByDescending(sm => sm.CreatedAt)
            .ToListAsync(ct);

        var product = await _dbContext.Products.AsNoTracking().FirstOrDefaultAsync(p => p.Id == productId, ct);
        var creatorIds = movements.Where(sm => sm.CreatedById.HasValue).Select(sm => sm.CreatedById!.Value).Distinct().ToList();
        var creators = creatorIds.Count > 0
            ? await _dbContext.Users.AsNoTracking().Where(u => creatorIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, ct)
            : new Dictionary<int, ApplicationUser>();
        var branchIds = movements.Where(sm => sm.BranchId.HasValue).Select(sm => sm.BranchId!.Value).Distinct().ToList();
        var branches = branchIds.Count > 0
            ? await _dbContext.Branches.AsNoTracking().Where(b => branchIds.Contains(b.Id)).ToDictionaryAsync(b => b.Id, ct)
            : new Dictionary<int, Branch>();

        foreach (var sm in movements)
        {
            if (product != null) sm.Product = product;
            if (sm.CreatedById.HasValue && creators.TryGetValue(sm.CreatedById.Value, out var c)) sm.CreatedBy = c;
            if (sm.BranchId.HasValue && branches.TryGetValue(sm.BranchId.Value, out var b)) sm.Branch = b;
        }

        return movements.Select(sm =>
        {
            var zonedTime = sm.CreatedAt.InZone(_zone);
            return new StockMovementDto
            {
                Id = sm.Id,
                ProductId = sm.ProductId,
                ProductName = sm.Product?.Name ?? string.Empty,
                BranchId = sm.BranchId,
                BranchName = sm.Branch?.Name,
                Type = sm.Type.ToString().ToLowerInvariant(),
                Quantity = sm.Quantity,
                UnitAmount = sm.UnitAmount,
                RefType = sm.RefType,
                RefId = sm.RefId,
                Reason = sm.Reason,
                CreatedByName = sm.CreatedBy?.FullName ?? "System",
                CreatedAt = zonedTime.ToString("yyyy-MM-dd h:mm tt", CultureInfo.InvariantCulture)
            };
        }).ToList();
    }

    public async Task<IReadOnlyList<EquipmentDto>> GetEquipmentAsync(
        string? search = null, string? category = null, EquipmentStatus? status = null, EquipmentCondition? condition = null, int? branchId = null, CancellationToken ct = default)
    {
        var query = _dbContext.Equipment
            .AsNoTracking()
            .AsQueryable();

        if (branchId.HasValue)
        {
            query = query.Where(e => e.BranchId == branchId.Value);
        }

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim().ToLowerInvariant();
            query = query.Where(e => e.Name.ToLower().Contains(term) ||
                                     e.AssetTag.ToLower().Contains(term) ||
                                     (e.BrandModel != null && e.BrandModel.ToLower().Contains(term)) ||
                                     (e.SerialNo != null && e.SerialNo.ToLower().Contains(term)));
        }

        if (!string.IsNullOrWhiteSpace(category))
        {
            var cat = category.Trim().ToLowerInvariant();
            query = query.Where(e => e.Category.ToLower() == cat);
        }

        if (status.HasValue)
        {
            query = query.Where(e => e.Status == status.Value);
        }

        if (condition.HasValue)
        {
            query = query.Where(e => e.Condition == condition.Value);
        }

        var items = await query
            .OrderBy(e => e.Category)
            .ThenBy(e => e.AssetTag)
            .ToListAsync(ct);

        var branchIds = items.Where(e => e.BranchId.HasValue).Select(e => e.BranchId!.Value).Distinct().ToList();
        var branches = branchIds.Count > 0
            ? await _dbContext.Branches.AsNoTracking().Where(b => branchIds.Contains(b.Id)).ToDictionaryAsync(b => b.Id, ct)
            : new Dictionary<int, Branch>();
        foreach (var e in items)
        {
            if (e.BranchId.HasValue && branches.TryGetValue(e.BranchId.Value, out var br)) e.Branch = br;
        }

        return items.Select(MapEquipmentDto).ToList();
    }

    public async Task<EquipmentDto?> GetEquipmentByIdAsync(int id, CancellationToken ct = default)
    {
        var item = await _dbContext.Equipment
            .AsNoTracking()
            .FirstOrDefaultAsync(e => e.Id == id, ct);
        if (item == null) return null;

        if (item.BranchId.HasValue)
        {
            item.Branch = await _dbContext.Branches.AsNoTracking().FirstOrDefaultAsync(b => b.Id == item.BranchId.Value, ct);
        }

        return MapEquipmentDto(item);
    }

    public async Task<EquipmentDto> CreateEquipmentAsync(CreateEquipmentRequest request, CancellationToken ct = default)
    {
        var normalizedAssetTag = request.AssetTag.Trim().ToUpperInvariant();

        var exists = await _dbContext.Equipment.AnyAsync(e => e.AssetTag.ToUpper() == normalizedAssetTag, ct);
        if (exists)
        {
            throw new InvalidOperationException($"Equipment with Asset Tag '{request.AssetTag}' already exists.");
        }

        var equipment = new Equipment
        {
            AssetTag = normalizedAssetTag,
            Name = request.Name.Trim(),
            Category = request.Category.Trim(),
            BrandModel = string.IsNullOrWhiteSpace(request.BrandModel) ? null : request.BrandModel.Trim(),
            SerialNo = string.IsNullOrWhiteSpace(request.SerialNo) ? null : request.SerialNo.Trim(),
            PurchaseDate = ParseLocalDate(request.PurchaseDate),
            PurchaseCost = request.PurchaseCost,
            Condition = request.Condition,
            Status = request.Status,
            InspectionIntervalDays = request.InspectionIntervalDays > 0 ? request.InspectionIntervalDays : 30,
            BranchId = request.BranchId,
            Notes = string.IsNullOrWhiteSpace(request.Notes) ? null : request.Notes.Trim()
        };

        _dbContext.Equipment.Add(equipment);
        await _dbContext.SaveChangesAsync(ct);

        if (equipment.BranchId.HasValue)
        {
            equipment.Branch = await _dbContext.Branches.AsNoTracking().FirstOrDefaultAsync(b => b.Id == equipment.BranchId.Value, ct);
        }

        return MapEquipmentDto(equipment);
    }

    public async Task<EquipmentDto?> UpdateEquipmentAsync(int id, UpdateEquipmentRequest request, CancellationToken ct = default)
    {
        var equipment = await _dbContext.Equipment
            .FirstOrDefaultAsync(e => e.Id == id, ct);
        if (equipment == null) return null;

        equipment.Name = request.Name.Trim();
        equipment.Category = request.Category.Trim();
        equipment.BrandModel = string.IsNullOrWhiteSpace(request.BrandModel) ? null : request.BrandModel.Trim();
        equipment.SerialNo = string.IsNullOrWhiteSpace(request.SerialNo) ? null : request.SerialNo.Trim();
        equipment.PurchaseDate = ParseLocalDate(request.PurchaseDate);
        equipment.PurchaseCost = request.PurchaseCost;
        equipment.Condition = request.Condition;
        equipment.Status = request.Status;
        equipment.InspectionIntervalDays = request.InspectionIntervalDays > 0 ? request.InspectionIntervalDays : 30;
        if (request.BranchId.HasValue)
        {
            equipment.BranchId = request.BranchId;
        }
        equipment.Notes = string.IsNullOrWhiteSpace(request.Notes) ? null : request.Notes.Trim();

        await _dbContext.SaveChangesAsync(ct);
        if (equipment.BranchId.HasValue)
        {
            equipment.Branch = await _dbContext.Branches.AsNoTracking().FirstOrDefaultAsync(b => b.Id == equipment.BranchId.Value, ct);
        }
        return MapEquipmentDto(equipment);
    }

    public async Task<bool> RetireEquipmentAsync(int id, string? notes = null, CancellationToken ct = default)
    {
        var equipment = await _dbContext.Equipment.FirstOrDefaultAsync(e => e.Id == id, ct);
        if (equipment == null) return false;

        equipment.Status = EquipmentStatus.Retired;
        if (!string.IsNullOrWhiteSpace(notes))
        {
            equipment.Notes = string.IsNullOrWhiteSpace(equipment.Notes)
                ? $"Retired: {notes.Trim()}"
                : $"{equipment.Notes}\nRetired: {notes.Trim()}";
        }

        await _dbContext.SaveChangesAsync(ct);
        return true;
    }

    private static EquipmentDto MapEquipmentDto(Equipment e)
    {
        return new EquipmentDto
        {
            Id = e.Id,
            AssetTag = e.AssetTag,
            Name = e.Name,
            Category = e.Category,
            BrandModel = e.BrandModel,
            SerialNo = e.SerialNo,
            PurchaseDate = e.PurchaseDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            PurchaseCost = e.PurchaseCost,
            Condition = FormatEquipmentCondition(e.Condition),
            Status = FormatEquipmentStatus(e.Status),
            InspectionIntervalDays = e.InspectionIntervalDays,
            BranchId = e.BranchId,
            BranchName = e.Branch?.Name,
            Notes = e.Notes
        };
    }

    private static string FormatEquipmentStatus(EquipmentStatus status) => status switch
    {
        EquipmentStatus.InService => "in_service",
        EquipmentStatus.UnderMaintenance => "under_maintenance",
        EquipmentStatus.OutOfService => "out_of_service",
        EquipmentStatus.Retired => "retired",
        _ => status.ToString().ToLowerInvariant()
    };

    private static string FormatEquipmentCondition(EquipmentCondition condition) => condition switch
    {
        EquipmentCondition.Excellent => "excellent",
        EquipmentCondition.Good => "good",
        EquipmentCondition.Fair => "fair",
        EquipmentCondition.Poor => "poor",
        _ => condition.ToString().ToLowerInvariant()
    };

    private static LocalDate? ParseLocalDate(string? dateStr)
    {
        if (string.IsNullOrWhiteSpace(dateStr)) return null;
        var parse = LocalDatePattern.Iso.Parse(dateStr.Trim());
        return parse.Success ? parse.Value : null;
    }
}

