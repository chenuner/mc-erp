using MC.Erp.Features.Accounting.Entities;
using MC.Erp.Features.Attendance.Entities;
using MC.Erp.Features.Identity.Entities;
using MC.Erp.Features.Storage.Entities;
using MC.Erp.Features.System.Entities;
using MC.Erp.Features.VariationOrder.Entities;
using Microsoft.EntityFrameworkCore;

namespace MC.Erp.Data;

public sealed class ErpDbContext(DbContextOptions<ErpDbContext> options) : DbContext(options)
{
    // Identity
    public DbSet<User> Users => Set<User>();
    public DbSet<Role> Roles => Set<Role>();
    public DbSet<Permission> Permissions => Set<Permission>();
    public DbSet<UserRole> UserRoles => Set<UserRole>();
    public DbSet<RolePermission> RolePermissions => Set<RolePermission>();

    // Attendance
    public DbSet<Worker> Workers => Set<Worker>();
    public DbSet<AttendanceRecord> AttendanceRecords => Set<AttendanceRecord>();
    public DbSet<MonthlyWorkSummary> MonthlyWorkSummaries => Set<MonthlyWorkSummary>();
    public DbSet<AttendanceCardScan> AttendanceCardScans => Set<AttendanceCardScan>();
    public DbSet<AttendanceCardPunch> AttendanceCardPunches => Set<AttendanceCardPunch>();

    // System（系統級字典及其他系統配置）
    public DbSet<SysDict> SysDicts => Set<SysDict>();
    public DbSet<SysDictGroup> SysDictGroups => Set<SysDictGroup>();
    public DbSet<Holiday> Holidays => Set<Holiday>();
    public DbSet<HolidaySetting> HolidaySettings => Set<HolidaySetting>();
    public DbSet<SystemSetting> SystemSettings => Set<SystemSetting>();
    public DbSet<ExchangeRate> ExchangeRates => Set<ExchangeRate>();

    // Storage
    public DbSet<FileItem> FileItems => Set<FileItem>();
    public DbSet<Receipt> Receipts => Set<Receipt>();

