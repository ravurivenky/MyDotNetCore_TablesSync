namespace TableSync.Models.DTOs
{
    public sealed class DatabaseInventoryDto
    {
        public string DatabaseName { get; init; } = string.Empty;
        public DateTime GeneratedAtUtc { get; init; }
        public int TotalObjects { get; init; }
        public List<ObjectTypeGroupDto> ObjectGroups { get; init; } = [];
    }
}
