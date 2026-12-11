using MC.Erp.Common.Domain;
using MC.Erp.Features.Storage.Entities;
using MC.Erp.Features.System.Entities;

namespace MC.Erp.Features.VariationOrder.Entities;

public sealed class VariationOrder : AuditableEntity
{
    public Guid SiteCategoryDictId { get; set; }
    public SysDict? SiteCategoryDict { get; set; }
    public DateTime? EventAt { get; set; }
    public DateTime? BeforeAt { get; set; }
    public DateTime? AfterAt { get; set; }
    public Guid? BeforePhotoId { get; set; }
    public FileItem? BeforePhoto { get; set; }
    public Guid? AfterPhotoId { get; set; }
    public FileItem? AfterPhoto { get; set; }
    public string? Remark { get; set; }
    public int? LaborDays { get; set; }
    public Guid Version { get; set; } = Guid.NewGuid();
}