    // VariationOrder
    public DbSet<VariationOrder> VariationOrders => Set<VariationOrder>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Receipt>(entity =>
        {
            entity.ToTable("accounting_receipts");
            // 票據是硬刪除（會計憑證錯了就重錄，不留刪除痕跡），所以不掛 HasQueryFilter。
            // 欄位仍留在模型上（繼承自 AuditableEntity），但永遠是 false，不參與任何查詢。
            entity.Property(receipt => receipt.Amount).HasPrecision(18, 2);
            entity.Property(receipt => receipt.CurrencyCode).HasMaxLength(3);
            entity.Property(receipt => receipt.HkdAmount).HasPrecision(18, 2);
            entity.Property(receipt => receipt.ExchangeRate).HasPrecision(18, 8);
            entity.Property(receipt => receipt.MerchantName).HasMaxLength(255);
            entity.Property(receipt => receipt.InvoiceNumber).HasMaxLength(100);
            entity.Property(receipt => receipt.Remark).HasMaxLength(255);
            entity.Property(receipt => receipt.OcrStatus).HasMaxLength(20);
            entity.Property(receipt => receipt.OcrError).HasMaxLength(255);
            entity.Property(receipt => receipt.Version).IsConcurrencyToken();
            entity.HasIndex(receipt => receipt.FileItemId).IsUnique();
            entity.HasIndex(receipt => receipt.ReceiptDate);
            entity.HasIndex(receipt => receipt.Type);
            entity.HasIndex(receipt => new { receipt.SiteCategoryDictId, receipt.ReceiptDate });
            entity.HasOne(receipt => receipt.FileItem).WithOne().HasForeignKey<Receipt>(receipt => receipt.FileItemId)
                .IsRequired(false).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(receipt => receipt.DocumentTypeDict).WithMany().HasForeignKey(receipt => receipt.DocumentTypeDictId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(receipt => receipt.TypeDict).WithMany().HasForeignKey(receipt => receipt.Type).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(receipt => receipt.SiteCategoryDict).WithMany().HasForeignKey(receipt => receipt.SiteCategoryDictId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<VariationOrder>(entity =>
        {
            entity.ToTable("accounting_variation_orders");
            entity.Property(order => order.Remark).HasMaxLength(2000);
            entity.Property(order => order.Version).IsConcurrencyToken();
            entity.HasIndex(order => new { order.SiteCategoryDictId, order.EventAt });
            entity.HasIndex(order => order.BeforePhotoId);
            entity.HasIndex(order => order.AfterPhotoId);
            // 三個 HasOne 只為導航；migration 會把 FK drop 掉（AGENTS.md 死規定）
            entity.HasOne(order => order.SiteCategoryDict).WithMany()
                .HasForeignKey(order => order.SiteCategoryDictId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(order => order.BeforePhoto).WithMany()
                .HasForeignKey(order => order.BeforePhotoId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(order => order.AfterPhoto).WithMany()
                .HasForeignKey(order => order.AfterPhotoId).OnDelete(DeleteBehavior.Restrict);
        });

        // Identity 模塊
        modelBuilder.Entity<User>(e =>
        {
            e.ToTable("identity_users");
            // 軟刪後同名可以重用：唯一索引只約束未刪除的列，否則「刪掉 bob 再建 bob」會被索引擋成 500
            e.HasIndex(u => u.Username).IsUnique().HasFilter("\"IsDeleted\" = false");
            e.Property(u => u.IsProtected).HasDefaultValue(false);
            // 舊庫的既有帳號沒有 stamp，由 migration 補隨機值；新帳號在 UserService.CreateAsync 明確給值
            e.Property(u => u.SecurityStamp).HasDefaultValue("").IsRequired();
            e.HasQueryFilter(u => !u.IsDeleted);
            e.HasMany(u => u.UserRoles)
                .WithOne(ur => ur.User)
                .HasForeignKey(ur => ur.UserId);
        });

        modelBuilder.Entity<Role>(e =>
        {
            e.ToTable("identity_roles");
            e.HasIndex(r => r.Name).IsUnique().HasFilter("\"IsDeleted\" = false");
            e.HasQueryFilter(r => !r.IsDeleted);
            e.HasMany(r => r.UserRoles)
                .WithOne(ur => ur.Role)
                .HasForeignKey(ur => ur.RoleId);
            e.HasMany(r => r.RolePermissions)
                .WithOne(rp => rp.Role)
                .HasForeignKey(rp => rp.RoleId);
        });

        modelBuilder.Entity<Permission>(e =>
        {
            e.ToTable("identity_permissions");
            e.HasIndex(p => p.Name).IsUnique();
            e.HasMany(p => p.RolePermissions)
                .WithOne(rp => rp.Permission)
                .HasForeignKey(rp => rp.PermissionId);
        });

        modelBuilder.Entity<UserRole>(e =>
        {
            e.ToTable("identity_user_roles");
            e.HasIndex(ur => new { ur.UserId, ur.RoleId }).IsUnique();
        });

        modelBuilder.Entity<RolePermission>(e =>
        {
            e.ToTable("identity_role_permissions");
            e.HasIndex(rp => new { rp.RoleId, rp.PermissionId }).IsUnique();
        });

        // Attendance 模塊
        modelBuilder.Entity<Worker>(e =>
        {
            e.ToTable("attendance_workers");
            e.HasQueryFilter(w => !w.IsDeleted);
            e.HasIndex(w => w.EmployeeId);
            e.HasMany(w => w.Records)
                .WithOne(r => r.Worker)
                .HasForeignKey(r => r.WorkerId);
            e.HasMany(w => w.Summaries)
                .WithOne(s => s.Worker)
                .HasForeignKey(s => s.WorkerId);
            // 職位分類是系統字典項；資料庫不建外鍵，靠程式驗證（migration 會移除 EF 產生的 FK）
            e.HasOne(w => w.Position)
                .WithMany()
                .HasForeignKey(w => w.PositionDictId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<AttendanceRecord>(e =>
        {
            e.ToTable("attendance_records");
            e.Property(r => r.OvertimeHours).HasPrecision(8, 2);
            e.Property(r => r.Remark).HasMaxLength(255);
            e.HasIndex(r => new { r.WorkerId, r.ClockInTime });
            // 同步考勤卡時按「來源掃描」替換，不走外鍵（不建 FK 的死規定）；查詢多，所以建索引
            e.HasIndex(r => r.SourceScanId);
            // 地盤是系統字典項（AccountingSiteCategory）；資料庫不建外鍵，靠程式驗證（migration 會移除 EF 產生的 FK）
            e.HasOne(r => r.Site)
                .WithMany()
                .HasForeignKey(r => r.SiteDictId)
                .OnDelete(DeleteBehavior.Restrict);
            // 職位分類同理（AttendancePosition 字典）
            e.HasOne(r => r.Position)
                .WithMany()
                .HasForeignKey(r => r.PositionDictId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<MonthlyWorkSummary>(e =>
        {
            e.ToTable("attendance_monthly_summaries");
            e.Property(s => s.WorkDays).HasPrecision(8, 2);
            e.Property(s => s.LaborLeaveDays).HasPrecision(8, 2);
            e.Property(s => s.TotalWorkDays).HasPrecision(8, 2);
            e.Property(s => s.OvertimeHours).HasPrecision(8, 2);
            e.Property(s => s.DailyWage).HasPrecision(18, 2);
            e.Property(s => s.OvertimeAmount).HasPrecision(18, 2);
            e.Property(s => s.MpfEmployer).HasPrecision(18, 2);
            e.Property(s => s.MpfEmployee).HasPrecision(18, 2);
            e.Property(s => s.ActualPay).HasPrecision(18, 2);
            e.Property(s => s.TotalAmount).HasPrecision(18, 2);
            e.Property(s => s.Position).HasMaxLength(100);
            e.Property(s => s.Site).HasMaxLength(100);
            e.Property(s => s.Remark).HasMaxLength(255);
            // 一行 = 一個員工一個月的一個「職位 × 地盤」組合；唯一性由程式保證
            // （職位可為空，PostgreSQL 的唯一索引對 NULL 各行視為不同，靠索引擋不住重複）
            e.HasIndex(s => new { s.WorkerId, s.Year, s.Month, s.PositionDictId, s.SiteDictId })
                .HasDatabaseName("idx_attendance_summary_worker_month_group");
        });

        // 考勤卡掃描：欄位對應識別結果，工時不落庫；原圖走 storage_files，一筆掃描對應一張原圖
        modelBuilder.Entity<AttendanceCardScan>(e =>
        {
            e.ToTable("attendance_card_scans");
            e.HasQueryFilter(scan => !scan.IsDeleted);
            e.Property(scan => scan.Name).HasMaxLength(50);
            e.HasIndex(scan => new { scan.Year, scan.Month });
            e.HasIndex(scan => scan.FileItemId).IsUnique();
            e.HasMany(scan => scan.Punches)
                .WithOne(punch => punch.Scan)
                .HasForeignKey(punch => punch.ScanId)
                .OnDelete(DeleteBehavior.Cascade);
            e.HasOne(scan => scan.FileItem)
                .WithOne()
                .HasForeignKey<AttendanceCardScan>(scan => scan.FileItemId)
                .IsRequired(false)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<AttendanceCardPunch>(e =>
        {
            e.ToTable("attendance_card_punches");
            // 一張卡同一天只會有一列，重複保存即為資料錯誤
            e.HasIndex(punch => new { punch.ScanId, punch.Day }).IsUnique();
        });

        // System 模塊：字典分組
        modelBuilder.Entity<SysDictGroup>(e =>
        {
            e.ToTable("sys_dict_group");
            e.HasKey(g => g.Id);
            e.Property(g => g.Code).HasMaxLength(50).IsRequired();
            e.Property(g => g.Name).HasMaxLength(100).IsRequired();
            e.Property(g => g.Sort).HasDefaultValue(0);
            e.Property(g => g.Remark).HasMaxLength(255);
            e.HasIndex(g => g.Code).IsUnique().HasFilter("\"IsDeleted\" = false");
            e.HasQueryFilter(g => !g.IsDeleted);
        });

        // System 模塊：系統字典
        modelBuilder.Entity<SysDict>(e =>
        {
            e.ToTable("sys_dict");
            e.HasKey(d => d.Id);
            e.Property(d => d.GroupName).HasMaxLength(50).IsRequired();
            e.Property(d => d.Label).HasMaxLength(100).IsRequired();
            e.Property(d => d.Value).HasMaxLength(50).IsRequired();
            // 上級字典項：只做導覽，資料庫不建外鍵（migration 會移除 EF 產生的 FK）
            e.HasOne(d => d.Parent)
                .WithMany(d => d.Children)
                .HasForeignKey(d => d.ParentId)
                .OnDelete(DeleteBehavior.Restrict);
            e.Property(d => d.Sort).HasDefaultValue(0);
            e.Property(d => d.Enabled).HasDefaultValue(true);
            e.Property(d => d.Remark).HasMaxLength(255);
            e.HasIndex(d => d.GroupName).HasDatabaseName("idx_sys_dict_group_name");
            e.HasIndex(d => d.Enabled).HasDatabaseName("idx_sys_dict_enabled");
            e.HasIndex(d => d.ParentId).HasDatabaseName("idx_sys_dict_parent");
            e.HasQueryFilter(d => !d.IsDeleted);
        });

        // System 模塊：共用設定（單表 key-value，新增配置只加行、不改表）
        modelBuilder.Entity<SystemSetting>(entity =>
        {
            entity.ToTable("sys_settings");
            entity.HasKey(item => item.Key);
            entity.Property(item => item.Key).HasMaxLength(120).ValueGeneratedNever();
            entity.Property(item => item.Label).HasMaxLength(100);
            entity.Property(item => item.GroupCode).HasMaxLength(40).IsRequired();
            entity.Property(item => item.Value).HasColumnType("text");
        });

        // System 模塊：年度假期日曆
        modelBuilder.Entity<Holiday>(e =>
        {
            e.ToTable("attendance_holidays");
            e.Property(h => h.Name).HasMaxLength(50);
            e.Property(h => h.Kind).HasConversion<string>().HasMaxLength(20);
            e.Property(h => h.Source).HasConversion<string>().HasMaxLength(20);
            e.Property(h => h.ExternalUid).HasMaxLength(80);
            e.HasQueryFilter(h => !h.IsDeleted);
            // 同一年同一日只能有一條有效記錄；軟刪除的舊行不佔用索引
            e.HasIndex(h => new { h.Year, h.Date }).IsUnique().HasFilter("\"IsDeleted\" = false");
        });

        // System 模塊：每年用冬節還是聖誕節
        modelBuilder.Entity<HolidaySetting>(e =>
        {
            e.ToTable("attendance_holiday_settings");
            e.HasKey(setting => setting.Year);
            e.Property(setting => setting.Year).ValueGeneratedNever();
        });

        // System 模塊：每日匯率（1 單位外幣兌多少 HKD）；只追加，同一幣種同一日唯一
        modelBuilder.Entity<ExchangeRate>(e =>
        {
            e.ToTable("sys_exchange_rates");
            e.Property(r => r.CurrencyCode).HasMaxLength(3).IsRequired();
            e.Property(r => r.RateToHkd).HasPrecision(18, 8);
            e.Property(r => r.Source).HasMaxLength(20).IsRequired();
            e.HasIndex(r => new { r.CurrencyCode, r.RateDate }).IsUnique();
        });

        // Storage 模塊
        modelBuilder.Entity<FileItem>(e =>
        {
            e.ToTable("storage_files");
            e.Property(f => f.Md5).HasMaxLength(32);
            e.HasQueryFilter(f => !f.IsDeleted);
            e.HasIndex(f => f.CreatedAt);
            e.HasOne(f => f.TypeDict)
                .WithMany()
                .HasForeignKey(f => f.Type)
                .OnDelete(DeleteBehavior.Restrict);
        });
    }
}
