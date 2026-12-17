namespace TableSync.Models.DTOs
{
    public sealed class ObjectTypeGroupDto
    {
        public string Category { get; init; } = string.Empty;
        public string ObjectType { get; init; } = string.Empty;
        public int Count { get; init; }
        public List<DatabaseObjectDto> Objects { get; init; } = [];
    }
}
